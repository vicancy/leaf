using Leaf.Core;
using Leaf.Shared;
using System.Text.Json;

internal static class SharedLibraryCompletionTests
{
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        int checks=0;var evidence=new List<object>();
        void Check(bool value,string label){if(!value)throw new Exception(label);checks++;Console.WriteLine("PASS: "+label);}
        var fresh=new SharedLibraryFixtures("notes-default");Directory.CreateDirectory(fresh.Root);Directory.CreateDirectory(fresh.PdfRoot);
        await using(var host=new LegacyLibraryHost(new(fresh.Root,fresh.PdfRoot,null),_=>{}))
        {Check(host.Manifest.Profile=="NotesWriteback"&&host.Catalog.WritebackEnabled,"A genuinely new library defaults to shared Notes and automatic PDF saving");Check(!File.Exists(Path.Combine(fresh.Root,"library.db")),"Fresh default has one active store and no legacy writable branch");}
        await using(var host=new LegacyLibraryHost(new(fresh.Root,fresh.PdfRoot,null),_=>{}))Check(host.Catalog.NotesEnabled,"Default library reopens with its persisted schema and identity");
        _=NotesMigration.SourceStatus(fresh.Root);
        foreach(int start in new[]{5,6,7})
        {
            var fixture=new SharedLibraryFixtures("notes-upgrade-"+start);fixture.Create();
            await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
            if(start>=6){BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);}
            if(start>=7){LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);}
            var before=File.ReadAllBytes(Path.Combine(fixture.PdfRoot,"reading.pdf"));string id=LegacyStore.Preflight(fixture.Root)!.LibraryId;
            var manifest=NotesMigration.Upgrade(fixture.Root);NotesMigration.Upgrade(fixture.Root);
            Check(manifest.LibraryId==id&&manifest.Profile=="NotesWriteback",$"R{start-4} upgrade is repeatable and preserves library identity");
            string store=Path.Combine(fixture.Root,NotesMigration.StoreName);
            using(var catalog=new Catalog(store,true))
            {
                Check(File.ReadAllBytes(Path.Combine(fixture.PdfRoot,"reading.pdf")).SequenceEqual(before)&&!catalog.HasWritebackWork,"Migration does not schedule old drafts or modify originals");
                var client=catalog.OpenSharedClient("App");var head=catalog.HeadRevision("legacy-reading")!;
                var result=catalog.LibraryCommand(client,"annotation.create",Json(new{operationId="accepted-before-recovery",writerEpoch=client.WriterEpoch,documentId="legacy-reading",id="retained-edit",revisionId=head.RevisionId,pageIndex=0,kind="note",comment="保留已接受的新写入",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[40,400])}));
                Check(Json(result).GetProperty("ok").GetBoolean()&&catalog.HasWritebackWork,"Accepted edit and durable pending PDF work exist before recovery");
                catalog.AssociateDocument("bad-notes","book","legacy-reading",head.Sha256,head.ByteLength);
                var malformed=Json(catalog.ImportBrowserNotes("bad-notes","book","[null,12,{\"id\":3}]",false));
                Check(malformed.GetProperty("unresolved").GetInt32()==3,"Malformed individual draft values become retained review items");
            }
            var backup=LegacyStore.Backup(store);LegacyStore.Restore(fixture.Root,backup);
            using(var catalog=new Catalog(store,true))
            {
                Check(catalog.Annotations("legacy-reading").Single(n=>n.Id=="retained-edit").Comment=="保留已接受的新写入"&&catalog.HasWritebackWork,"Current-schema recovery retains accepted Note content and pending generation");
                catalog.WakeWriteback("legacy-reading");new PdfWritebackScheduler(catalog).Tick();
                Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="saved","Recovered pending edit automatically completes");
                using var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"reading.pdf"));Check(pdf.ReadCanonicalAnnotations().Count(n=>n.Nm=="retained-edit")==1,"Recovered original contains exactly one accepted annotation");
                var current=catalog.HeadRevision("legacy-reading")!;catalog.AssociateDocument("reviewed-import","book","legacy-reading",current.Sha256,current.ByteLength);
                catalog.ImportBrowserNotes("reviewed-import","book","[{\"id\":\"unpublished-import\",\"page\":1,\"type\":\"note\",\"point\":[80,300],\"comment\":\"仅入库\"}]",false);
                Check(Json(catalog.WritebackStatus("legacy-reading")).GetProperty("state").GetString()=="library_only","Imported Notes never claim Saved before their PDF binding exists");
                string encrypted=Path.Combine(fixture.PdfRoot,"encrypted-fallback.pdf");File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","encrypted.pdf"),encrypted);
                catalog.Discover([new FileInfo(encrypted)]);string encryptedId=catalog.FindPath(encrypted)!.Id;var source=catalog.CaptureRevision(encryptedId,password:"leaf-test");var view=catalog.NotesReadingView(source);
                Check(view.ReadOnlyReason is not null&&view.Pages is null&&view.Source.Bytes.SequenceEqual(source.Bytes),"Encrypted or unsupported Notes parsing keeps the immutable original readable");
                using var reader=new WebPdfSession(catalog);var opened=Json(reader.Open(encryptedId,"leaf-test",view.Source.Bytes,source.Revision.RevisionId,source.SourceVersion,view.Pages,view.ReadOnlyReason));
                Check(reader.Render(opened.GetProperty("session").GetString()!,1,200).Length>100,"Native reading still renders the password-opened fallback PDF");
            }
            evidence.Add(new{startSchema=start,fixture=fixture.Root,backup});
        }
        fresh.Write("completion-verification.json",new{checks,evidence});Console.WriteLine("Completion evidence: "+fresh.Root);
    }
}
