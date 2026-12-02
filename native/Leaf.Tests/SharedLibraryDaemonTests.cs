using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;

internal static class SharedLibraryDaemonTests
{
    static readonly string Service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
    static string App=>Environment.ProcessPath!;
    static JsonElement Json(object? value)=>value is JsonElement json?json:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("daemon-g1a");fixture.Create();int checks=0;
        void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        async Task Rejected(Func<Task> action,ErrorCode code,string name){try{await action();throw new Exception("Expected rejection: "+name);}catch(ProtocolException e){Check(e.Code==code,name);}}
        var options=new LaunchOptions(fixture.Root,fixture.PdfRoot,null);
        // Real production executable, not the P0 protocol probe.
        await using(var client=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot))
        {
            Check(client.Welcome.ProcessId!=Environment.ProcessId&&client.Welcome.Profile=="AppOnly","Production daemon owns the library in a separate process");
            bool locked=false;try{await using var host=new LegacyLibraryHost(options,_=>{});}catch(IOException){locked=true;}
            Check(locked,"Daemon excludes the previous in-process legacy host using app.lock");
            await Rejected(async()=>{await using var other=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot);},ErrorCode.Conflict,"A second real App client cannot acquire the writer lease");
            var init=Json(await client.Call("library.init",new {development=true}));
            Check(init.GetProperty("library").GetProperty("books").GetArrayLength()>0,"App bootstrap reads the existing catalog through production IPC");
            var snapshot=init.GetProperty("library").Deserialize<WebSnapshot>(Wire.Json)!;
            var originalBook=snapshot.Books.Single(b=>b.Id=="legacy-reading");
            var patch=new WebPatch(snapshot.Revision,[new(originalBook.Id,[..originalBook.Tags,"daemon-tag"],[..originalBook.Shelves,"daemon-shelf"],false,originalBook.Finished)],
                [..snapshot.Tags,new("daemon-tag","后台标签","#315bdc")],[..snapshot.Shelves,new("daemon-shelf","Daemon shelf")]);
            await client.Call("library.commit",patch);
            var filtered=Json(await client.Call("library.search",new WebQuery(Filters:[new("tag","daemon-tag"),new("shelf","daemon-shelf")]))).Deserialize<WebSnapshot>(Wire.Json)!;
            Check(filtered.Books.Count==1&&filtered.Books[0].Id==originalBook.Id&&!filtered.Books[0].Favorite&&filtered.Books[0].Page==originalBook.Page&&filtered.Books[0].LastOpened==originalBook.LastOpened,"Real IPC metadata commit and combined filters preserve reading progress");
            await Rejected(()=>client.Call("library.commit",patch),ErrorCode.InvalidRequest,"Stale metadata revision is rejected over IPC without replaying the edit");
            var book=Json(await client.Call("file.open",new{path=Path.Combine(fixture.PdfRoot,"existing-notes.pdf")}));string id=book.GetProperty("id").GetString()!;
            var opened=Json(await client.Call("pdf.open",new{id}));string session=opened.GetProperty("session").GetString()!;
            Check(opened.GetProperty("outline").GetArrayLength()==2,"Chinese PDF outline survives the daemon boundary");
            var text=Json(await client.Call("pdf.text",new{session,page=1}));
            Check(text.GetRawText().Contains("\\u4E2D",StringComparison.OrdinalIgnoreCase)||string.Concat(text.EnumerateArray().Select(g=>g.GetProperty("text").GetString())).Contains("中文"),"Chinese searchable text survives the daemon boundary");
            var notes=Json(await client.Call("pdf.notes",new{session}));Check(notes.GetArrayLength()==2,"Existing PDF annotations remain readable");
            var bmp=(byte[])(await client.Call("pdf.render",new{session,page=1,width=1200}))!;
            using(var original=new PdfDocument(Path.Combine(fixture.PdfRoot,"existing-notes.pdf")))Check(bmp.Length>Wire.ControlBytes&&bmp[0]=='B'&&bmp[1]=='M'&&bmp.AsSpan(54).SequenceEqual(original.Render(1,1200).Pixels),"Bounded compressed image transfer restores every PDFium pixel exactly");
            await client.Call("bookmarks.write",new{id,bookmarks=new[]{new PageBookmark(2,"Daemon","中文书签")}});
            Check(Json(await client.Call("bookmarks.read",new{id})).EnumerateArray().Single().GetProperty("note").GetString()=="中文书签","Legacy bookmark write and read work over IPC");
            await client.Call("library.progress",new{id,page=3,pages=4,opened=true});
            var marks=new[]{new WebMark("daemon-note",1,"note",Point:[.5,.4],Comment:"后台批注")};
            await client.Call("draft.write",new{id,marks,version=opened.GetProperty("fileVersion").GetString(),size=opened.GetProperty("fileSize").GetInt64()});
            Check(Json(await client.Call("draft.read",new{id})).GetArrayLength()==1,"Legacy draft keeps the original version/size semantics");
            var export=(byte[])(await client.Call("pdf.export",new{session,marks}))!;
            using(var pdf=new PdfDocument(export))Check(pdf.ReadNotes(1).Any(n=>n.Text=="后台批注"),"Exported PDF bytes survive content transfer and PDFium readback");
            await client.Call("pdf.save",new{session,marks});
            Check(Json(await client.Call("draft.read",new{id})).GetArrayLength()==0,"Original save retains the legacy draft clearing behavior");
            using(var saved=new PdfDocument(Path.Combine(fixture.PdfRoot,"existing-notes.pdf")))Check(saved.ReadNotes(1).Any(n=>n.Text=="后台批注")&&saved.ReadNotes(2).Count>0,"Actual isolated original contains new and existing annotations");
            string large=new('x',2*1024*1024);
            await client.Call("draft.write",new{id="legacy-reading",marks=new[]{new{comment=large}}});
            // Raw legacy storage inspection later verifies the large upload; bad envelopes are not reinterpreted as valid Notes.
            Check(Json(await client.Call("settings.read")).GetProperty("roots").EnumerateArray().All(p=>Catalog.Within(p.GetString()!,fixture.PdfRoot)),"Daemon indexing remains confined to the fixture root");
            await client.Call("daemon.pause");
            Check(Json(await client.Call("bookmarks.read",new{id})).GetArrayLength()==1,"Recovery pause leaves current bookmarks readable");
            await Rejected(()=>client.Call("bookmarks.write",new{id,bookmarks=Array.Empty<PageBookmark>()}),ErrorCode.ReadOnly,"Recovery pause rejects domain writes on the server");
            await client.Call("daemon.resume");
            fixture.Write("accepted.json",new{id,libraryId=client.Welcome.LibraryId,pid=client.Welcome.ProcessId});
        }
        await Task.Delay(150);
        var manifest=LegacyStore.Preflight(fixture.Root)!;
        await TransferChecks(fixture,Check);
        await Rejected(async()=>{await using var wrong=await DaemonClient.Connect(fixture.Root,Service,App,hello:new(fixture.Root,"wrong-library",1,5,DaemonWire.Version,"AppOnly"));},ErrorCode.LibraryMismatch,"A wrong library identity is rejected without falling back");
        await Rejected(async()=>{await using var old=await DaemonClient.Connect(fixture.Root,Service,App,hello:new(fixture.Root,manifest.LibraryId,1,5,"0.3.3","AppOnly"));},ErrorCode.UpgradeRequired,"An incompatible binary cannot become the legacy writer");
        await Rejected(async()=>{await using var changed=await DaemonClient.Connect(fixture.Root,Service,App,Path.Combine(fixture.PdfRoot,"copy"));},ErrorCode.LibraryMismatch,"An explicit scan root cannot silently attach to a differently scoped owner");
        await using(var reconnected=await DaemonClient.Connect(fixture.Root,Service,App))
        {
            var accepted=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root,"accepted.json"))).RootElement;
            Check(reconnected.Welcome.ProcessId==accepted.GetProperty("pid").GetInt32(),"Window disconnect/reconnect keeps the live daemon and library identity");
            await reconnected.Call("daemon.stop");
            using var daemon=Process.GetProcessById(reconnected.Welcome.ProcessId);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await daemon.WaitForExitAsync(timeout.Token);
        }
        using(var old=new Catalog(fixture.CurrentDatabase))
        {
            string id=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root,"accepted.json"))).RootElement.GetProperty("id").GetString()!;
            Check(old.Get(id).Page==3&&old.ReadBookmarks(id).Single().Note=="中文书签","Current legacy Catalog reopens accepted progress and bookmarks after daemon drain");
            Check(old.Setting("webDraft:legacy-reading")!.Length>2*1024*1024,"Large request body reached the actual SQLite setting intact");
            var edited=old.Get("legacy-reading");
            Check(edited.Tags.Contains("后台标签")&&edited.Shelves.Contains("Daemon shelf")&&!edited.Favorite&&edited.Page==2&&DaemonWire.SamePath(edited.Path,Path.Combine(fixture.PdfRoot,"reading.pdf")),"Persisted tags and virtual shelves retain the original PDF path and page after shutdown");
        }
        await using(var restarted=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot))
        {
            Check(restarted.Welcome.LibraryId==manifest.LibraryId,"Daemon process restart preserves the library identity");await restarted.Call("daemon.stop");
            using var daemon=Process.GetProcessById(restarted.Welcome.ProcessId);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await daemon.WaitForExitAsync(timeout.Token);
        }
        GuardChecks(fixture,Check);
        OldBinaryRead(fixture,Check);
        await LifecycleChecks(Check);
        fixture.Write("daemon-verification.json",new{checks,executable=Service,scope="Production daemon and client, real SQLite/PDF, single writer, compatibility, large transfers and lifecycle; App visual verification separate"});
        Console.WriteLine($"Verified {checks} daemon checks. Evidence: {fixture.Root}");
    }
    static void GuardChecks(SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        var future=Path.Combine(fixture.Root,"future.db");
        using(var db=new SqliteConnection($"Data Source={future};Pooling=False")){db.Open();using var command=db.CreateCommand();command.CommandText="CREATE TABLE preserved(value TEXT); INSERT INTO preserved VALUES('keep'); PRAGMA user_version=99;";command.ExecuteNonQuery();}
        var before=SHA256.HashData(File.ReadAllBytes(future));bool rejected=false;try{using var catalog=new Catalog(future);}catch(InvalidDataException){rejected=true;}
        check(rejected&&before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(future))),"Future schema is rejected before any writable open or DDL");
        var manifest=Path.Combine(fixture.Root,LegacyStore.ManifestName);string original=File.ReadAllText(manifest);
        File.WriteAllText(manifest,original.Replace("\"library.db\"","\"other.db\""));rejected=false;
        before=DatabaseHash(fixture.CurrentDatabase);
        try{using var host=new AsyncScope(new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{}));}catch(InvalidDataException){rejected=true;}
        check(rejected&&before.SequenceEqual(DatabaseHash(fixture.CurrentDatabase)),"Manifest mismatch stops ownership before database changes");File.WriteAllText(manifest,original);
        string backup=LegacyStore.Backup(fixture.CurrentDatabase);
        var recovery=Path.Combine(fixture.Root,"recovery");LegacyStore.Restore(recovery,backup);
        using(var recovered=new Catalog(Path.Combine(recovery,"library.db")))
            check(recovered.Setting("webDraft:legacy-reading")!.Length>2*1024*1024,"Consistent backup and explicit offline restore preserve actual accepted values");
        var floor=Path.Combine(fixture.Root,"newer-writer.db");File.Copy(backup,floor);
        LegacyStore.Inspect(floor);
        using(var db=new SqliteConnection($"Data Source={floor};Pooling=False"))
        {db.Open();using var command=db.CreateCommand();command.CommandText="INSERT INTO settings(key,value) VALUES('minimumWriter','9.0.0') ON CONFLICT(key) DO UPDATE SET value='9.0.0'";command.ExecuteNonQuery();}
        before=DatabaseHash(floor);rejected=false;try{using var catalog=new Catalog(floor);}catch(InvalidDataException){rejected=true;}
        check(rejected&&before.SequenceEqual(DatabaseHash(floor)),"Minimum writer guard rejects a newer writer floor without modifying legacy schema 5");
    }
    sealed class AsyncScope(LegacyLibraryHost host):IDisposable{public void Dispose()=>host.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    static byte[] DatabaseHash(string path){using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);return SHA256.HashData(file);}
    static void OldBinaryRead(SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        string old=Environment.GetEnvironmentVariable("LEAF_LEGACY_CORE")??Path.Combine(SharedLibraryFixtures.Repository,".qa","shared-library","app-build","Leaf.Core.dll");
        if(!File.Exists(old))throw new FileNotFoundException("Provide the retained pre-daemon 0.3.3 Core binary for G1a compatibility verification.",old);
        var context=new System.Runtime.Loader.AssemblyLoadContext("legacy-0.3.3",isCollectible:true);
        var assembly=context.LoadFromAssemblyPath(old);var type=assembly.GetType("Leaf.Core.Catalog")!;
        using(var reader=(IDisposable)Activator.CreateInstance(type,fixture.CurrentDatabase)!)
        {
            string id=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root,"accepted.json"))).RootElement.GetProperty("id").GetString()!;
            var book=type.GetMethod("Get")!.Invoke(reader,[id])!;
            var bookmarks=(System.Collections.IEnumerable)type.GetMethod("ReadBookmarks")!.Invoke(reader,[id])!;
            var bookmark=bookmarks.Cast<object>().Single();
            check((int)book.GetType().GetProperty("Page")!.GetValue(book)! == 3&&(string)bookmark.GetType().GetProperty("Note")!.GetValue(bookmark)! == "中文书签","Retained 0.3.3 binary reads new daemon progress and bookmarks from the current database");
        }
        fixture.Write("legacy-binary.json",new{path=old,sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(old))),scope="Retained pre-daemon Core assembly from 0.3.3 App output, loaded without recompilation; current accepted database, no snapshot rollback"});context.Unload();
    }
    static async Task TransferChecks(SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        await using var pipe=DaemonWire.Client(DaemonWire.PipeName(fixture.Root));await pipe.ConnectAsync(3000);
        var queued=new Dictionary<string,JsonElement>();
        async Task<JsonElement> Read(string id)
        {
            if(queued.Remove(id,out var found))return found;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while(true)
            {
                using var next=await FramedJson.ReadAsync(pipe,timeout.Token)??throw new IOException("Disconnected.");
                if(!next.RootElement.TryGetProperty("id",out var key))continue;
                var value=next.RootElement.Clone();if(key.GetString()==id)return value;queued[key.GetString()!]=value;
            }
        }
        await FramedJson.WriteAsync(pipe,new{id="hello",method="hello",payload=new AppHello(fixture.Root,LegacyStore.Preflight(fixture.Root)!.LibraryId,1,5,DaemonWire.Version,"AppOnly")});await Read("hello");
        string large=fixture.CreateLargePdf();await FramedJson.WriteAsync(pipe,new{id="file",method="file.open",payload=new{path=large}});string largeId=(await Read("file")).GetProperty("value").GetProperty("id").GetString()!;
        await FramedJson.WriteAsync(pipe,new{id="open",method="pdf.open",payload=new{id=largeId}});var opened=await Read("open");string session=opened.GetProperty("value").GetProperty("session").GetString()!;
        for(int i=0;i<2;i++){await FramedJson.WriteAsync(pipe,new{id="render"+i,method="pdf.export",payload=new{session,marks=Array.Empty<object>()}});check((await Read("render"+i)).TryGetProperty("content",out _),"Production PDF export offers bounded content slot "+(i+1));}
        var clock=Stopwatch.StartNew();await FramedJson.WriteAsync(pipe,new{id="ping",method="daemon.status",payload=new{}});await Read("ping");clock.Stop();
        check(clock.ElapsedMilliseconds<50,"Two stalled real PDF transfers leave control responsive under 50 ms");
        await FramedJson.WriteAsync(pipe,new{id="render2",method="pdf.export",payload=new{session,marks=Array.Empty<object>()}});
        check((await Read("render2")).GetProperty("error").GetProperty("code").GetString()=="ResourceLimit","Third large transfer is rejected within the production resource bound");
        for(int i=0;i<2;i++)
        {
            await FramedJson.WriteAsync(pipe,new{id="cancel"+i,method="request.cancel",payload=new{requestId="render"+i}});await Read("cancel"+i);
        }
        await FramedJson.WriteAsync(pipe,new{id="small",method="bookmarks.read",payload=new{id="legacy-reading"}});
        check((await Read("small")).GetProperty("ok").GetBoolean(),"Transfer cancellation leaves normal library requests usable");
        await FramedJson.WriteAsync(pipe,new{id="inflate",method="bookmarks.write",deflated="",length=Wire.ControlBytes+1});
        check((await Read("inflate")).GetProperty("error").GetProperty("code").GetString()=="ResourceLimit","Compressed requests cannot exceed the expanded control bound");
        pipe.Dispose();await Task.Delay(150);
    }
    static async Task LifecycleChecks(Action<bool,string> check)
    {
        var fixture=new SharedLibraryFixtures("daemon-lifecycle");fixture.Create();
        Process Start(int idle=1)
        {
            var info=new ProcessStartInfo(Service){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
            foreach(var arg in new[]{"--data-dir",fixture.Root,"--scan-root",fixture.PdfRoot,"--app-executable",App,"--idle-seconds",idle.ToString()})info.ArgumentList.Add(arg);
            return Process.Start(info)!;
        }
        using(var oldLock=new FileStream(Path.Combine(fixture.Root,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        {
            using var refused=Start();await refused.WaitForExitAsync();
            check(refused.ExitCode==1&&!File.Exists(Path.Combine(fixture.Root,LegacyStore.ManifestName)),"Existing legacy App lock prevents daemon takeover and manifest adoption");
        }
        using var first=Start();using var second=Start();
        await using(var client=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot,start:false))
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var loser=client.Welcome.ProcessId==first.Id?second:first;await loser.WaitForExitAsync(timeout.Token);
            check(loser.ExitCode==1&&(client.Welcome.ProcessId==first.Id||client.Welcome.ProcessId==second.Id),"Two competing daemon launches yield exactly one database owner");
            var opened=Json(await client.Call("pdf.open",new{id="legacy-reading"}));string session=opened.GetProperty("session").GetString()!;
            var accepted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            client.Event+=value=>{if(value.GetProperty("event").GetString()=="request-accepted")accepted.TrySetResult();};
            var marks=Enumerable.Range(0,2500).Select(i=>new WebMark("drain-"+i,1,"note",Point:[.2,.3],Comment:"断线继续 "+i)).ToArray();
            var save=client.Call("pdf.save",new{session,marks});await accepted.Task.WaitAsync(timeout.Token);await client.DisposeAsync();
            try{await save;}catch(Exception e)when(e is ProtocolException or OperationCanceledException){}
            using var owner=Process.GetProcessById(client.Welcome.ProcessId);await owner.WaitForExitAsync(timeout.Token);
            check(owner.ExitCode==0,"Idle shutdown waits for an accepted save after the App disconnects");
        }
        using(var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"reading.pdf")))check(pdf.ReadNotes(1).Count==2500,"Disconnected accepted save writes all 2500 notes to the isolated PDF");
        using(var catalog=new Catalog(fixture.CurrentDatabase))check(catalog.Setting("webDraft:legacy-reading")=="[]","Drained save completes its legacy database update before releasing ownership");
    }
}
