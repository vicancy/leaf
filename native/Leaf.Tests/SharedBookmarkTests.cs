using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SharedBookmarkTests
{
    public static async Task PrepareSample()
    {
        var fixture=new SharedLibraryFixtures("bookmarks-sample");fixture.Create();string large=fixture.CreateLargePdf();
        await using(var host=new LibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{}))host.Catalog.Discover([new FileInfo(large),new FileInfo(Path.Combine(fixture.PdfRoot,"long-document.pdf"))]);
        fixture.AssertIsolated(fixture.CurrentDatabase);Console.WriteLine(fixture.Root);
    }
    public static async Task ConcurrentLoad()
    {
        var fixture=new SharedLibraryFixtures("bookmarks-load");fixture.Create();string large=fixture.CreateLargePdf(),id;
        await using(var host=new LibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){host.Catalog.Discover([new FileInfo(large)]);id=host.Catalog.FindPath(large)!.Id;}
        var inputs=Enumerable.Range(0,80).Select(i=>Path.Combine(fixture.PdfRoot,$"discovery-{i}.pdf")).ToArray();foreach(string input in inputs)File.Copy(Path.Combine(fixture.PdfRoot,"reading.pdf"),input);
        string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using var app=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot);await using var browser=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot);
        await app.Call("client.open");await browser.Call("client.open");var pdf=Json(await app.Call("pdf.open",new{id}));var opened=Json(await browser.Call("document.open",new{documentId=id}));string token=opened.GetProperty("sessionId").GetString()!,revision=opened.GetProperty("revision").GetProperty("revisionId").GetString()!;
        var controls=new List<double>();var renders=new List<double>();var watch=Stopwatch.StartNew();
        var discovery=Task.Run(async()=>{foreach(string input in inputs)await app.Call("file.open",new{path=input});});
        var rendering=Task.Run(async()=>{for(int page=1;page<=32;page++){var time=Stopwatch.StartNew();await app.Call("pdf.render",new{session=pdf.GetProperty("session").GetString(),page,width=800});renders.Add(time.Elapsed.TotalMilliseconds);}});
        long offset=0;using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);while(offset<new FileInfo(large).Length){var part=Json(await browser.Call("document.read",new{sessionId=token,revisionId=revision,offset,length=184320}));byte[] bytes=part.GetProperty("data").GetBytesFromBase64();hash.AppendData(bytes);offset+=bytes.Length;await browser.Call("stream.ack",new{sessionId=token,revisionId=revision,nextOffset=offset});var ping=Stopwatch.StartNew();await browser.Call("daemon.status");controls.Add(ping.Elapsed.TotalMilliseconds);}
        await Task.WhenAll(discovery,rendering);double controlP95=controls.Order().ElementAt((int)Math.Ceiling(controls.Count*.95)-1);
        bool valid=Convert.ToHexString(hash.GetHashAndReset())==opened.GetProperty("revision").GetProperty("sha256").GetString()&&controlP95<=50;
        fixture.Write("bookmark-concurrent-load.json",new{profile="NotesExport",passed=valid,bytes=offset,discoveredFiles=inputs.Length,renderedPages=renders.Count,elapsedMs=watch.Elapsed.TotalMilliseconds,controlP95Ms=controlP95,controls,renders,scope="Production daemon: fixed content reader, App rendering and file discovery concurrently; no full-disk NTFS worker"});
        using var owner=Process.GetProcessById(app.Welcome.ProcessId);await app.Call("daemon.stop");await owner.WaitForExitAsync();if(!valid)throw new Exception("Concurrent reader control or checksum failed: "+fixture.Root);Console.WriteLine( "Concurrent load passed: "+fixture.Root);
    }
    static JsonElement Json(object? value)=>value is JsonElement json?json:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("bookmarks-g1");fixture.Create();int checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        var manifest=LibraryStore.Preflight(fixture.Root)!;
        string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using(var first=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        await using(var second=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        {
            Check(first.Welcome.DesktopLease&&!second.Welcome.DesktopLease,"Two shared clients retain exactly one desktop session");
            var a=Json(await first.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;var b=Json(await second.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;
            var list=Json(await first.Call("bookmark.list",new{documentId="reading"}));Check(list.GetProperty("items").GetArrayLength()==2,"Bookmarks are read through the production daemon");
            var rows=list.GetProperty("items").EnumerateArray().Select(x=>x.Deserialize<Bookmark>(Wire.Json)!).ToArray();
            foreach(var invalid in new[]{Json(new{pageIndex=1}),Json(new{note=(string?)null})})
            {
                var invalidResponse=Json(await first.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=invalid}));
                Check(!invalidResponse.GetProperty("ok").GetBoolean()&&invalidResponse.GetProperty("error").GetProperty("code").GetString()=="InvalidRequest","Production bookmark validation rejects reanchoring and explicit null through text edits");
            }
            var command=new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=new{note="来自桌面"}};
            var changes=await Task.WhenAll(first.Call("bookmark.update",command),second.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="reading",bookmarkId=rows[1].BookmarkId,expectedVersion=1,changes=new{title="来自另一个 reader"}}));
            Check(changes.All(x=>Json(x).GetProperty("ok").GetBoolean()),"Concurrent clients editing different bookmarks both commit");
            var replay=Json(await first.Call("bookmark.update",command));Check(replay.GetRawText()==Json(changes[0]).GetRawText(),"An exact operation retry returns its original durable result");
            var conflict=Json(await second.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=new{note="must not overwrite"}}));
            Check(!conflict.GetProperty("ok").GetBoolean()&&conflict.GetProperty("error").GetProperty("code").GetString()=="Conflict"&&conflict.GetProperty("error").GetProperty("details").GetProperty("note").GetString()=="来自桌面","Same-row conflict returns the current value without overwriting it");
            bool mismatch=false;try{await first.Call("bookmark.update",new{command.operationId,command.writerEpoch,command.documentId,command.bookmarkId,command.expectedVersion,changes=new{note="different"}});}catch(ProtocolException e){mismatch=e.Code==ErrorCode.InvalidRequest;}Check(mismatch,"Reusing an operation ID for a different intent is rejected");
            var resumed=Json(await second.Call("client.open",new{token=a.Token})).Deserialize<SharedClient>(Wire.Json)!;
            Check(resumed.ClientId==a.ClientId&&Json(await second.Call("operation.receipt",new{writerEpoch=a.WriterEpoch,operationId=command.operationId})).GetProperty("ok").GetBoolean(),"Client identity and receipts survive a new connection");
            await second.Call("client.open",new{token=b.Token});
            var events=Json(await second.Call("events.read",new{cursor=list.GetProperty("eventCursor").GetString()}));Check(events.GetProperty("events").GetArrayLength()==2,"Durable event replay contains both independent commits exactly once");
            var openA=Json(await first.Call("document.open",new{documentId="reading"}));var openB=Json(await second.Call("document.open",new{documentId="mixed"}));
            string session=openA.GetProperty("sessionId").GetString()!,revision=openA.GetProperty("revision").GetProperty("revisionId").GetString()!;
            var chunk=Json(await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=131072}));Check(chunk.GetProperty("sha256").GetString()==Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(chunk.GetProperty("data").GetString()!))),"Fixed-version content chunks carry a verified checksum");
            await first.Call("stream.ack",new{sessionId=session,revisionId=revision,nextOffset=chunk.GetProperty("length").GetInt32()});
            bool stolen=false;try{await second.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=100});}catch(ProtocolException e){stolen=e.Code==ErrorCode.Forbidden;}Check(stolen,"A second reader cannot read another client's session");
            File.Copy(Path.Combine(fixture.PdfRoot,"mixed-pages.pdf"),Path.Combine(fixture.PdfRoot,"reading.pdf"),true);
            var changed=Json(await second.Call("document.open",new{documentId="reading"}));var fixedChunk=Json(await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=131072}));
            Check(fixedChunk.GetProperty("sha256").GetString()==chunk.GetProperty("sha256").GetString()&&changed.GetProperty("revision").GetProperty("revisionId").GetString()!=revision,"External replacement creates a new revision while an old session keeps its exact bytes");
            await first.Call("stream.ack",new{sessionId=session,revisionId=revision,nextOffset=fixedChunk.GetProperty("length").GetInt32()});
            for(int i=0;i<4;i++)await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=i*100,length=100});
            bool bounded=false;try{await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=400,length=100});}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}
            var control=Stopwatch.StartNew();await first.Call("daemon.status");Check(bounded&&control.ElapsedMilliseconds<50,"Four unacknowledged chunks bound a slow reader while control remains responsive");
            await first.Call("stream.cancel",new{sessionId=session});
            var status=Json(await first.Call("daemon.pause"));
            var pausedOpen=Json(await first.Call("document.open",new{documentId="reading"}));
            Check(pausedOpen.GetProperty("revision").GetProperty("revisionId").GetString()==changed.GetProperty("revision").GetProperty("revisionId").GetString(),"Paused shared readers use the fixed head without publishing a new revision");
            await first.Call("session.close",new{sessionId=pausedOpen.GetProperty("sessionId").GetString()});await first.Call("daemon.resume");
            var needsReview=Json(await first.Call("bookmark.list",new{documentId="reading"}));Check(needsReview.GetProperty("items").EnumerateArray().All(x=>x.GetProperty("needsReview").GetBoolean()),"External content changes mark old bookmark anchors for review");
            fixture.Write("shared-accepted.json",new{a.ClientId,a.Token,a.WriterEpoch,command.operationId,libraryId=manifest.LibraryId});
            using var owner=Process.GetProcessById(first.Welcome.ProcessId);await first.Call("daemon.stop");await owner.WaitForExitAsync();
        }
        using(var catalog=new Catalog(Path.Combine(fixture.Root,manifest.Store)))
        {
            Check(catalog.Get("reading").Page==2&&catalog.Get("reading").Tags.Contains("中文"),"Bookmark commands leave metadata, tags and progress unchanged");
            MoreChecks(catalog,fixture,Check);
            await ResourceChecks(catalog,fixture,Check);
            string large=fixture.CreateLargePdf();catalog.Discover([new FileInfo(large)]);
        }
        fixture.Write("bookmark-verification.json",new{checks,manifest,scope="Production daemon, isolated PDFs and SQLite; UI and browser acceptance separate"});
        Console.WriteLine($"Verified {checks} shared bookmark checks. Evidence: {fixture.Root}");
    }
    static async Task ResourceChecks(Catalog catalog,SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        using var content=new SharedContent(catalog);SharedClient Client(int i)=>new("resource-"+i+":connection","","",long.MaxValue);
        var sessions=new List<(SharedClient Client,string Id)>();
        for(int i=0;i<8;i++){var client=Client(i/2);var opened=Json(await content.Open(client,"reading",null,CancellationToken.None));sessions.Add((client,opened.GetProperty("sessionId").GetString()!));}
        bool bounded=false;try{await content.Open(Client(9),"reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"The shared service limits live PDF sessions to eight");
        content.Close(sessions[7].Client,sessions[7].Id);bounded=false;try{await content.Open(Client(0) with{ClientId="resource-0:other-connection"},"reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"The two-reader limit follows stable client identity across connections");
        foreach(var entry in sessions)content.Disconnect(entry.Client.ClientId);
        var samples=new List<long>();for(int i=0;i<25;i++){var opened=Json(await content.Open(Client(0),"reading",null,CancellationToken.None));content.Read(Client(0),opened.GetProperty("sessionId").GetString()!,opened.GetProperty("revision").GetProperty("revisionId").GetString()!,0,100);content.Disconnect(Client(0).ClientId);if(i%5==4){GC.Collect();GC.WaitForPendingFinalizers();samples.Add(GC.GetTotalMemory(true));}}
        check(samples.Max()-samples.Min()<16*1024*1024,"Twenty-five disconnected readers release their sessions without retained content growth");
        var session=Json(await content.Open(Client(0),"reading",null,CancellationToken.None));
        var registry=(System.Collections.IDictionary)typeof(SharedContent).GetField("_sessions",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(content)!;
        var held=registry[session.GetProperty("sessionId").GetString()!]!;held.GetType().GetField("LastRead")!.SetValue(held,Environment.TickCount64-120001);
        bool expired=false;try{content.Read(Client(0),session.GetProperty("sessionId").GetString()!,session.GetProperty("revision").GetProperty("revisionId").GetString()!,0,100);}catch(ProtocolException e){expired=e.Code==ErrorCode.Forbidden;}check(expired,"Expired read leases are reclaimed before content access");
        var gate=typeof(Catalog).GetField("_revisionGate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;var queued=new List<Task<object>>();using var cancel=new CancellationTokenSource();
        Monitor.Enter(gate);
        try{for(int i=0;i<8;i++)queued.Add(content.Open(Client(20+i),"reading",null,i==7?cancel.Token:CancellationToken.None));bounded=false;try{await content.Open(Client(99),"reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"Native document-open work has a bounded queue of eight");cancel.Cancel();}
        finally{Monitor.Exit(gate);}
        int cancelled=0;foreach(var task in queued)try{await task;}catch(OperationCanceledException){cancelled++;}check(cancelled==1,"Queued opens cancel without disposing a running native document");
        fixture.Write("bookmark-resources.json",new{reconnects=25,managedSamples=samples,sessionLimit=8,perClientLimit=2,openQueueLimit=8,leaseMilliseconds=120000});
    }
    static void MoreChecks(Catalog catalog,SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        var client=catalog.OpenSharedClient("App");var revision=catalog.HeadRevision("mixed")!;
        JsonElement Command(string method,object p)=>catalog.SharedBookmarkCommand(client,method,Json(p));
        string Op()=>Guid.NewGuid().ToString("N");
        var created=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title=string.Concat(Enumerable.Repeat("😀",200)),note="中文"});
        check(created.GetProperty("ok").GetBoolean(),"Unicode limits count scalar values consistently, including 200 astral characters");
        var item=created.GetProperty("value").Deserialize<Bookmark>(Wire.Json)!;
        var duplicate=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title="Duplicate",note=""});check(duplicate.GetProperty("error").GetProperty("code").GetString()=="AlreadyExists","The database enforces one active bookmark per page");
        var badAnchor=Command("bookmark.reanchor",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=item.DocumentId,bookmarkId=item.BookmarkId,expectedVersion=1,revisionId=catalog.HeadRevision("reading")!.RevisionId,pageIndex=0});check(!badAnchor.GetProperty("ok").GetBoolean(),"A bookmark cannot reference another document's revision");
        var deleted=Command("bookmark.delete",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=item.DocumentId,bookmarkId=item.BookmarkId,expectedVersion=1});
        var recreated=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title="Recreated",note=""});
        check(deleted.GetProperty("value").GetProperty("deleted").GetBoolean()&&recreated.GetProperty("value").GetProperty("bookmarkId").GetString()!=item.BookmarkId,"Delete frees the page and recreation uses a new identity");
        var moved=Command("bookmark.reanchor",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,bookmarkId=recreated.GetProperty("value").GetProperty("bookmarkId").GetString(),expectedVersion=1,revisionId=revision.RevisionId,pageIndex=2});check(moved.GetProperty("value").GetProperty("pageIndex").GetInt32()==2,"Explicit reanchor changes only the selected bookmark with CAS");
        string large=Path.Combine(fixture.PdfRoot,"bookmark-scale.pdf");WriteBlankPdf(large,1005);catalog.Discover([new FileInfo(large)]);string scaleId=catalog.FindPath(large)!.Id;var scaleRevision=catalog.CaptureRevision(scaleId).Revision;
        void Seed(RevisionRef revision,int count)
        {
            for(int i=0;i<count;i++)
            {
                var receipt=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=i,title="Bookmark "+i,note=new string('n',128)});
                if(!receipt.GetProperty("ok").GetBoolean())throw new Exception(receipt.ToString());
            }
        }
        Seed(scaleRevision,1000);
        var target=Json(catalog.SharedBookmarkList(client,scaleId)).GetProperty("items")[0].Deserialize<Bookmark>(Wire.Json)!;

        // Actual SQLite hooks, not mock call counts or source-text matching.
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;
        catalog.SetSetting("cold-test",new string('x',2*1024*1024));
        var changes=new List<string>();var reads=new HashSet<string>();
        SQLitePCL.strdelegate_update updated=(_,_,_,table,_)=>changes.Add(table);
        SQLitePCL.strdelegate_authorizer authorizer=(_,action,table,_,_,_)=>{if(action==SQLitePCL.raw.SQLITE_READ){reads.Add(table);if(table is "settings" or "tags" or "book_shelves")return SQLitePCL.raw.SQLITE_DENY;}return SQLitePCL.raw.SQLITE_OK;};
        SQLitePCL.raw.sqlite3_update_hook(db.Handle,updated,null);SQLitePCL.raw.sqlite3_set_authorizer(db.Handle,authorizer,null);
        try{var result=Command("bookmark.update",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=target.DocumentId,bookmarkId=target.BookmarkId,expectedVersion=target.Version,changes=new{note="One targeted change"}});check(result.GetProperty("ok").GetBoolean()&&changes.Order().SequenceEqual(new[]{"bookmarks","change_log","operation_receipts"}),"SQLite update hooks observe exactly target bookmark, event and receipt; cold payload reads are forbidden");}
        finally{SQLitePCL.raw.sqlite3_update_hook(db.Handle,(SQLitePCL.strdelegate_update)null!,null);SQLitePCL.raw.sqlite3_set_authorizer(db.Handle,(SQLitePCL.strdelegate_authorizer)null!,null);}
        fixture.Write("bookmark-sql-scope.json",new{changes,reads});
        using(var trigger=db.CreateCommand()){trigger.CommandText="CREATE TEMP TRIGGER fail_receipt BEFORE INSERT ON operation_receipts BEGIN SELECT RAISE(ABORT,'Injected receipt failure');END";trigger.ExecuteNonQuery();}
        bool failed=false;try{Command("bookmark.update",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=target.DocumentId,bookmarkId=target.BookmarkId,expectedVersion=target.Version+1,changes=new{note="must roll back"}});}catch(SqliteException){failed=true;}
        using(var trigger=db.CreateCommand()){trigger.CommandText="DROP TRIGGER fail_receipt";trigger.ExecuteNonQuery();}
        var current=Json(catalog.SharedBookmarkList(client,target.DocumentId)).GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("bookmarkId").GetString()==target.BookmarkId);
        check(failed&&current.GetProperty("note").GetString()=="One targeted change"&&current.GetProperty("version").GetInt64()==target.Version+1,"A receipt failure rolls back the entity update and event in the same transaction");
        using(var trigger=db.CreateCommand()){trigger.CommandText="CREATE TEMP TRIGGER fail_event BEFORE INSERT ON change_log BEGIN SELECT RAISE(ABORT,'Injected event failure');END";trigger.ExecuteNonQuery();}
        var eventFailure=Command("bookmark.update",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=target.DocumentId,bookmarkId=target.BookmarkId,expectedVersion=target.Version+1,changes=new{note="must also roll back"}});
        using(var trigger=db.CreateCommand()){trigger.CommandText="DROP TRIGGER fail_event";trigger.ExecuteNonQuery();}
        current=Json(catalog.SharedBookmarkList(client,target.DocumentId)).GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("bookmarkId").GetString()==target.BookmarkId);
        check(!eventFailure.GetProperty("ok").GetBoolean()&&current.GetProperty("note").GetString()=="One targeted change"&&current.GetProperty("version").GetInt64()==target.Version+1,"An event constraint failure rolls back the entity before recording the rejected receipt");
        long version=target.Version+1;var timings=new List<double>();for(int i=0;i<40;i++){var watch=Stopwatch.StartNew();var result=Command("bookmark.update",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=target.DocumentId,bookmarkId=target.BookmarkId,expectedVersion=version++,changes=new{note="Measured "+i}});if(!result.GetProperty("ok").GetBoolean())throw new Exception("Measured write failed.");timings.Add(watch.Elapsed.TotalMilliseconds);}
        double p95=timings.Order().ElementAt(37);fixture.Write("bookmark-performance.json",new{bookmarks=1000,coldSettingBytes=2*1024*1024,samplesMs=timings,p95Ms=p95,comparison="Core command including CAS/receipt/event, compared with G0 1000-item bookmark write limit 5 ms; not a browser transport measurement"});check(p95<=5,"One-row updates among 1,000 bookmarks meet the existing 5 ms Core p95 bound");
        var smallResults=new List<object>();
        foreach(int count in new[]{1,100})
        {
            string path=Path.Combine(fixture.PdfRoot,$"bookmark-scale-{count}.pdf");WriteBlankPdf(path,count);catalog.Discover([new FileInfo(path)]);var rev=catalog.CaptureRevision(catalog.FindPath(path)!.Id).Revision;
            Seed(rev,count);
            var first=Json(catalog.SharedBookmarkList(client,rev.DocumentId)).GetProperty("items")[0].Deserialize<Bookmark>(Wire.Json)!;var measured=new List<double>();
            for(int i=0;i<40;i++){var watch=Stopwatch.StartNew();var result=Command("bookmark.update",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=rev.DocumentId,bookmarkId=first.BookmarkId,expectedVersion=i+1,changes=new{note="Measured "+i}});if(!result.GetProperty("ok").GetBoolean())throw new Exception("Measured small write failed.");measured.Add(watch.Elapsed.TotalMilliseconds);}
            double bound=measured.Order().ElementAt(37);smallResults.Add(new{bookmarks=count,p95Ms=bound,samplesMs=measured});fixture.Write("bookmark-small-performance.json",smallResults);check(bound<=2,$"One-row updates among {count} bookmarks meet the existing 2 ms Core p95 bound");
        }
        fixture.Write("bookmark-small-performance.json",smallResults);
        using(var age=db.CreateCommand()){age.CommandText="UPDATE change_log SET created_at=0";age.ExecuteNonQuery();}bool expired=false;try{catalog.SharedEvents("0");}catch(ProtocolException e){expired=e.Code==ErrorCode.ResyncRequired;}check(expired,"An expired event cursor requires a fresh snapshot");
        using(var age=db.CreateCommand()){age.CommandText="UPDATE client_epochs SET expires_at=0";age.ExecuteNonQuery();}expired=false;try{Command("bookmark.delete",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=target.DocumentId,bookmarkId=target.BookmarkId,expectedVersion=target.Version+1});}catch(ProtocolException e){expired=e.Code==ErrorCode.ResyncRequired;}check(expired,"Expired writer epochs cannot execute old commands");
    }
    static void WriteBlankPdf(string path,int pages)
    {
        var objects=new List<string>{"<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Count "+pages+" /Kids ["+string.Join(' ',Enumerable.Range(3,pages).Select(id=>id+" 0 R"))+"] >>"};
        objects.AddRange(Enumerable.Repeat("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Resources << >> >>",pages));
        using var stream=File.Create(path);using var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(false));var offsets=new List<long>{0};writer.Write("%PDF-1.7\n");writer.Flush();
        for(int i=0;i<objects.Count;i++){offsets.Add(stream.Position);writer.Write($"{i+1} 0 obj\n{objects[i]}\nendobj\n");writer.Flush();}long xref=stream.Position;writer.Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");foreach(long offset in offsets.Skip(1))writer.Write($"{offset:0000000000} 00000 n \n");writer.Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
