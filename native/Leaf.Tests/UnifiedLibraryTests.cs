using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Diagnostics;

internal static class UnifiedLibraryTests
{
    static JsonElement Json(object? value)=>value is JsonElement element?element:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("library-g2");fixture.Create();int checks=0;void Check(bool ok,string message){if(!ok)throw new Exception("FAIL: "+message);checks++;Console.WriteLine("PASS: "+message);}
        Check(NameKey.Create(" Straße ")==NameKey.Create("STRASSE")&&NameKey.Create("E\u0301")==NameKey.Create("É")&&NameKey.Create("I")!=NameKey.Create("ı")&&NameKey.Create("İ")!=NameKey.Create("I")&&NameKey.Create("中文")=="中文","Pinned Unicode names handle full fold, NFC, Chinese and non-Turkic I");
        string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using(var first=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        await using(var second=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        {
            var a=Json(await first.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;var b=Json(await second.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;
            var notification=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(JsonElement message){if(message.TryGetProperty("event",out var kind)&&kind.GetString()=="shared-library-changed")notification.TrySetResult();}
            second.Event+=Changed;
            var ignore=new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,action="ignore-book",id="reading"};
            await first.Call("library.discovery",ignore);await notification.Task.WaitAsync(TimeSpan.FromSeconds(5));second.Event-=Changed;
            var hidden=Json(await second.Call("library.list",new{scope="ignored"}));
            Check(hidden.GetProperty("books").EnumerateArray().Any(book=>book.GetProperty("id").GetString()==ignore.id),"Discovery notifies another production client and exposes the committed visibility");
            await first.Call("library.discovery",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,action="restore-book",ignore.id});
            await first.Call("library.discovery",ignore);
            Check(Json(await second.Call("library.list",new{scope="ignored"})).GetProperty("books").EnumerateArray().All(book=>book.GetProperty("id").GetString()!=ignore.id),"A replayed ignore cannot undo a later restore");
            bool administrativeDenied=false;try{await second.Call("library.discovery",ignore);}catch(ProtocolException e){administrativeDenied=e.Code==ErrorCode.Forbidden;}
            Check(administrativeDenied,"Production access rules restrict discovery administration to the App writer");
            var library=Json(await first.Call("library.list",new{}));Check(library.GetProperty("books").EnumerateArray().Any(x=>x.GetProperty("id").GetString()=="reading"),"The actual daemon queries final tables through the shared library projection");
            var tag=Json(await first.Call("tag.create",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,name="New tag",color="#315bdc"})).GetProperty("value");string tagId=tag.GetProperty("id").GetString()!;
            var membership=new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="reading",kind="tag",targetId=tagId};
            var add=Json(await first.Call("membership.add",membership));await second.Call("membership.remove",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,membership.documentId,membership.kind,membership.targetId});await first.Call("membership.add",membership);
            library=Json(await second.Call("library.list",new{}));Check(!library.GetProperty("books").EnumerateArray().Single(x=>x.GetProperty("id").GetString()=="reading").GetProperty("tags").EnumerateArray().Any(x=>x.GetString()==tagId),"A late replay of an old add receipt cannot undo a later remove");
            var row=library.GetProperty("books").EnumerateArray().Single(x=>x.GetProperty("id").GetString()=="reading");long version=row.GetProperty("metadataVersion").GetInt64();
            var patch=Json(await first.Call("document.patchMetadata",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="reading",expectedVersion=version,changes=new{title="Renamed book"}}));Check(patch.GetProperty("ok").GetBoolean(),"Metadata patches target one document with its own version");
            var conflict=Json(await second.Call("document.patchMetadata",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="reading",expectedVersion=version,changes=new{favorite=false}}));Check(conflict.GetProperty("error").GetProperty("code").GetString()=="Conflict","Same-document stale metadata is rejected without affecting memberships");
            var opened=Json(await first.Call("document.open",new{documentId="reading"}));string revision=opened.GetProperty("revision").GetProperty("revisionId").GetString()!;
            var leaseA=Json(await first.Call("reading.activate",new{documentId="reading",revisionId=revision}));await first.Call("reading.update",new{documentId="reading",leaseId=leaseA.GetProperty("leaseId").GetString(),sequence=1,pageIndex=1,pageOffset=.4});
            var leaseB=Json(await second.Call("reading.activate",new{documentId="reading",revisionId=revision}));var accepted=Json(await second.Call("reading.update",new{documentId="reading",leaseId=leaseB.GetProperty("leaseId").GetString(),sequence=1,pageIndex=0,pageOffset=.2}));var stale=Json(await first.Call("reading.update",new{documentId="reading",leaseId=leaseA.GetProperty("leaseId").GetString(),sequence=999,pageIndex=3,pageOffset=.5}));
            Check(accepted.GetProperty("accepted").GetBoolean()&&!stale.GetProperty("accepted").GetBoolean(),"Foreground lease transfer rejects late background progress even with a higher sequence");
            library=Json(await first.Call("library.list",new{}));row=library.GetProperty("books").EnumerateArray().Single(x=>x.GetProperty("id").GetString()=="reading");Check(row.GetProperty("page").GetInt32()==1&&row.GetProperty("title").GetString()=="Renamed book","Returning to an earlier page is durable and does not rewrite metadata");
            bool forbidden=false;try{await first.Call("library.commit",new{revision=0,books=Array.Empty<object>()});}catch(ProtocolException e){forbidden=e.Code==ErrorCode.Forbidden;}Check(forbidden,"The legacy whole-library metadata writer is disabled at the server");
            Check(Json(await first.Call("file.open",new{path=Path.Combine(fixture.PdfRoot,"mixed-pages.pdf")})).GetProperty("id").GetString()=="mixed","Leaf's own PDF replacement keeps its stable document identity");
            await first.Call("daemon.pause");var readOnlyOpen=Json(await first.Call("pdf.open",new{id="reading"}));Check(readOnlyOpen.GetProperty("numPages").GetInt32()>0,"Paused R3 recovery still opens fixed PDF content");await first.Call("daemon.resume");
            using var owner=Process.GetProcessById(first.Welcome.ProcessId);await first.Call("daemon.stop");await owner.WaitForExitAsync();
        }
        string unifiedPath=Path.Combine(fixture.Root,LibraryStore.StoreName);
        UnifiedLibraryVerification.CheckStore(unifiedPath,Check);
        string backup=LibraryStore.Backup(unifiedPath);LibraryStore.Restore(fixture.Root,backup);
        using(var restored=new Catalog(unifiedPath))Check(restored.Get("reading").Tags.Contains("Renamed tag"),"Current-schema backup and offline restore preserve newly accepted metadata and relationships");
        using(var catalog=new Catalog(unifiedPath))
        {
            string old=Path.Combine(fixture.PdfRoot,"reading.pdf"),renamed=Path.Combine(fixture.PdfRoot,"renamed.pdf");File.Move(old,renamed);catalog.Discover([new FileInfo(renamed)]);Check(catalog.FindPath(renamed)!.Id=="reading","A verified rename keeps the document identity");
            string copy=Path.Combine(fixture.PdfRoot,"independent.pdf");File.Copy(renamed,copy);catalog.Discover([new FileInfo(copy)]);Check(catalog.FindPath(copy)!.Id!="reading","Identical independent files do not silently merge");
            File.Move(renamed,renamed+".old");File.Copy(Path.Combine(fixture.PdfRoot,"mixed-pages.pdf"),renamed);bool changed=false;try{catalog.CaptureRevision("reading");}catch(ProtocolException e){changed=e.Code==ErrorCode.SourceChanged;}Check(changed,"Opening a replaced path before discovery cannot attach the new file to the old document");catalog.Discover([new FileInfo(renamed)]);Check(catalog.Get("reading").Missing&&catalog.WebSearch(new()).Books.Any(x=>x.Id!="reading"&&x.Filename=="renamed.pdf"),"Path replacement retires the old location without moving its bookmarks to the new file");Check(catalog.FindPath(renamed)!.Id!="reading","Path lookup selects the active replacement instead of the retired location");
        }
        fixture.Write("library-verification.json",new{checks,profile="NotesExport",schema=8});Console.WriteLine($"Verified {checks} unified library checks. Evidence: {fixture.Root}");
    }
}
