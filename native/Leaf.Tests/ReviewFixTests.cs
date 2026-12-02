using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Text.Json;

internal static class ReviewFixTests
{
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        var fixture=new SharedLibraryFixtures("review-fixes");
        var start=new ProcessStartInfo("node"){WorkingDirectory=SharedLibraryFixtures.Repository,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        start.ArgumentList.Add("tests/protocol/extension-hello.mjs");
        using(var node=Process.Start(start)!)
        {
            var output=node.StandardOutput.ReadToEndAsync();var errors=node.StandardError.ReadToEndAsync();await node.WaitForExitAsync();
            if(node.ExitCode!=0)throw new Exception(await errors);
            using var json=JsonDocument.Parse(await output);var hello=json.RootElement;
            var bound=new AppHello(fixture.Root,"review-library",hello.GetProperty("protocolMajor").GetInt32(),8,hello.GetProperty("binaryVersion").GetString()!,"NotesWriteback");
            DaemonWire.ValidateHello(bound,fixture.Root,null,"review-library",8,"NotesWriteback");
            Check(hello.GetProperty("profiles").EnumerateArray().Any(p=>p.GetString()==bound.Profile),"Production extension hello negotiates with the current daemon");
        }
        string path=Path.Combine(fixture.PdfRoot,"reading.pdf");File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","reading.pdf"),path);
        await using var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{});
        var catalog=host.Catalog;catalog.Discover([new(path)]);string document=catalog.FindPath(path)!.Id;
        var source=catalog.CaptureRevision(document);catalog.EnsureAnnotations(source);var client=catalog.OpenSharedClient("App");
        JsonElement Command(string method,object args)
        {
            var fields=Json(args).EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.Clone());
            fields["operationId"]=Json(Guid.NewGuid().ToString("N"));fields["writerEpoch"]=Json(client.WriterEpoch);return catalog.LibraryCommand(client,method,Json(fields));
        }
        JsonElement Note(string id,string revision)=>Command("annotation.create",new{documentId=document,id,revisionId=revision,pageIndex=0,kind="note",comment=id,excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[100,400])});
        string State()=>Json(catalog.WritebackStatus(document)).GetProperty("state").GetString()!;
        var scheduler=new PdfWritebackScheduler(catalog);
        Check(Note("before-external",source.Revision.RevisionId).GetProperty("ok").GetBoolean(),"First Note is accepted in a fresh shared library");
        catalog.WakeWriteback(document);scheduler.Tick();Check(State()=="saved","First Note is published to the synthetic original");
        File.AppendAllText(path,"\n% external revision\n");
        var reopened=catalog.CaptureRevision(document);catalog.EnsureAnnotations(reopened);
        Check(Note("after-reopen",reopened.Revision.RevisionId).GetProperty("ok").GetBoolean(),"New Note uses the explicitly reopened external revision");
        catalog.WakeWriteback(document);scheduler.Tick();
        using(var saved=new PdfDocument(path))Check(State()=="library_only"&&saved.ReadCanonicalAnnotations().Any(n=>n.Nm=="after-reopen")&&catalog.Annotations(document).Single(n=>n.Id=="before-external").NeedsReview,"Reopened PDF receives new Notes while old anchors still require review");
        // A conflict alone cannot authorize a different external source.
        var head=catalog.HeadRevision(document)!;Note("pending-old-version",head.RevisionId);File.AppendAllText(path,"\n% another external revision\n");catalog.WakeWriteback(document);scheduler.Tick();
        bool blocked=false;try{catalog.RetryWriteback(document);}catch(PdfWritebackBlockedException e){blocked=e.Reason=="SourceChanged";}
        Check(blocked&&State()=="blocked","Retry cannot overwrite an external revision that has not been reopened");
        reopened=catalog.CaptureRevision(document);catalog.EnsureAnnotations(reopened);
        var pending=catalog.Annotations(document).Single(n=>n.Id=="pending-old-version");
        var confirmed=Command("annotation.reanchor",new{documentId=document,id=pending.Id,expectedVersion=pending.Version,changes=new{revisionId=reopened.Revision.RevisionId,pageIndex=0,geometry=pending.Geometry}});
        if(!confirmed.GetProperty("ok").GetBoolean())throw new Exception("Position confirmation failed: "+confirmed);
        Check(true,"Explicit position confirmation accepts a Note on the reopened PDF");
        catalog.RetryWriteback(document);scheduler.Tick();
        using(var saved=new PdfDocument(path))Check(saved.ReadCanonicalAnnotations().Any(n=>n.Nm==pending.Id),"Confirmed Note resumes PDF publication after a source conflict");

        head=catalog.HeadRevision(document)!;Note("prepared-old-version",head.RevisionId);
        var prepared=catalog.PrepareSaveJob(document)!;File.AppendAllText(path,"\n% changed while publication was prepared\n");
        reopened=catalog.CaptureRevision(document);catalog.EnsureAnnotations(reopened);Note("during-prepared",reopened.Revision.RevisionId);
        Check(catalog.ActiveSaveJobs().Single().BaseRevision==prepared.BaseRevision,"Edits after reopening keep an active publication bound to its original revision");
        var externalBytes=File.ReadAllBytes(path);catalog.WakeWriteback(document);scheduler.Tick();
        Check(State()=="blocked"&&externalBytes.SequenceEqual(File.ReadAllBytes(path)),"An old prepared publication cannot overwrite the reopened external source");
        catalog.RetryWriteback(document);scheduler.Tick();
        using(var saved=new PdfDocument(path))Check(saved.ReadCanonicalAnnotations().Any(n=>n.Nm=="during-prepared"),"Retry after the prepared conflict publishes new edits against the verified source");

        var lease=Json(catalog.ActivateReading("review",document,catalog.HeadRevision(document)!.RevisionId));
        catalog.UpdateReading("review",Json(new{documentId=document,leaseId=lease.GetProperty("leaseId").GetString(),sequence=1,pageIndex=1,pageOffset=0}));
        string recycled=Path.Combine(fixture.Root,"recycled.pdf");using(var session=new WebPdfSession(catalog))await session.RecycleBook(document,file=>File.Move(file,recycled));
        File.Move(recycled,path);
        catalog.ApplyNtfsIndex(Path.GetPathRoot(path)!,[new(path,Catalog.FileIdentity(path)!,0)],[fixture.PdfRoot],[]);
        Check(catalog.FindPath(path) is null,"Background indexing does not resurrect a recycled record");
        var opened=Json((await new LegacyOperations(host,Environment.ProcessPath!).Handle("file.open",Json(new{path})))!);
        Check(opened.GetProperty("id").GetString()==document&&catalog.Get(document).Page==2&&catalog.Annotations(document).Any(n=>n.Id==pending.Id),"Explicitly opening a restored file preserves its identity, position and Notes");

        for(int i=0;i<501;i++)CheckClient(catalog.OpenSharedClient("App",client.Token));
        void CheckClient(SharedClient current){if(current.ClientId!=client.ClientId)throw new Exception("Persistent client identity changed.");}
        string store=Path.Combine(fixture.Root,NotesMigration.StoreName);
        using(var db=SharedLibraryFixtures.Open(store))
        {
            long Count(){using var q=db.CreateCommand();q.CommandText="SELECT count(*) FROM shared_clients";return (long)q.ExecuteScalar()!;}
            Check(Count()==1,"More than 500 sessions can reuse one persistent library client");
            for(int i=0;i<499;i++)catalog.OpenSharedClient("App");
            bool full=false;try{catalog.OpenSharedClient("App");}catch(ProtocolException e){full=e.Code==ErrorCode.ResourceLimit;}
            Check(full,"Active clients and their retry windows remain protected by the limit");
            using(var q=db.CreateCommand()){q.CommandText="UPDATE client_epochs SET expires_at=1 WHERE client_id<>$id";q.Parameters.AddWithValue("$id",client.ClientId);q.ExecuteNonQuery();}
            catalog.OpenSharedClient("App");
            Check(Count()==2&&catalog.OpenSharedClient("App",client.Token).ClientId==client.ClientId,"Expired abandoned clients release capacity without replacing the active client");
            using var receipts=db.CreateCommand();receipts.CommandText="SELECT count(*) FROM operation_receipts WHERE client_id=$id";receipts.Parameters.AddWithValue("$id",client.ClientId);
            Check((long)receipts.ExecuteScalar()!>0,"Client cleanup retains the active client's accepted command receipts");
        }
        Console.WriteLine($"Verified {checks} review fix checks. Artifacts: {fixture.Root}");
    }
}
