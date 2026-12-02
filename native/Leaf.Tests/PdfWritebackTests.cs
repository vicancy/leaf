using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class PdfWritebackTests
{
    sealed class Clock:TimeProvider
    {DateTimeOffset now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>now;public void Advance(int seconds)=>now=now.AddSeconds(seconds);}
    sealed class Crash(string phase):Exception(phase);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateHardLink(string newFile,string existing,IntPtr security);
    static JsonElement Json(object value)=>value is JsonElement element?element:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static void CrashProcess(string store,string phase)
    {
        if(!Catalog.Within(Path.GetFullPath(store),Path.Combine(SharedLibraryFixtures.Repository,".qa","shared-library")))throw new ArgumentException("Crash fixtures must be isolated.");
        using var catalog=new Catalog(store,true);catalog.WritebackCheckpoint=value=>{if(value==phase)Environment.Exit(73);};catalog.ExecuteSaveJob(catalog.ActiveSaveJobs().Single());
    }
    internal static async Task<SharedLibraryFixtures> Fixture()
    {
        var fixture=new SharedLibraryFixtures("writeback-g4");fixture.Create();await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
        BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);NotesMigration.Prepare(fixture.Root);NotesMigration.Activate(fixture.Root);NotesMigration.EnableWriteback(fixture.Root);return fixture;
    }
    public static async Task Run()
    {
        int checks=0;var evidence=new List<object>();void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        var fixture=await Fixture();var clock=new Clock();string path=Path.Combine(fixture.PdfRoot,"reading.pdf"),database=Path.Combine(fixture.Root,NotesMigration.StoreName);
        using(var catalog=new Catalog(database,true,clock))
        {
            var client=catalog.OpenSharedClient("App");string revision=catalog.HeadRevision("legacy-reading")!.RevisionId;
            JsonElement Create(string id,string comment)=>catalog.LibraryCommand(client,"annotation.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id,revisionId=revision,pageIndex=0,kind="note",comment,excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[100,400])}));
            using(var db=SharedLibraryFixtures.Open(database))SharedLibraryFixtures.Execute(db,"CREATE TRIGGER reject_writeback BEFORE INSERT ON pdf_writeback_state BEGIN SELECT RAISE(ABORT,'injected scheduling failure'); END;");
            Check(!Create("atomic-failure","must roll back").GetProperty("ok").GetBoolean()&&!catalog.Annotations("legacy-reading").Any(n=>n.Id=="atomic-failure"),"An injected queue failure rolls back the Note in the same SQLite transaction");
            using(var db=SharedLibraryFixtures.Open(database))SharedLibraryFixtures.Execute(db,"DROP TRIGGER reject_writeback");
            Check(Create("first","自动写回 中文").GetProperty("ok").GetBoolean(),"Accepted Note creates a durable writeback generation in its transaction");
            var scheduler=new PdfWritebackScheduler(catalog);scheduler.Tick();using(var before=new PdfDocument(path))Check(before.ReadNotes(1).Count==0,"One-second idle window coalesces edits before touching the original");
            bool later=false;catalog.WritebackCheckpoint=phase=>{if(phase=="prepared"&&!later){later=true;Check(Create("second","保存中新编辑").GetProperty("ok").GetBoolean(),"An edit arriving during PDF generation stays independently accepted");}};
            clock.Advance(2);scheduler.Tick();catalog.WritebackCheckpoint=null;
            var status=Json(catalog.WritebackStatus("legacy-reading"));Check(status.GetProperty("completedGeneration").GetString()=="1"&&status.GetProperty("requestedGeneration").GetString()=="2","A completed save advances only its captured generation");
            using(var saved=new PdfDocument(path))Check(saved.ReadCanonicalAnnotations().Any(n=>n.Nm=="first"&&n.Comment=="自动写回 中文")&&!saved.ReadCanonicalAnnotations().Any(n=>n.Nm=="second"),"First PDF contains its fixed snapshot and not later edits");
            clock.Advance(2);scheduler.Tick();using(var saved=new PdfDocument(path))Check(saved.ReadCanonicalAnnotations().Count(n=>n.Kind=="note")==2,"The next generation automatically catches up without duplicate Notes");
            Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="saved","Saved is reported only after PDF publication and database commit");
            var first=catalog.Annotations("legacy-reading").Single(n=>n.Id=="first");catalog.LibraryCommand(client,"annotation.update",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id=first.Id,expectedVersion=first.Version,changes=new{comment=first.Comment}}));
            Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("requestedGeneration").GetString()=="2","No-op Note commands do not schedule PDF work");
            string alias=Path.Combine(fixture.PdfRoot,"alias.pdf");Check(CreateHardLink(alias,path,IntPtr.Zero),"Hard-link fixture uses an actual second physical-file name");
            Create("third","hardlink");clock.Advance(2);scheduler.Tick();Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("reason").GetString()=="MultipleHardLinks","Automatic saving blocks hard-linked originals without detaching or changing an alias");
            Create("fourth","blocked edit");Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="blocked","New edits preserve a file-level block instead of retrying forever");
            File.Delete(alias);catalog.RetryWriteback("legacy-reading");scheduler.Tick();Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="saved","Explicit retry revalidates the same target before resuming");
            // A reader denying delete access yields bounded retries, with no source loss.
            Create("busy","busy file");using(var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {for(int i=0;i<4;i++){clock.Advance(10);scheduler.Tick();}}
            status=Json(catalog.WritebackStatus("legacy-reading"));Check(status.GetProperty("state").GetString()=="blocked"&&status.GetProperty("retries").GetInt32()==3,"Transient file contention stops after three automatic retries");
            catalog.RetryWriteback("legacy-reading");scheduler.Tick();
            FileStream? retained=null;string? backupHeld=null;Create("cleanup-retry","cleanup");
            catalog.WritebackCheckpoint=phase=>{if(phase=="committed"){backupHeld=Directory.GetFiles(fixture.PdfRoot,".leaf-source-*.pdf").Single();retained=new FileStream(backupHeld,FileMode.Open,FileAccess.Read,FileShare.Read);}};
            clock.Advance(2);scheduler.Tick();catalog.WritebackCheckpoint=null;
            Check(backupHeld is not null&&File.Exists(backupHeld),"Busy generated source backup remains tracked after commit");retained!.Dispose();catalog.PruneSaveHistory();
            Check(!File.Exists(backupHeld),"Cleanup retries a tracked source backup once its reader releases it");
            var bytes=File.ReadAllBytes(path);var mtime=File.GetLastWriteTimeUtc(path);bytes[^1]=bytes[^1]==10?(byte)32:(byte)10;File.WriteAllBytes(path,bytes);File.SetLastWriteTimeUtc(path,mtime);
            Create("external","external edit");clock.Advance(2);scheduler.Tick();Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("reason").GetString()=="SourceChanged"&&bytes.SequenceEqual(File.ReadAllBytes(path)),"Same-size and same-time external changes are detected and never overwritten");
            evidence.Add(new{fixture=fixture.Root,status=catalog.WritebackStatus("legacy-reading")});
        }
        foreach(string phase in new[]{"prepared","staging-written","staged","reserved","published","replaced"})
        {
            var crashFixture=await Fixture();var crashClock=new Clock();string store=Path.Combine(crashFixture.Root,NotesMigration.StoreName);
            using(var catalog=new Catalog(store,true,crashClock))
            {
                var client=catalog.OpenSharedClient("App");var revision=catalog.HeadRevision("legacy-reading")!;
                catalog.LibraryCommand(client,"annotation.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id="crash-note",revisionId=revision.RevisionId,pageIndex=0,kind="note",comment=phase,excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[100,400])}));
                catalog.PrepareSaveJob("legacy-reading");
            }
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add("--writeback-crash");start.ArgumentList.Add(store);start.ArgumentList.Add(phase);
            using(var child=Process.Start(start)!){await child.WaitForExitAsync();Check(child.ExitCode==73,"Actual child-process exit at "+phase);}
            using(var recovered=new Catalog(store,true,crashClock))
            {
                new PdfWritebackScheduler(recovered).Tick();Check(Json(recovered.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="saved","Restart recovers durable "+phase+" job");
                using var pdf=new PdfDocument(Path.Combine(crashFixture.PdfRoot,"reading.pdf"));Check(pdf.ReadCanonicalAnnotations().Count(n=>n.Nm=="crash-note"&&n.Comment==phase)==1,"Recovery never duplicates the "+phase+" annotation");
            }
            evidence.Add(new{fixture=crashFixture.Root,phase});
        }
        var raced=await Fixture();string racedStore=Path.Combine(raced.Root,NotesMigration.StoreName),racedPath=Path.Combine(raced.PdfRoot,"reading.pdf");
        using(var catalog=new Catalog(racedStore,true))
        {
            var client=catalog.OpenSharedClient("App");var revision=catalog.HeadRevision("legacy-reading")!;var originalBytes=File.ReadAllBytes(racedPath);
            catalog.LibraryCommand(client,"annotation.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id="race-note",revisionId=revision.RevisionId,pageIndex=0,kind="note",comment="race",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[100,400])}));
            var job=catalog.PrepareSaveJob("legacy-reading")!;bool denied=false;
            catalog.WritebackCheckpoint=phase=>{if(phase=="verified"){try{using var writer=File.OpenWrite(racedPath);}catch(IOException){denied=true;}}if(phase=="reserved")File.WriteAllText(racedPath,"competing file must survive");};
            try{catalog.ExecuteSaveJob(job);}catch(IOException){}catalog.WritebackCheckpoint=null;new PdfWritebackScheduler(catalog).Tick();
            Check(denied,"An external writer cannot open the verified source while its handle is held");
            Check(File.ReadAllText(racedPath)=="competing file must survive"&&File.ReadAllBytes(job.BackupPath).SequenceEqual(originalBytes),"A creator racing publication is never overwritten; the exact source remains recoverable");
            Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("reason").GetString()=="RecoveryRequired","A competing path is frozen for explicit recovery");evidence.Add(new{fixture=raced.Root,race=true});
        }
        var queued=await Fixture();var queueClock=new Clock();string queueStore=Path.Combine(queued.Root,NotesMigration.StoreName);
        using(var catalog=new Catalog(queueStore,true,queueClock))
        {
            var client=catalog.OpenSharedClient("App");catalog.LibraryCommand(client,"annotation.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id="before-job",revisionId=catalog.HeadRevision("legacy-reading")!.RevisionId,pageIndex=0,kind="note",comment="queued",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[50,400])}));Check(catalog.ActiveSaveJobs().Count==0,"A pending edit is durable before any PDF job exists");
        }
        queueClock.Advance(2);using(var catalog=new Catalog(queueStore,true,queueClock)){new PdfWritebackScheduler(catalog).Tick();Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="saved","Restart schedules a previously persisted edit even when no job was created before exit");}
        evidence.Add(new{fixture=queued.Root,beforeJob=true});
        var live=await Fixture();string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using(var connection=await DaemonClient.Connect(live.Root,service,Environment.ProcessPath!,live.PdfRoot))
        {
            var client=Json((await connection.Call("client.open"))!).Deserialize<SharedClient>(Wire.Json)!;string revision=Json((await connection.Call("document.open",new{documentId="legacy-reading"}))!).GetProperty("revision").GetProperty("revisionId").GetString()!;
            await connection.Call("annotation.create",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId="legacy-reading",id="automatic-live",revisionId=revision,pageIndex=0,kind="note",comment="No Save click",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[50,400])});
            bool saved=false;for(int i=0;i<100;i++){await Task.Delay(100);if(Json((await connection.Call("pdf.writeback-status",new{documentId="legacy-reading"}))!).GetProperty("state").GetString()=="saved"){saved=true;break;}}
            Check(saved,"Production daemon automatically schedules and publishes a Note without a Save request");using(var pdf=new PdfDocument(Path.Combine(live.PdfRoot,"reading.pdf")))Check(pdf.ReadCanonicalAnnotations().Any(n=>n.Nm=="automatic-live"),"Actual daemon result is present in the original PDF");
            using var process=Process.GetProcessById(connection.Welcome.ProcessId);await connection.Call("daemon.stop");await process.WaitForExitAsync();
        }
        evidence.Add(new{fixture=live.Root,live=true});fixture.Write("writeback-verification.json",new{checks,evidence});Console.WriteLine("Writeback evidence: "+Path.Combine(fixture.Root,"writeback-verification.json"));
    }
}
