using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SharedBookmarkTests
{
    public static async Task PrepareSample(bool unified=false)
    {
        var fixture=new SharedLibraryFixtures("bookmarks-sample");fixture.Create();string large=fixture.CreateLargePdf();
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{}))host.Catalog.Discover([new FileInfo(large),new FileInfo(Path.Combine(fixture.PdfRoot,"long-document.pdf"))]);
        fixture.AssertIsolated(fixture.CurrentDatabase);if(unified){BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);}Console.WriteLine(fixture.Root);
    }
    public static async Task ConcurrentLoad(bool unified=false)
    {
        var fixture=new SharedLibraryFixtures("bookmarks-load");fixture.Create();string large=fixture.CreateLargePdf(),id;
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){host.Catalog.Discover([new FileInfo(large)]);id=host.Catalog.FindPath(large)!.Id;}
        BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);
        if(unified){LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);}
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
        fixture.Write("bookmark-concurrent-load.json",new{profile=unified?"Library":"Bookmarks",passed=valid,bytes=offset,discoveredFiles=inputs.Length,renderedPages=renders.Count,elapsedMs=watch.Elapsed.TotalMilliseconds,controlP95Ms=controlP95,controls,renders,scope="Production daemon: fixed content reader, App rendering and file discovery concurrently; no full-disk NTFS worker"});
        using var owner=Process.GetProcessById(app.Welcome.ProcessId);await app.Call("daemon.stop");await owner.WaitForExitAsync();if(!valid)throw new Exception("Concurrent reader control or checksum failed: "+fixture.Root);Console.WriteLine("Concurrent "+(unified?"R3":"R2")+" load passed: "+fixture.Root);
    }
    static JsonElement Json(object? value)=>value is JsonElement json?json:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("bookmarks-g1");fixture.Create();int checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
        string original=LegacyStore.Backup(fixture.CurrentDatabase);byte[] sourceHash=SHA256.HashData(File.ReadAllBytes(original));
        try{BookmarkMigration.Prepare(fixture.Root,2);throw new Exception("Expected interruption");}catch(OperationCanceledException){}
        Check(LegacyStore.Preflight(fixture.Root)!.Profile=="AppOnly","Interrupted migration leaves the original manifest authoritative");
        var plan=BookmarkMigration.Prepare(fixture.Root);Check(plan.Prepared&&plan.Imported==3&&plan.Unresolved==3,"Migration resumes with stable mappings and preserves corrupt, missing and conflicting entries");
        var repeated=BookmarkMigration.Prepare(fixture.Root);Check(repeated.Imported==plan.Imported&&repeated.Unresolved==plan.Unresolved,"Migration dry run can be repeated without duplicate bookmarks");
        Check(SHA256.HashData(File.ReadAllBytes(LegacyStore.Backup(fixture.CurrentDatabase))).SequenceEqual(sourceHash),"Preparing bookmarks does not change the legacy source database");
        BookmarkMigration.Activate(fixture.Root);var manifest=LegacyStore.Preflight(fixture.Root)!;Check(manifest.Profile=="Bookmarks"&&manifest.Schema==6&&manifest.Store=="library-shared.db","Activation atomically selects the new store and profile");
        bool rejected=false;try{using var old=new Catalog(Path.Combine(fixture.Root,manifest.Store));}catch(InvalidDataException){rejected=true;}Check(rejected,"A legacy-only Catalog refuses the new store before writing");
        string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using(var first=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        await using(var second=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        {
            Check(first.Welcome.LegacyWriter&&!second.Welcome.LegacyWriter,"Two shared clients retain exactly one legacy App writer");
            var a=Json(await first.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;var b=Json(await second.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;
            var list=Json(await first.Call("bookmark.list",new{documentId="legacy-reading"}));Check(list.GetProperty("items").GetArrayLength()==2,"Migrated bookmarks are read through the production daemon");
            var rows=list.GetProperty("items").EnumerateArray().Select(x=>x.Deserialize<Bookmark>(Wire.Json)!).ToArray();
            foreach(var invalid in new[]{Json(new{pageIndex=1}),Json(new{note=(string?)null})})
            {
                var invalidResponse=Json(await first.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=invalid}));
                Check(!invalidResponse.GetProperty("ok").GetBoolean()&&invalidResponse.GetProperty("error").GetProperty("code").GetString()=="InvalidRequest","Production bookmark validation rejects reanchoring and explicit null through text edits");
            }
            var command=new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=new{note="来自桌面"}};
            var changes=await Task.WhenAll(first.Call("bookmark.update",command),second.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="legacy-reading",bookmarkId=rows[1].BookmarkId,expectedVersion=1,changes=new{title="来自另一个 reader"}}));
            Check(changes.All(x=>Json(x).GetProperty("ok").GetBoolean()),"Concurrent clients editing different bookmarks both commit");
            var replay=Json(await first.Call("bookmark.update",command));Check(replay.GetRawText()==Json(changes[0]).GetRawText(),"An exact operation retry returns its original durable result");
            var conflict=Json(await second.Call("bookmark.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="legacy-reading",bookmarkId=rows[0].BookmarkId,expectedVersion=1,changes=new{note="must not overwrite"}}));
            Check(!conflict.GetProperty("ok").GetBoolean()&&conflict.GetProperty("error").GetProperty("code").GetString()=="Conflict"&&conflict.GetProperty("error").GetProperty("details").GetProperty("note").GetString()=="来自桌面","Same-row conflict returns the current value without overwriting it");
            bool mismatch=false;try{await first.Call("bookmark.update",new{command.operationId,command.writerEpoch,command.documentId,command.bookmarkId,command.expectedVersion,changes=new{note="different"}});}catch(ProtocolException e){mismatch=e.Code==ErrorCode.InvalidRequest;}Check(mismatch,"Reusing an operation ID for a different intent is rejected");
            var resumed=Json(await second.Call("client.open",new{token=a.Token})).Deserialize<SharedClient>(Wire.Json)!;
            Check(resumed.ClientId==a.ClientId&&Json(await second.Call("operation.receipt",new{writerEpoch=a.WriterEpoch,operationId=command.operationId})).GetProperty("ok").GetBoolean(),"Client identity and receipts survive a new connection");
            await second.Call("client.open",new{token=b.Token});
            var events=Json(await second.Call("events.read",new{cursor=list.GetProperty("eventCursor").GetString()}));Check(events.GetProperty("events").GetArrayLength()==2,"Durable event replay contains both independent commits exactly once");
            var openA=Json(await first.Call("document.open",new{documentId="legacy-reading"}));var openB=Json(await second.Call("document.open",new{documentId="legacy-duplicate-page"}));
            string session=openA.GetProperty("sessionId").GetString()!,revision=openA.GetProperty("revision").GetProperty("revisionId").GetString()!;
            var chunk=Json(await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=131072}));Check(chunk.GetProperty("sha256").GetString()==Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(chunk.GetProperty("data").GetString()!))),"Fixed-version content chunks carry a verified checksum");
            await first.Call("stream.ack",new{sessionId=session,revisionId=revision,nextOffset=chunk.GetProperty("length").GetInt32()});
            bool stolen=false;try{await second.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=100});}catch(ProtocolException e){stolen=e.Code==ErrorCode.Forbidden;}Check(stolen,"A second reader cannot read another client's session");
            File.Copy(Path.Combine(fixture.PdfRoot,"mixed-pages.pdf"),Path.Combine(fixture.PdfRoot,"reading.pdf"),true);
            var changed=Json(await second.Call("document.open",new{documentId="legacy-reading"}));var fixedChunk=Json(await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=0,length=131072}));
            Check(fixedChunk.GetProperty("sha256").GetString()==chunk.GetProperty("sha256").GetString()&&changed.GetProperty("revision").GetProperty("revisionId").GetString()!=revision,"External replacement creates a new revision while an old session keeps its exact bytes");
            await first.Call("stream.ack",new{sessionId=session,revisionId=revision,nextOffset=fixedChunk.GetProperty("length").GetInt32()});
            for(int i=0;i<4;i++)await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=i*100,length=100});
            bool bounded=false;try{await first.Call("document.read",new{sessionId=session,revisionId=revision,offset=400,length=100});}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}
            var control=Stopwatch.StartNew();await first.Call("daemon.status");Check(bounded&&control.ElapsedMilliseconds<50,"Four unacknowledged chunks bound a slow reader while control remains responsive");
            await first.Call("stream.cancel",new{sessionId=session});
            var status=Json(await first.Call("daemon.pause"));
            var pausedOpen=Json(await first.Call("document.open",new{documentId="legacy-reading"}));
            Check(pausedOpen.GetProperty("revision").GetProperty("revisionId").GetString()==changed.GetProperty("revision").GetProperty("revisionId").GetString(),"Paused shared readers use the fixed head without publishing a new revision");
            await first.Call("session.close",new{sessionId=pausedOpen.GetProperty("sessionId").GetString()});await first.Call("daemon.resume");
            var pdf=Json(await first.Call("pdf.open",new{id="legacy-duplicate-page"}));string beforeRevision=pdf.GetProperty("revisionId").GetString()!;
            await first.Call("pdf.save",new{session=pdf.GetProperty("session").GetString(),marks=new[]{new WebMark("shared-save",2,"note",Point:[.5,.5],Comment:"Legacy notes preserved")}});
            var savedOpen=Json(await first.Call("pdf.open",new{id="legacy-duplicate-page"}));
            var anchored=Json(await first.Call("bookmark.list",new{documentId="legacy-duplicate-page"}));
            Check(savedOpen.GetProperty("revisionId").GetString()!=beforeRevision&&anchored.GetProperty("items").EnumerateArray().All(x=>!x.GetProperty("needsReview").GetBoolean()),"Verified legacy annotation save publishes a new revision with compatible bookmark anchors");
            var needsReview=Json(await first.Call("bookmark.list",new{documentId="legacy-reading"}));Check(needsReview.GetProperty("items").EnumerateArray().All(x=>x.GetProperty("needsReview").GetBoolean()),"External content changes mark old bookmark anchors for review");
            bool legacyBlocked=false;try{await first.Call("bookmarks.write",new{id="legacy-reading",bookmarks=Array.Empty<PageBookmark>()});}catch(ProtocolException e){legacyBlocked=e.Code==ErrorCode.Forbidden;}Check(legacyBlocked,"The old whole-array bookmark writer is disabled after activation");
            var report=Json(await first.Call("migration.review"));Check(report.GetArrayLength()==3&&report.EnumerateArray().Any(x=>x.GetProperty("rawJson").GetString()!.Contains("broken JSON")),"Unresolved imports expose their original values instead of an empty list");
            await UploadChecks(first,second,Check);
            fixture.Write("shared-accepted.json",new{a.ClientId,a.Token,a.WriterEpoch,command.operationId,libraryId=manifest.LibraryId});
            using var owner=Process.GetProcessById(first.Welcome.ProcessId);await first.Call("daemon.stop");await owner.WaitForExitAsync();
        }
        using(var catalog=new Catalog(Path.Combine(fixture.Root,manifest.Store),true))
        {
            var counts=catalog.MigrationCounts();Check(counts==(3,4),"Migration reports and mappings survive production daemon shutdown");
            Check(catalog.Get("legacy-reading").Page==2&&catalog.Get("legacy-reading").Tags.Contains("中文"),"Bookmark commands leave metadata, tags and progress unchanged");
            MoreChecks(catalog,fixture,Check);
            await ResourceChecks(catalog,fixture,Check);
            string large=fixture.CreateLargePdf();catalog.Discover([new FileInfo(large)]);
        }
        Check(Json(BookmarkMigration.SourceStatus(fixture.Root)).GetProperty("status").GetString()=="unchanged","The frozen source fingerprint matches after shared writes");
        using(var legacy=new Catalog(fixture.CurrentDatabase))legacy.SetSetting("separate-legacy-edit","preserve this branch");
        Check(Json(BookmarkMigration.SourceStatus(fixture.Root)).GetProperty("status").GetString()=="changed","Separate legacy changes are reported without being reimported");
        fixture.Write("bookmark-verification.json",new{checks,plan,manifest,scope="Production daemon, isolated PDFs and SQLite; UI and browser acceptance separate"});
        Console.WriteLine($"Verified {checks} shared bookmark checks. Evidence: {fixture.Root}");
    }
    static async Task UploadChecks(DaemonClient first,DaemonClient second,Action<bool,string> check)
    {
        string raw="[{broken JSON "+string.Concat(Enumerable.Repeat("原文😀",50000));byte[] bytes=System.Text.Encoding.UTF8.GetBytes(raw);
        async Task<object?> Import(bool dryRun)
        {
            var upload=Json(await first.Call("migration.upload.begin",new{@namespace="large-import",legacyId="missing",byteLength=bytes.Length,sha256=Convert.ToHexString(SHA256.HashData(bytes))}));string id=upload.GetProperty("uploadId").GetString()!;
            if(dryRun){bool denied=false;try{await second.Call("migration.upload.chunk",new{uploadId=id,offset=0,data=Convert.ToBase64String(bytes[..100])});}catch(ProtocolException e){denied=e.Code==ErrorCode.Forbidden;}check(denied,"An import upload is bound to its connection");}
            for(int offset=0;offset<bytes.Length;offset+=65536)await first.Call("migration.upload.chunk",new{uploadId=id,offset,data=Convert.ToBase64String(bytes.AsSpan(offset,Math.Min(65536,bytes.Length-offset)))});
            return await first.Call("migration.upload.finish",new{uploadId=id,dryRun});
        }
        var preview=Json(await Import(true));check(preview.GetProperty("unresolved").GetInt32()==1&&Json(await first.Call("migration.review")).GetArrayLength()==3,"Large import preview retains its fixed source without changing bookmarks or review items");
        await Import(false);var report=Json(await first.Call("migration.review"));var item=report.EnumerateArray().Single(x=>x.GetProperty("rawLength").GetInt32()>10000);
        check(System.Text.Encoding.UTF8.GetByteCount(report.GetRawText())<128*1024&&item.GetProperty("rawJson").GetString()!.Length<=2048,"A large unresolved raw item cannot overflow the review control response");
        var restored=new System.Text.StringBuilder();int next=0;
        do{var part=Json(await first.Call("migration.raw",new{@namespace=item.GetProperty("namespace").GetString(),legacyId=item.GetProperty("legacyId").GetString(),offset=next}));restored.Append(part.GetProperty("rawJson").GetString());next=part.GetProperty("nextOffset").GetInt32();}while(next<raw.Length);
        check(restored.ToString()==raw,"Paged raw retrieval preserves the complete large Unicode import source");
        bool limited=false;try{await first.Call("migration.upload.begin",new{@namespace="large-import",legacyId="oversize",byteLength=4*1024*1024+1,sha256=new string('0',64)});}catch(ProtocolException e){limited=e.Code==ErrorCode.ResourceLimit;}check(limited,"Oversized import upload is refused before allocating its body");
    }
    static async Task ResourceChecks(Catalog catalog,SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        using var content=new SharedContent(catalog);SharedClient Client(int i)=>new("resource-"+i+":connection","","",long.MaxValue);
        var sessions=new List<(SharedClient Client,string Id)>();
        for(int i=0;i<8;i++){var client=Client(i/2);var opened=Json(await content.Open(client,"legacy-reading",null,CancellationToken.None));sessions.Add((client,opened.GetProperty("sessionId").GetString()!));}
        bool bounded=false;try{await content.Open(Client(9),"legacy-reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"The shared service limits live PDF sessions to eight");
        content.Close(sessions[7].Client,sessions[7].Id);bounded=false;try{await content.Open(Client(0) with{ClientId="resource-0:other-connection"},"legacy-reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"The two-reader limit follows stable client identity across connections");
        foreach(var entry in sessions)content.Disconnect(entry.Client.ClientId);
        var samples=new List<long>();for(int i=0;i<25;i++){var opened=Json(await content.Open(Client(0),"legacy-reading",null,CancellationToken.None));content.Read(Client(0),opened.GetProperty("sessionId").GetString()!,opened.GetProperty("revision").GetProperty("revisionId").GetString()!,0,100);content.Disconnect(Client(0).ClientId);if(i%5==4){GC.Collect();GC.WaitForPendingFinalizers();samples.Add(GC.GetTotalMemory(true));}}
        check(samples.Max()-samples.Min()<16*1024*1024,"Twenty-five disconnected readers release their sessions without retained content growth");
        var session=Json(await content.Open(Client(0),"legacy-reading",null,CancellationToken.None));
        var registry=(System.Collections.IDictionary)typeof(SharedContent).GetField("_sessions",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(content)!;
        var held=registry[session.GetProperty("sessionId").GetString()!]!;held.GetType().GetField("LastRead")!.SetValue(held,Environment.TickCount64-120001);
        bool expired=false;try{content.Read(Client(0),session.GetProperty("sessionId").GetString()!,session.GetProperty("revision").GetProperty("revisionId").GetString()!,0,100);}catch(ProtocolException e){expired=e.Code==ErrorCode.Forbidden;}check(expired,"Expired read leases are reclaimed before content access");
        var gate=typeof(Catalog).GetField("_revisionGate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;var queued=new List<Task<object>>();using var cancel=new CancellationTokenSource();
        Monitor.Enter(gate);
        try{for(int i=0;i<8;i++)queued.Add(content.Open(Client(20+i),"legacy-reading",null,i==7?cancel.Token:CancellationToken.None));bounded=false;try{await content.Open(Client(99),"legacy-reading",null,CancellationToken.None);}catch(ProtocolException e){bounded=e.Code==ErrorCode.ResourceLimit;}check(bounded,"Native document-open work has a bounded queue of eight");cancel.Cancel();}
        finally{Monitor.Exit(gate);}
        int cancelled=0;foreach(var task in queued)try{await task;}catch(OperationCanceledException){cancelled++;}check(cancelled==1,"Queued opens cancel without disposing a running native document");
        fixture.Write("bookmark-resources.json",new{reconnects=25,managedSamples=samples,sessionLimit=8,perClientLimit=2,openQueueLimit=8,leaseMilliseconds=120000});
    }
    static void MoreChecks(Catalog catalog,SharedLibraryFixtures fixture,Action<bool,string> check)
    {
        var client=catalog.OpenSharedClient("App");var revision=catalog.HeadRevision("legacy-duplicate-page")!;
        JsonElement Command(string method,object p)=>catalog.SharedBookmarkCommand(client,method,Json(p));
        string Op()=>Guid.NewGuid().ToString("N");
        var created=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title=string.Concat(Enumerable.Repeat("😀",200)),note="中文"});
        check(created.GetProperty("ok").GetBoolean(),"Unicode limits count scalar values consistently, including 200 astral characters");
        var item=created.GetProperty("value").Deserialize<Bookmark>(Wire.Json)!;
        var duplicate=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title="Duplicate",note=""});check(duplicate.GetProperty("error").GetProperty("code").GetString()=="AlreadyExists","The database enforces one active bookmark per page");
        var badAnchor=Command("bookmark.reanchor",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=item.DocumentId,bookmarkId=item.BookmarkId,expectedVersion=1,revisionId=catalog.HeadRevision("legacy-reading")!.RevisionId,pageIndex=0});check(!badAnchor.GetProperty("ok").GetBoolean(),"A bookmark cannot reference another document's revision");
        var deleted=Command("bookmark.delete",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=item.DocumentId,bookmarkId=item.BookmarkId,expectedVersion=1});
        var recreated=Command("bookmark.create",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,revisionId=revision.RevisionId,pageIndex=1,title="Recreated",note=""});
        check(deleted.GetProperty("value").GetProperty("deleted").GetBoolean()&&recreated.GetProperty("value").GetProperty("bookmarkId").GetString()!=item.BookmarkId,"Delete frees the page and recreation uses a new identity");
        var moved=Command("bookmark.reanchor",new{operationId=Op(),writerEpoch=client.WriterEpoch,documentId=revision.DocumentId,bookmarkId=recreated.GetProperty("value").GetProperty("bookmarkId").GetString(),expectedVersion=1,revisionId=revision.RevisionId,pageIndex=2});check(moved.GetProperty("value").GetProperty("pageIndex").GetInt32()==2,"Explicit reanchor changes only the selected bookmark with CAS");
        var source="browser-test";string raw="[{\"page\":4,\"title\":\"Imported\",\"note\":\"保留\"}]";
        catalog.ImportBrowserBookmarks(source,"unlinked-url",raw);check(catalog.ImportReview().Any(x=>x.DocumentId is null),"Unassociated browser bookmarks remain visible pending content evidence");
        bool wrong=false;try{catalog.AssociateDocument(source,"unlinked-url",revision.DocumentId,new string('0',64),revision.ByteLength);}catch(ProtocolException e){wrong=e.Code==ErrorCode.SourceChanged;}check(wrong,"Matching names or URLs cannot replace verified PDF content");
        catalog.AssociateDocument(source,"unlinked-url",revision.DocumentId,revision.Sha256,revision.ByteLength);catalog.ImportBrowserBookmarks(source,"unlinked-url",raw);int imported=catalog.MigrationCounts().Imported;catalog.ImportBrowserBookmarks(source,"unlinked-url",raw);check(catalog.MigrationCounts().Imported==imported,"Explicit association resolves pending browser import and reruns stay idempotent");
        string conflicting="[{\"page\":4,\"title\":\"Reviewed replacement\",\"note\":\"Retained source\"}]";catalog.AssociateDocument("conflict-test","local",revision.DocumentId,revision.Sha256,revision.ByteLength);
        catalog.ImportBrowserBookmarks("conflict-test","local",conflicting);var conflictItem=catalog.ImportReview().Single(x=>x.Namespace.StartsWith("conflict-test:"));var saved=Json(catalog.SharedBookmarkList(client,revision.DocumentId)).GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("bookmarkId").GetString()==conflictItem.BookmarkId);
        bool stale=false;try{catalog.ResolveImport(conflictItem.Namespace,conflictItem.LegacyId,"use-imported",conflictItem.BookmarkId!,999);}catch(ProtocolException e){stale=e.Code==ErrorCode.Conflict;}check(stale,"Import conflict resolution rejects a stale saved value");
        catalog.ResolveImport(conflictItem.Namespace,conflictItem.LegacyId,"use-imported",conflictItem.BookmarkId!,saved.GetProperty("version").GetInt64());catalog.ResolveImport(conflictItem.Namespace,conflictItem.LegacyId,"use-imported",conflictItem.BookmarkId!,saved.GetProperty("version").GetInt64());
        check(!catalog.ImportReview().Any(x=>x.Namespace==conflictItem.Namespace)&&Json(catalog.ImportRaw(conflictItem.Namespace,conflictItem.LegacyId,0)).GetProperty("rawJson").GetString()!.Contains("Reviewed replacement"),"Explicit conflict resolution is idempotent and retains its original raw source");

        string large=Path.Combine(fixture.PdfRoot,"bookmark-scale.pdf");WriteBlankPdf(large,1005);catalog.Discover([new FileInfo(large)]);string scaleId=catalog.FindPath(large)!.Id;var scaleRevision=catalog.CaptureRevision(scaleId).Revision;
        string bulk=JsonSerializer.Serialize(Enumerable.Range(1,1000).Select(page=>new{page,title="Bookmark "+page,note=new string('n',128)}));catalog.RegisterMigrationSource("scale",bulk);catalog.ImportBookmarks("scale","scale",scaleId,bulk,scaleRevision);
        var target=Json(catalog.SharedBookmarkList(client,scaleId)).GetProperty("items")[0].Deserialize<Bookmark>(Wire.Json)!;

        // Actual SQLite hooks, not mock call counts or source-text matching.
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;
        catalog.SetSetting("webDraft:cold-test",new string('x',2*1024*1024));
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
        double p95=timings.Order().ElementAt(37);fixture.Write("bookmark-performance.json",new{bookmarks=1000,coldDraftBytes=2*1024*1024,samplesMs=timings,p95Ms=p95,comparison="Core command including CAS/receipt/event, compared with G0 1000-item bookmark write limit 5 ms; not a browser transport measurement"});check(p95<=5,"One-row updates among 1,000 bookmarks meet the existing 5 ms Core p95 bound");
        var smallResults=new List<object>();
        foreach(int count in new[]{1,100})
        {
            string path=Path.Combine(fixture.PdfRoot,$"bookmark-scale-{count}.pdf");WriteBlankPdf(path,count);catalog.Discover([new FileInfo(path)]);var rev=catalog.CaptureRevision(catalog.FindPath(path)!.Id).Revision;
            string input=JsonSerializer.Serialize(Enumerable.Range(1,count).Select(page=>new{page,title="Bookmark "+page,note=""}));catalog.RegisterMigrationSource("scale-"+count,input);catalog.ImportBookmarks("scale-"+count,"scale",rev.DocumentId,input,rev);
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
