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
        await using(var host=new LibraryHost(new(fresh.Root,fresh.PdfRoot,null),_=>{}))
        {Check(host.Manifest.Profile=="NotesWriteback"&&host.Catalog.WritebackEnabled,"A genuinely new library defaults to shared Notes and automatic PDF saving");Check(!File.Exists(Path.Combine(fresh.Root,"library.db")),"Fresh default has one active store and no legacy writable branch");}
        await using(var host=new LibraryHost(new(fresh.Root,fresh.PdfRoot,null),_=>{}))Check(host.Catalog.WritebackEnabled,"Default library reopens with its persisted schema and identity");
        using(var db=SharedLibraryFixtures.Open(Path.Combine(fresh.Root,LibraryStore.StoreName)))
        {
            using var query=db.CreateCommand();
            query.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND (name LIKE 'migration_%' OR name LIKE 'previous_%' OR name IN ('books','document_associations','note_import_map'))";
            Check(Convert.ToInt32(query.ExecuteScalar())==0,"A fresh store contains only current tables");
        }
        foreach(string orphan in new[]{"library.db","library-shared.db","library-unified.db",LibraryStore.StoreName})
        {
            var old=new SharedLibraryFixtures("unsupported");
            var path=Path.Combine(old.Root,orphan);File.WriteAllText(path,"preserve me");
            try{await using var invalid=new LibraryHost(new(old.Root,null,null),_=>{});throw new Exception("Old store accepted");}
            catch(InvalidDataException){}
            Check(File.ReadAllText(path)=="preserve me"&&!File.Exists(Path.Combine(old.Root,LibraryStore.ManifestName)),"No adoption or modification of "+orphan);
        }
        {
            var fixture=new SharedLibraryFixtures("current-recovery");fixture.Create(automatic:true);
            string store=Path.Combine(fixture.Root,LibraryStore.StoreName);
            using(var catalog=new Catalog(store))
            {
                var client=catalog.OpenSharedClient("App");var head=catalog.HeadRevision("reading")!;
                var result=catalog.LibraryCommand(client,"annotation.create",Json(new{operationId="accepted-before-recovery",writerEpoch=client.WriterEpoch,documentId="reading",id="retained-edit",revisionId=head.RevisionId,pageIndex=0,kind="note",comment="保留已接受的新写入",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[40,400])}));
                Check(Json(result).GetProperty("ok").GetBoolean()&&catalog.HasWritebackWork,"Accepted edit and durable pending PDF work exist before recovery");
            }
            var backup=LibraryStore.Backup(store);LibraryStore.Restore(fixture.Root,backup);
            using(var catalog=new Catalog(store))
            {
                Check(catalog.Annotations("reading").Single(n=>n.Id=="retained-edit").Comment=="保留已接受的新写入"&&catalog.HasWritebackWork,"Current-schema recovery retains accepted Note content and pending generation");
                catalog.WakeWriteback("reading");new PdfWritebackScheduler(catalog).Tick();
                Check(Json(catalog.WritebackStatus("reading")).GetProperty("state").GetString()=="saved","Recovered pending edit automatically completes");
                using var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"reading.pdf"));Check(pdf.ReadCanonicalAnnotations().Count(n=>n.Nm=="retained-edit")==1,"Recovered original contains exactly one accepted annotation");
                string encrypted=Path.Combine(fixture.PdfRoot,"encrypted-fallback.pdf");File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","encrypted.pdf"),encrypted);
                catalog.Discover([new FileInfo(encrypted)]);string encryptedId=catalog.FindPath(encrypted)!.Id;var source=catalog.CaptureRevision(encryptedId,password:"leaf-test");var view=catalog.NotesReadingView(source);
                Check(view.ReadOnlyReason is not null&&view.Pages is null&&view.Source.Bytes.SequenceEqual(source.Bytes),"Encrypted or unsupported Notes parsing keeps the immutable original readable");
                using var reader=new WebPdfSession(catalog);var opened=Json(reader.Open(encryptedId,"leaf-test",view.Source.Bytes,source.Revision.RevisionId,source.SourceVersion,view.Pages,view.ReadOnlyReason));
                Check(reader.Render(opened.GetProperty("session").GetString()!,1,200).Length>100,"Native reading still renders the password-opened fallback PDF");
            }
            evidence.Add(new{fixture=fixture.Root,backup});
        }
        fresh.Write("completion-verification.json",new{checks,evidence});Console.WriteLine("Completion evidence: "+fresh.Root);
    }
}
