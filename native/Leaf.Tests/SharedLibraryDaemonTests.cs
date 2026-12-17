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
            Check(client.Welcome.ProcessId!=Environment.ProcessId&&client.Welcome.Profile=="NotesExport","Production daemon owns the library in a separate process");
            bool locked=false;try{await using var host=new LibraryHost(options,_=>{});}catch(IOException){locked=true;}
            Check(locked,"Daemon excludes the second host using app.lock");
            await using(var secondary=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot))
                Check(!secondary.Welcome.DesktopLease,"Second client cannot acquire the active desktop render session");
            var init=Json(await client.Call("library.init",new {development=true}));
            Check(init.GetProperty("library").GetProperty("books").GetArrayLength()>0,"App bootstrap reads the existing catalog through production IPC");
            await client.Call("client.open");
            var book=Json(await client.Call("file.open",new{path=Path.Combine(fixture.PdfRoot,"existing-notes.pdf")}));string id=book.GetProperty("id").GetString()!;
            var opened=Json(await client.Call("pdf.open",new{id}));string session=opened.GetProperty("session").GetString()!;
            Check(opened.GetProperty("outline").GetArrayLength()==2,"Chinese PDF outline survives the daemon boundary");
            var text=Json(await client.Call("pdf.text",new{session,page=1}));
            Check(text.GetRawText().Contains("\\u4E2D",StringComparison.OrdinalIgnoreCase)||string.Concat(text.EnumerateArray().Select(g=>g.GetProperty("text").GetString())).Contains("中文"),"Chinese searchable text survives the daemon boundary");
            var notes=Json(await client.Call("annotation.list",new{documentId=id}));
            Check(notes.GetProperty("items").GetArrayLength()==2,"Existing annotations remain readable");
            var bmp=(byte[])(await client.Call("pdf.render",new{session,page=1,width=1200}))!;
            using(var original=new PdfDocument(Path.Combine(fixture.PdfRoot,"existing-notes.pdf")))Check(bmp.Length>Wire.ControlBytes&&bmp[0]=='B'&&bmp[1]=='M'&&bmp.AsSpan(54).SequenceEqual(original.Render(1,1200,includeAnnotations:false).Pixels),"Bounded compressed image transfer restores every PDFium pixel exactly");
            Check(Json(await client.Call("settings.read")).GetProperty("roots").EnumerateArray().All(p=>Catalog.Within(p.GetString()!,fixture.PdfRoot)),"Daemon indexing remains confined to the fixture root");
            await client.Call("daemon.pause");
            Check(Json(await client.Call("bookmark.list",new{documentId="reading"})).GetProperty("items").GetArrayLength()==2,"Pausing permits reads");
            await Rejected(()=>client.Call("bookmark.create",new{}),ErrorCode.ReadOnly,"Pausing blocks writes");
            await client.Call("daemon.resume");
            fixture.Write("accepted.json",new{id,libraryId=client.Welcome.LibraryId,pid=client.Welcome.ProcessId});
        }
        await Task.Delay(150);
        var manifest=LibraryStore.Preflight(fixture.Root)!;
        await TransferChecks(fixture,Check);
        await Rejected(async()=>{await using var wrong=await DaemonClient.Connect(fixture.Root,Service,App,hello:new(fixture.Root,"wrong-library",1,8,DaemonWire.Version,"NotesExport"));},ErrorCode.LibraryMismatch,"A wrong library identity is rejected without falling back");
        await Rejected(async()=>{await using var old=await DaemonClient.Connect(fixture.Root,Service,App,hello:new(fixture.Root,manifest.LibraryId,1,8,"0.3.3","NotesExport"));},ErrorCode.UpgradeRequired,"An incompatible binary cannot become the desktop owner");
        await Rejected(async()=>{await using var changed=await DaemonClient.Connect(fixture.Root,Service,App,Path.Combine(fixture.PdfRoot,"copy"));},ErrorCode.LibraryMismatch,"An explicit scan root cannot silently attach to a differently scoped owner");
        await using(var reconnected=await DaemonClient.Connect(fixture.Root,Service,App))
        {
            var accepted=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture.Root,"accepted.json"))).RootElement;
            Check(reconnected.Welcome.ProcessId==accepted.GetProperty("pid").GetInt32(),"Window disconnect/reconnect keeps the live daemon and library identity");
            await reconnected.Call("daemon.stop");
            using var daemon=Process.GetProcessById(reconnected.Welcome.ProcessId);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await daemon.WaitForExitAsync(timeout.Token);
        }
        await using(var restarted=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot))
        {
            Check(restarted.Welcome.LibraryId==manifest.LibraryId,"Daemon process restart preserves the library identity");await restarted.Call("daemon.stop");
            using var daemon=Process.GetProcessById(restarted.Welcome.ProcessId);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));await daemon.WaitForExitAsync(timeout.Token);
        }
        GuardChecks(fixture,Check);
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
        var manifest=Path.Combine(fixture.Root,LibraryStore.ManifestName);string original=File.ReadAllText(manifest);
        File.WriteAllText(manifest,original.Replace("\"library-notes.db\"","\"other.db\""));rejected=false;
        before=DatabaseHash(fixture.CurrentDatabase);
        try{using var host=new AsyncScope(new LibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{}));}catch(InvalidDataException){rejected=true;}
        check(rejected&&before.SequenceEqual(DatabaseHash(fixture.CurrentDatabase)),"Manifest mismatch stops ownership before database changes");File.WriteAllText(manifest,original);
        string backup=LibraryStore.Backup(fixture.CurrentDatabase);
        var recovery=Path.Combine(fixture.Root,"recovery");LibraryStore.Restore(recovery,backup);
        using(var recovered=new Catalog(Path.Combine(recovery,LibraryStore.StoreName)))
            check(recovered.Get("reading").Page==2,"Restore preserves the library reading position");
        var floor=Path.Combine(fixture.Root,"newer-writer.db");File.Copy(backup,floor);
        using(var db=new SqliteConnection($"Data Source={floor};Pooling=False"))
        {db.Open();using var command=db.CreateCommand();command.CommandText="INSERT INTO settings(key,value) VALUES('minimumWriter','9.0.0') ON CONFLICT(key) DO UPDATE SET value='9.0.0'";command.ExecuteNonQuery();}
        before=DatabaseHash(floor);rejected=false;try{using var catalog=new Catalog(floor);}catch(InvalidDataException){rejected=true;}
        check(rejected&&before.SequenceEqual(DatabaseHash(floor)),"Minimum writer guard rejects a newer writer floor without modifying the current store");
    }
    sealed class AsyncScope(LibraryHost host):IDisposable{public void Dispose()=>host.DisposeAsync().AsTask().GetAwaiter().GetResult();}
    static byte[] DatabaseHash(string path){using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);return SHA256.HashData(file);}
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
        await FramedJson.WriteAsync(pipe,new{id="hello",method="hello",payload=new AppHello(fixture.Root,LibraryStore.Preflight(fixture.Root)!.LibraryId,1,8,DaemonWire.Version,"NotesExport")});await Read("hello");
        string large=fixture.CreateLargePdf(incompressible:true);await FramedJson.WriteAsync(pipe,new{id="file",method="file.open",payload=new{path=large}});string largeId=(await Read("file")).GetProperty("value").GetProperty("id").GetString()!;
        await FramedJson.WriteAsync(pipe,new{id="open",method="pdf.open",payload=new{id=largeId}});var opened=await Read("open");string session=opened.GetProperty("value").GetProperty("session").GetString()!;
        await FramedJson.WriteAsync(pipe,new{id="client",method="client.open",payload=new{}});await Read("client");
        var sessions=new List<string>();
        for(int i=0;i<2;i++){
            await FramedJson.WriteAsync(pipe,new{id="render"+i,method="pdf.export-copy",payload=new{documentId=largeId}});
            var ticket=(await Read("render"+i)).GetProperty("value");
            sessions.Add(ticket.GetProperty("sessionId").GetString()!);
            check(ticket.GetProperty("revision").GetProperty("byteLength").GetInt64()>Wire.ControlBytes,"Export opened a bounded PDF stream");
        }
        var clock=Stopwatch.StartNew();await FramedJson.WriteAsync(pipe,new{id="ping",method="daemon.status",payload=new{}});await Read("ping");clock.Stop();
        check(clock.ElapsedMilliseconds<50,"Two stalled real PDF transfers leave control responsive under 50 ms");
        await FramedJson.WriteAsync(pipe,new{id="render2",method="pdf.export-copy",payload=new{documentId=largeId}});
        check((await Read("render2")).GetProperty("error").GetProperty("code").GetString()=="ResourceLimit","Third large transfer is rejected within the production resource bound");
        foreach(var sessionId in sessions)
        {
            await FramedJson.WriteAsync(pipe,new{id="cancel",method="stream.cancel",payload=new{sessionId}});
            await Read("cancel");
        }
        await FramedJson.WriteAsync(pipe,new{id="small",method="bookmark.list",payload=new{documentId="reading"}});
        check((await Read("small")).GetProperty("ok").GetBoolean(),"Transfer cancellation leaves normal library requests usable");
        await FramedJson.WriteAsync(pipe,new{id="inflate",method="bookmark.create",deflated="",length=Wire.ControlBytes+1});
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
        using(var libraryLock=new FileStream(Path.Combine(fixture.Root,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        {
            using var refused=Start();await refused.WaitForExitAsync();
            check(refused.ExitCode==1&&File.Exists(Path.Combine(fixture.Root,LibraryStore.ManifestName)),"An existing lock prevents daemon takeover");
        }
        using var first=Start();using var second=Start();
        await using(var client=await DaemonClient.Connect(fixture.Root,Service,App,fixture.PdfRoot,start:false))
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var loser=client.Welcome.ProcessId==first.Id?second:first;await loser.WaitForExitAsync(timeout.Token);
            check(loser.ExitCode==1&&(client.Welcome.ProcessId==first.Id||client.Welcome.ProcessId==second.Id),"Two competing daemon launches yield exactly one database owner");
            await client.Call("daemon.stop");
        }
    }
}
