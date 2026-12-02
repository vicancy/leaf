using Leaf.Core;
using Leaf.Shared;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SharedCopiesTests
{
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    static byte[] NavigationPdf()
    {
        string[] objects=["<< /Type /Catalog /Pages 2 0 R >>","<< /Type /Pages /Count 1 /Kids [3 0 R] >>","<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Annots [4 0 R 5 0 R] >>","<< /Type /Annot /Subtype /Link /Rect [10 10 100 30] /Border [0 0 0] /A << /S /URI /URI (https://example.test/) >> >>","<< /Type /Annot /Subtype /Popup /Rect [10 40 100 60] >>"];
        var text=new System.Text.StringBuilder("%PDF-1.7\n");var offsets=new List<int>{0};
        for(int i=0;i<objects.Length;i++){offsets.Add(text.Length);text.Append($"{i+1} 0 obj\n{objects[i]}\nendobj\n");}
        int xref=text.Length;text.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");foreach(int offset in offsets.Skip(1))text.Append($"{offset:0000000000} 00000 n \n");text.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");return System.Text.Encoding.ASCII.GetBytes(text.ToString());
    }
    public static async Task Run()
    {
        string area=Path.Combine(Path.GetTempPath(),"leaf-shared-copies-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(area);
        string fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
        int checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        async Task Reject(Func<Task> work,string label){bool rejected=false;try{await work();}catch(Exception e)when(e is InvalidOperationException or ArgumentException or ProtocolException){rejected=true;}Check(rejected,label);}
        AnnotationWrite PdfNote(string id,string comment)=>new(id,0,"note",new(Point:[100,400]),comment,"","#315bdc");
        async Task<LegacyLibraryHost> Host(string name){var host=new LegacyLibraryHost(new(Path.Combine(area,name),null,null),_=>throw new Exception("Linking must never recycle a PDF."));host.Catalog.SetSetting("notesAutoWriteback","false");await Task.CompletedTask;return host;}
        string Add(LegacyLibraryHost host,string relative,byte[] bytes){string path=Path.Combine(host.Catalog.DataDirectory,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,bytes);host.Catalog.Discover([new(path)]);return host.Catalog.FindPath(path)!.Id;}
        JsonElement Command(Catalog c,SharedClient client,string method,string document,string id,object? changes=null)
        {
            var value=method=="annotation.create"?Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=document,id,revisionId=c.HeadRevision(document)!.RevisionId,pageIndex=0,kind="note",comment=id,excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[150,450])}):Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=document,id,expectedVersion=c.Annotations(document).Single(n=>n.Id==id).Version,changes});
            var result=c.LibraryCommand(client,method,value);if(!result.GetProperty("ok").GetBoolean())throw new Exception(result.GetRawText());return result;
        }
        try
        {
            string migration=Path.Combine(area,"migration");Directory.CreateDirectory(migration);string migrationId;
            string navigation=Path.Combine(migration,"navigation.pdf");File.WriteAllBytes(navigation,NavigationPdf());
            using(var legacy=new Catalog(Path.Combine(migration,"library.db")))
            {legacy.InitializeWebCatalog();legacy.Discover([new(navigation)]);migrationId=legacy.FindPath(navigation)!.Id;legacy.SetSetting("webDraft:"+migrationId,Json(new{id=migrationId,marks=Array.Empty<object>(),version="old",size=0}).GetRawText());}
            await using(var adopted=new LegacyLibraryHost(new(migration,null,null),_=>{})){}
            BookmarkMigration.Prepare(migration);BookmarkMigration.Activate(migration);LibraryMigration.Prepare(migration);LibraryMigration.Activate(migration);
            var prepared=NotesMigration.Prepare(migration);Check(prepared.Unresolved==0,"An empty legacy draft is not turned into an annotation conflict during upgrade");NotesMigration.Activate(migration);
            await using(var upgraded=new LegacyLibraryHost(new(migration,null,null),_=>{}))
            {
                var c=upgraded.Catalog;c.EnsureAnnotations(c.CaptureRevision(migrationId));
                Check(c.Annotations(migrationId).Count==0,"PDF hyperlinks and empty popup containers are not imported as unsupported reading notes");
                using var pdf=new PdfDocument(navigation);Check(pdf.ReadCanonicalAnnotations().Select(a=>a.Subtype).Order().SequenceEqual([2,16]),"Navigation and popup objects remain intact in the source PDF");
            }
            string primary,pathBackup;
            await using(var host=await Host("exact"))
            {
                var c=host.Catalog;using var pdf=new PdfDocument(fixture);byte[] bytes=pdf.ExportCanonical([PdfNote("common-pdf-note","Same embedded note")],[]);
                primary=Add(host,"Books/main.pdf",bytes);string other=Add(host,"Downloads/copy.pdf",bytes),third=Add(host,"Backup/copy.pdf",bytes);
                foreach(string id in new[]{primary,other,third})c.EnsureAnnotations(c.CaptureRevision(id));
                var client=c.OpenSharedClient("App");Command(c,client,"annotation.create",primary,"main-only");Command(c,client,"annotation.create",other,"copy-only");
                using(var db=SharedLibraryFixtures.Open(Path.Combine(c.DataDirectory,NotesMigration.StoreName)))
                {
                    SharedLibraryFixtures.Execute(db,"INSERT INTO tags VALUES('t1','Research','research',3226588,1);INSERT INTO document_tags VALUES($doc,'t1');INSERT INTO shelves VALUES('s1','Books','books',1);INSERT INTO document_shelves VALUES($doc,'s1');UPDATE documents SET favorite=1 WHERE id=$doc",("$doc",other));
                    SharedLibraryFixtures.Execute(db,"INSERT INTO reading_state VALUES($doc,$rev,1,0.3,'test',1,100,200,200)",("$doc",other),("$rev",c.HeadRevision(other)!.RevisionId));
                    foreach(string id in new[]{primary,other})SharedLibraryFixtures.Execute(db,"INSERT INTO bookmarks VALUES($id,$doc,$rev,0,$title,'',1,1,1,NULL)",("$id","bookmark-"+id),("$doc",id),("$rev",c.HeadRevision(id)!.RevisionId),("$title",id==primary?"Main bookmark":"Copy bookmark"));
                }
                var scan=await host.Copies.Scan(false);Check(scan.Groups.Count==1&&scan.Groups[0].Files.Count==3,"Exact copies are grouped for linking independently of their Leaf annotations");
                var review=await host.Copies.Review(scan.Id,[new(scan.Groups[0].Id,primary)]);
                Check(review.Plans.Single().Conflicts.Count==1&&review.Plans[0].Conflicts[0].Kind=="bookmark","Identical embedded notes coalesce; independent Leaf notes stay separate; bookmark collisions require a choice");
                var rejected=await host.Copies.Apply(review.Id,new Dictionary<string,string>());
                Check(rejected.Linked.Count==0&&rejected.Failed.Count==1&&c.FindPath(c.Get(other).Path)!.Id==other,"An unanswered conflict changes no record associations");
                scan=await host.Copies.Scan(false);review=await host.Copies.Review(scan.Id,[new(scan.Groups[0].Id,primary)]);
                Command(c,client,"annotation.create",other,"late-note");
                var decisions=review.Plans[0].Conflicts.ToDictionary(conflict=>conflict.Id,conflict=>conflict.Versions.Single(v=>v.Path==c.Get(other).Path).Id);
                rejected=await host.Copies.Apply(review.Id,decisions);
                Check(rejected.Linked.Count==0&&rejected.Failed.Single().Reason.Contains("changed after review"),"A note committed after review invalidates the plan without losing the note");
                scan=await host.Copies.Scan(false);review=await host.Copies.Review(scan.Id,[new(scan.Groups[0].Id,primary)]);
                decisions=review.Plans[0].Conflicts.ToDictionary(conflict=>conflict.Id,conflict=>conflict.Versions.Single(v=>v.Path==c.Get(other).Path).Id);
                var paths=review.Plans[0].Paths;var hashes=paths.ToDictionary(path=>path,Hash);pathBackup=c.Get(other).Path;
                var linked=await host.Copies.Apply(review.Id,decisions);
                Check(linked.Linked.SequenceEqual([primary])&&linked.Failed.Count==0,"A reviewed plan links all copies atomically in the temporary SQLite library");
                Check(paths.All(path=>Hash(path)==hashes[path]),"Sharing leaves every original PDF byte unchanged");
                Check(paths.All(path=>c.FindPath(path)!.Id==primary)&&c.CleanupBooks().Count==1,"Opening any linked path resolves to one visible book");
                Check(c.WebSearch(new(Folder:Path.GetDirectoryName(pathBackup)!)).Books.Single().Id==primary&&c.Folders().Any(f=>f.Path==Path.GetDirectoryName(pathBackup)),"Folder navigation can still find the shared book through a backup location");
                var notes=c.Annotations(primary).Where(n=>!n.Deleted).ToList();
                Check(notes.Count==4&&notes.Select(n=>n.Comment).ToHashSet().SetEquals(["Same embedded note","main-only","copy-only","late-note"]),"Shared annotations include all distinct notes and one proven identical embedded annotation");
                Check(c.Get(primary).Favorite&&c.Get(primary).Tags.Contains("Research")&&c.Get(primary).Shelves.Contains("Books")&&c.Get(primary).Page==2,"Favorites, tags, shelves and the most recent reading position survive linking");
                Check(Json(c.SharedCopyHistory()).GetArrayLength()==1,"Original versions and conflict decisions remain in persisted history");
                await Reject(async()=>{await host.Copies.Apply(review.Id,decisions);},"A consumed review cannot be applied twice");
                c.SetSetting("notesAutoWriteback","true");Command(c,client,"annotation.create",primary,"after-link");
                var job=c.PrepareSaveJob(primary)!;Check(job is not null,"Shared annotations can be scheduled for PDF writeback");c.ExecuteSaveJob(job!);
                Check(Hash(paths[0])!=hashes[paths[0]]&&paths.Skip(1).All(path=>Hash(path)==hashes[path]),"Writeback modifies only the reviewed main copy and leaves backups unchanged");
                using(var saved=new PdfDocument(paths[0]))Check(saved.ReadCanonicalAnnotations().Count==5,"The main PDF contains the unified annotations exactly once");
                string moved=paths[0]+".temporarily-missing";File.Move(paths[0],moved);
                var fallback=c.CaptureRevision(primary);using(var reader=new WebPdfSession(c)){var opened=Json(reader.Open(primary,source:fallback.Bytes,sourceVersion:fallback.SourceVersion));Check(opened.GetProperty("numPages").GetInt32()>0,"A linked book remains readable from its verified snapshot when the main PDF is missing");}File.Move(moved,paths[0]);
                using(var db=SharedLibraryFixtures.Open(Path.Combine(c.DataDirectory,NotesMigration.StoreName)))
                {using var q=db.CreateCommand();q.CommandText="PRAGMA foreign_key_check";using var r=q.ExecuteReader();Check(!r.Read(),"Shared locations, annotations and historical save references preserve database constraints");}
            }
            await using(var host=new LegacyLibraryHost(new(Path.Combine(area,"exact"),null,null),_=>{}))
            {
                var c=host.Catalog;c.SetSetting("notesAutoWriteback","false");c.Discover([new(pathBackup)]);
                Check(c.FindPath(pathBackup)!.Id==primary&&c.Annotations(primary).Any(n=>n.Comment=="after-link"),"Shared records and backup routing survive a library restart and direct file discovery");
                File.WriteAllBytes(pathBackup,File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(fixture)!,"mixed-pages.pdf")));c.Discover([new(pathBackup)]);
                Check(c.FindPath(pathBackup)!.Id!=primary&&c.Annotations(primary).Any(n=>n.Comment=="after-link"),"A backup replaced with another edition becomes separate without disturbing shared annotations");
            }
            await using(var host=await Host("annotated"))
            {
                var c=host.Catalog;using var pdf=new PdfDocument(fixture);
                string a=Add(host,"Books/a.pdf",pdf.ExportCanonical([PdfNote("shared-origin","Version A")],[]));
                string b=Add(host,"Downloads/b.pdf",pdf.ExportCanonical([PdfNote("shared-origin","Version B"),PdfNote("independent","Only in B")],[]));
                Add(host,"Other/different.pdf",File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(fixture)!,"mixed-pages.pdf")));
                Check((await host.Copies.Scan(false)).Groups.Count==0,"Different embedded annotation bytes are not called exact duplicates");
                var scan=await host.Copies.Scan(true);Check(scan.Groups.Count==1&&scan.Groups[0].Match=="pages"&&scan.Groups[0].Files.Count==2,"Opt-in page comparison finds annotated copies and excludes a different edition");
                var review=await host.Copies.Review(scan.Id,[new(scan.Groups[0].Id,a)]);
                Check(review.Plans.Single().Conflicts.Single().Versions.Select(v=>v.Text).Any(t=>t.Contains("Version B")),"Conflicting annotation versions are exposed before linking");
                string beforeA=Hash(c.Get(a).Path),beforeB=Hash(c.Get(b).Path);
                var result=await host.Copies.Apply(review.Id,review.Plans[0].Conflicts.ToDictionary(conflict=>conflict.Id,_=>"all"));
                Check(result.Linked.Count==1&&c.Annotations(a).Count(n=>!n.Deleted)==3,"Keeping both versions preserves the two conflicting notes plus independent annotations");
                Check(Hash(c.Get(a).Path)==beforeA&&Hash(c.Get(b).Path)==beforeB,"Annotated source files are retained unchanged after linking");
            }
            await using(var host=await Host("delete-conflict"))
            {
                var c=host.Catalog;using var pdf=new PdfDocument(fixture);var bytes=pdf.ExportCanonical([PdfNote("same-source","Original")],[]);
                string a=Add(host,"A/main.pdf",bytes),b=Add(host,"B/copy.pdf",bytes);foreach(string id in new[]{a,b})c.EnsureAnnotations(c.CaptureRevision(id));
                var client=c.OpenSharedClient("App");string first=c.Annotations(a).Single().Id,second=c.Annotations(b).Single().Id;
                Command(c,client,"annotation.delete",a,first);Command(c,client,"annotation.update",b,second,new{comment="Edited elsewhere"});
                var scan=await host.Copies.Scan(false);var review=await host.Copies.Review(scan.Id,[new(scan.Groups[0].Id,a)]);
                Check(review.Plans[0].Conflicts.Single().Versions.Any(v=>v.Deleted),"Deletion versus modification is a conflict, not an automatic resurrection");
                var result=await host.Copies.Apply(review.Id,review.Plans[0].Conflicts.ToDictionary(conflict=>conflict.Id,_=>first));
                Check(result.Linked.Count==1&&c.Annotations(a).All(n=>n.Deleted),"Choosing the deleted version retains the tombstone while preserving source history");
            }
            Console.WriteLine($"Verified {checks} shared-copy checks.");
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(area,true);}
    }
}
