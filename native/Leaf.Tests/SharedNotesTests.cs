using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Text.Json;

internal static class SharedNotesTests
{
    static JsonElement Json(object? value)=>value is JsonElement element?element:JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("notes-g3");fixture.Create();int checks=0;long createdTime=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
        BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);
        double[] nativePoint;
        using(var legacy=new Catalog(Path.Combine(fixture.Root,LibraryMigration.StoreName),true))
        {
            var capturedSource=legacy.CaptureRevision("legacy-copy");using var pdf=new PdfDocument(capturedSource.Bytes);nativePoint=pdf.PageManifest()[0].ToPdf(.2,.3);
            legacy.SetSetting("webDraft:legacy-copy",JsonSerializer.Serialize(new{id="legacy-copy",revisionId=capturedSource.Revision.RevisionId,marks=new[]{new WebMark("verified-native-draft",1,"note",Point:[.2,.3],Comment:"可证明旧稿")}},Wire.Json));
        }
        var plan=NotesMigration.Prepare(fixture.Root);Check(plan.Prepared&&LegacyStore.Preflight(fixture.Root)!.Schema==7,"Notes preparation leaves the active Library store intact");
        var again=NotesMigration.Prepare(fixture.Root);Check(plan.Imported==again.Imported&&plan.Unresolved==again.Unresolved,"Notes preparation can be rerun without duplicate imports");
        NotesMigration.Activate(fixture.Root);Check(LegacyStore.Preflight(fixture.Root)!.Profile=="NotesExport","Explicit Notes activation selects its own schema 8 store");
        using(var migrated=new Catalog(Path.Combine(fixture.Root,NotesMigration.StoreName),true))Check(migrated.Annotations("legacy-copy").Single(n=>n.Id=="verified-native-draft").Geometry!.Point!.Zip(nativePoint).All(p=>Math.Abs(p.First-p.Second)<.00001),"A source-proven native draft migrates through its exact normalized viewport");
        string source=Path.Combine(fixture.PdfRoot,"reading.pdf");var before=File.ReadAllBytes(source);
        string service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using(var first=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        await using(var second=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        {
            var a=Json(await first.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;var b=Json(await second.Call("client.open")).Deserialize<SharedClient>(Wire.Json)!;
            string revision=Json(await first.Call("document.open",new{documentId="legacy-reading"})).GetProperty("revision").GetProperty("revisionId").GetString()!;
            var create=new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id="shared-note-a",revisionId=revision,pageIndex=0,kind="highlight",comment="中文自动入库",excerpt="跨行选择",color="#315bdc",geometry=new AnnotationGeometry(Quads:[[[50,600],[200,590],[55,580],[205,570]]])};
            var created=Json(await first.Call("annotation.create",create));Check(created.GetProperty("ok").GetBoolean(),"Actual daemon commits a canonical Note and receipt");
            createdTime=created.GetProperty("value").GetProperty("created").GetInt64();Check(createdTime>0&&created.GetProperty("value").GetProperty("updated").GetInt64()==createdTime,"New Notes expose their stored creation and update timestamps");
            var replay=Json(await first.Call("annotation.create",create));Check(replay.GetRawText()==created.GetRawText(),"Retry returns the same Note receipt");
            var createdB=Json(await second.Call("annotation.create",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="legacy-reading",id="shared-note-b",revisionId=revision,pageIndex=0,kind="note",comment="独立批注",excerpt="",color="#e3b552",geometry=new AnnotationGeometry(Point:[100,400])}));Check(createdB.GetProperty("ok").GetBoolean(),"Another client creates an independent Note");
            var update=Json(await first.Call("annotation.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=1,changes=new{comment="更新"}}));
            Check(update.GetProperty("value").GetProperty("created").GetInt64()==createdTime&&update.GetProperty("value").GetProperty("updated").GetInt64()>createdTime,"Editing keeps creation time and advances the stored update time");
            var stale=Json(await second.Call("annotation.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=b.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=1,changes=new{comment="保留冲突输入"}}));Check(update.GetProperty("ok").GetBoolean()&&stale.GetProperty("error").GetProperty("code").GetString()=="Conflict","Concurrent same-Note edits return a conflict without overwriting accepted content");
            var removed=Json(await first.Call("annotation.delete",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=2}));
            var undo=Json(await first.Call("annotation.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=3,changes=new{deleted=false}}));Check(removed.GetProperty("value").GetProperty("deleted").GetBoolean()&&!undo.GetProperty("value").GetProperty("deleted").GetBoolean(),"Versioned inverse command restores a tombstone");
            var cross=Json(await first.Call("annotation.create",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-copy",id="cross-document",revisionId=revision,pageIndex=0,kind="note",comment="",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[1,2])}));Check(!cross.GetProperty("ok").GetBoolean(),"Cross-document revision references are rejected");
            var badAnchor=Json(await first.Call("annotation.reanchor",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=4,changes=new{revisionId=revision,pageIndex=999}}));Check(!badAnchor.GetProperty("ok").GetBoolean(),"Explicit Note reanchor rejects a page outside the verified revision");
            var reanchored=Json(await first.Call("annotation.reanchor",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=a.WriterEpoch,documentId="legacy-reading",id=create.id,expectedVersion=4,changes=new{revisionId=revision,pageIndex=1}}));Check(reanchored.GetProperty("ok").GetBoolean()&&reanchored.GetProperty("value").GetProperty("pageIndex").GetInt32()==1,"Explicit reanchor moves only the selected Note and advances its version");
            bool forbidden=false;try{await first.Call("draft.write",new{id="legacy-reading",marks=Array.Empty<object>()});}catch(ProtocolException e){forbidden=e.Code==ErrorCode.Forbidden;}Check(forbidden,"Shared Notes disable the legacy draft array writer");
            forbidden=false;try{await first.Call("pdf.save",new{session="unused",marks=Array.Empty<object>()});}catch(ProtocolException e){forbidden=e.Code==ErrorCode.Forbidden;}Check(forbidden,"NotesExport refuses legacy original-file saving");
            var list=Json(await second.Call("annotation.list",new{documentId="legacy-reading"}));Check(list.GetProperty("items").EnumerateArray().Any(n=>n.GetProperty("comment").GetString()=="更新"),"The second daemon connection reads accepted Notes");
            Check(before.SequenceEqual(File.ReadAllBytes(source)),"Library edits do not write PDF originals in NotesExport");
            using var process=Process.GetProcessById(first.Welcome.ProcessId);await first.Call("daemon.stop");await process.WaitForExitAsync();
        }
        using(var catalog=new Catalog(Path.Combine(fixture.Root,NotesMigration.StoreName),true))
        {
            Check(catalog.Annotations("legacy-reading").Single(n=>n.Id=="shared-note-a").Version==5,"Accepted Note versions survive daemon restart");
            var storedNote=catalog.Annotations("legacy-reading").Single(n=>n.Id=="shared-note-a");Check(storedNote.Created==createdTime&&storedNote.Updated>createdTime,"Note timestamps survive reopening the SQLite store");
            var head=catalog.HeadRevision("legacy-reading")!;string raw="[{\"id\":\"browser-import-note\",\"page\":1,\"type\":\"note\",\"point\":[100,200],\"comment\":\"浏览器旧稿\"}]";
            catalog.AssociateDocument("browser-notes","book","legacy-reading",head.Sha256,head.ByteLength);
            var preview=Json(catalog.ImportBrowserNotes("browser-notes","book",raw,true));Check(preview.GetProperty("imported").GetInt32()==1&&!catalog.Annotations("legacy-reading").Any(n=>n.Id=="browser-import-note"),"Browser draft preview verifies its explicitly associated immutable PDF without importing");
            catalog.ImportBrowserNotes("browser-notes","book",raw,false);catalog.ImportBrowserNotes("browser-notes","book",raw,false);
            Check(catalog.Annotations("legacy-reading").Count(n=>n.Id=="browser-import-note"&&n.Geometry!.Point!.SequenceEqual(new double[]{100,200}))==1,"Browser canonical draft import preserves position and is idempotent");
            var snapshot=catalog.CaptureAnnotationSnapshot("legacy-reading");var exported=Catalog.GenerateAnnotationPdf(snapshot);using var copy=new PdfDocument(exported);
            Check(copy.ReadCanonicalAnnotations().Any(n=>n.Nm=="browser-import-note")&&catalog.HeadRevision("legacy-reading")==head&&File.ReadAllBytes(source).SequenceEqual(before),"Export includes migrated Notes while preserving the source file and document head");
        }
        using(var db=SharedLibraryFixtures.Open(Path.Combine(fixture.Root,NotesMigration.StoreName)))
        {using var q=db.CreateCommand();q.CommandText="PRAGMA foreign_key_check";using var r=q.ExecuteReader();Check(!r.Read(),"Notes and bindings satisfy actual SQLite ownership references");}
        string backup=LegacyStore.Backup(Path.Combine(fixture.Root,NotesMigration.StoreName));LegacyStore.Restore(fixture.Root,backup);
        using(var restored=new Catalog(Path.Combine(fixture.Root,NotesMigration.StoreName),true))Check(LegacyStore.Preflight(fixture.Root)!.Profile=="NotesExport"&&restored.Annotations("legacy-reading").Any(n=>n.Id=="browser-import-note"),"Schema 8 backup restores accepted native/browser Notes and its profile");
        fixture.Write("notes-verification.json",new{checks,plan});Console.WriteLine("Notes evidence: "+fixture.Root);
    }
}
