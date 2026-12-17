using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class BulkCleanupTests
{
    public static async Task Run()
    {
        string area=Path.Combine(Path.GetTempPath(),"leaf-bulk-cleanup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(area);
        string fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
        int checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(Exception e)when(e is ArgumentException or IOException or InvalidOperationException){rejected=true;}Check(rejected,label);}
        try
        {
            using(var catalog=new Catalog(Path.Combine(area,LibraryStore.StoreName)))
            {
                string Add(string relative){string path=Path.Combine(area,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.Copy(fixture,path);catalog.Discover([new(path)]);return catalog.FindPath(path)!.Id;}
                string keep=Add("Books/深入理解计算机系统_扫描副本.pdf"),copy=Add("Downloads/深入理解计算机系统.pdf"),third=Add("Other/third.pdf");
                catalog.BookmarkPage(keep,1,"中文书签","保留这条阅读笔记");
                catalog.SetMetadata(keep,["阅读"],[],"reading",true);catalog.SetPage(keep,2);
                var bin=Path.Combine(area,"bin");Directory.CreateDirectory(bin);
                using var session=new WebCleanupSession(catalog,path=>File.Move(path,Path.Combine(bin,Guid.NewGuid()+".pdf")));
                var scan=await session.ScanAsync();var group=scan.Groups.Single();
                Check(group.Files.Single(f=>f.Id==keep).Reading is {Bookmarks:1,Protected:true},"Scan exposes saved bookmarks and reading data beside each actual file");
                Reject(()=>session.Review(scan.Id,[new(group.Id,[keep])]),"A protected copy cannot be recycled through a crafted review request");
                var review=session.Review(scan.Id,[new(group.Id,[copy],keep,"深入理解计算机系统.pdf")]);
                Check(review.Plans[0].Retained.Count==2&&review.Plans[0].Retained.Any(f=>f.Id==third),"Review lists every unchecked retained copy");
                string destination=review.Plans[0].FinalPath,old=catalog.Get(keep).Path;
                var outcome=await session.RecycleAsync(review.Id);
                Check(outcome.Recycled.SequenceEqual([copy])&&outcome.Renamed?.Single().To==destination&&!File.Exists(old)&&File.Exists(destination),"Cleanup applies the reviewed filename and recycles only the selected copy");
                Check(catalog.FindPath(destination)!.Id==keep&&catalog.Get(keep).Page==2&&catalog.Get(keep).Tags.SequenceEqual(["阅读"])&&catalog.SharedBookmarkList(catalog.OpenSharedClient("App"),keep).Items.Single().Title=="中文书签","Renaming retains the stable identity, Unicode bookmarks, tags and reading position");
                using(var pdf=new PdfDocument(destination))Check(pdf.PageCount>0,"The renamed PDF remains readable by PDFium");
                scan=await session.ScanAsync();group=scan.Groups.Single();
                string conflict=Path.Combine(Path.GetDirectoryName(destination)!,"occupied.pdf");File.WriteAllText(conflict,"not the same book");
                Reject(()=>session.Review(scan.Id,[new(group.Id,[third],keep,"occupied.pdf")]),"An existing final path is rejected before any file is recycled");
                Check(File.ReadAllText(conflict)=="not the same book"&&File.Exists(catalog.Get(third).Path),"A filename collision changes neither the existing file nor the extra copy");
                Reject(()=>session.Review(scan.Id,[new(group.Id,[third],keep,"../outside.pdf")]),"A rename cannot escape the retained folder");
                Reject(()=>session.Review(scan.Id,[new(group.Id,[third],keep,"CON.pdf")]),"Reserved Windows filenames are rejected during review");
                review=session.Review(scan.Id,[new(group.Id,[third],keep)]);
                catalog.BookmarkPage(third,1,"Added after review","");
                outcome=await session.RecycleAsync(review.Id);
                Check(outcome.Recycled.Count==0&&outcome.Failed.Count==1&&File.Exists(catalog.Get(third).Path),"A bookmark added after review blocks recycling at execution");
                var added=catalog.SharedBookmarkList(catalog.OpenSharedClient("App"),third).Items.Single();
                catalog.Send("bookmark.delete",new{documentId=third,bookmarkId=added.BookmarkId,expectedVersion=added.Version});scan=await session.ScanAsync();group=scan.Groups.Single();
                review=session.Review(scan.Id,[new(group.Id,[third],keep,"renamed-later.pdf")]);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(destination)!,"renamed-later.pdf"),"arrived after review");
                outcome=await session.RecycleAsync(review.Id);
                Check(outcome.Recycled.Count==0&&outcome.Renamed?.Count==0&&File.Exists(destination),"A final path created after review blocks the whole group without replacing either file");
                scan=await session.ScanAsync();group=scan.Groups.Single();
                string caseName=Path.GetFileName(destination).ToUpperInvariant();
                review=session.Review(scan.Id,[new(group.Id,[third],keep,caseName)]);outcome=await session.RecycleAsync(review.Id);
                Check(outcome.Recycled.Count==1&&outcome.Renamed?.Count==1&&Directory.GetFiles(Path.GetDirectoryName(destination)!).Select(Path.GetFileName).Contains(caseName),"A reviewed case-only filename change is applied and reported accurately");
            }
            string shared=Path.Combine(area,"shared");
            await using(var host=new LibraryHost(new(shared,null,null),path=>File.Move(path,path+".recycled")))
            {
                var catalog=host.Catalog;catalog.SetSetting("notesAutoWriteback","false");
                var paths=new[]{"Books/long-note-copy.pdf","Downloads/note.pdf","Third/another.pdf"}.Select(p=>Path.Combine(shared,p)).ToArray();
                foreach(string path in paths){Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.Copy(fixture,path);}catalog.Discover(paths.Select(p=>new FileInfo(p)));
                var books=paths.Select(p=>catalog.FindPath(p)!).ToArray();var captured=catalog.CaptureRevision(books[0].Id);catalog.EnsureAnnotations(captured);
                var client=catalog.OpenSharedClient("App");
                var result=catalog.LibraryCommand(client,"annotation.create",JsonSerializer.SerializeToElement(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=books[0].Id,id="unique-note",revisionId=captured.Revision.RevisionId,pageIndex=0,kind="note",comment="Only in Leaf",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[100,400])},Wire.Json));
                Check(result.GetProperty("ok").GetBoolean(),"A canonical library-only Note is committed to temporary SQLite");
                var scan=await host.Cleanup.ScanAsync();var group=scan.Groups.Single();
                Check(group.Files.Single(f=>f.Id==books[0].Id).Reading is {Notes:1,Protected:true},"Identical PDF bytes do not conceal a library-only Note from cleanup");
                Reject(()=>host.Cleanup.Review(scan.Id,[new(group.Id,[books[0].Id])]),"A canonical Note protects its owning copy");
                var review=host.Cleanup.Review(scan.Id,[new(group.Id,[books[1].Id],books[0].Id,"note.pdf")]);
                var outcome=await host.Cleanup.RecycleAsync(review.Id);
                Check(outcome.Recycled.Count==1&&outcome.Renamed?.Count==1&&catalog.FindPath(review.Plans[0].FinalPath)?.Id==books[0].Id,"Shared-library rename preserves document identity and updates its actual location");
                Check(catalog.Annotations(books[0].Id).Single(n=>n.Id=="unique-note").Comment=="Only in Leaf"&&catalog.HeadRevision(books[0].Id)==captured.Revision,"Renaming a keeper preserves canonical Notes and its PDF revision");
                catalog.SetSetting("notesAutoWriteback","true");
                var updated=catalog.LibraryCommand(client,"annotation.update",JsonSerializer.SerializeToElement(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=books[0].Id,id="unique-note",expectedVersion=1,changes=new{comment="Saved after renaming"}},Wire.Json));
                Check(updated.GetProperty("ok").GetBoolean(),"Notes remain editable after the keeper is renamed");
                var job=catalog.PrepareSaveJob(books[0].Id)!;
                scan=await host.Cleanup.ScanAsync();group=scan.Groups.Single();
                Reject(()=>host.Cleanup.Review(scan.Id,[new(group.Id,[books[2].Id],books[0].Id,"another-name.pdf")]),"An in-progress PDF save prevents renaming its target");
                catalog.ExecuteSaveJob(job);
                using(var pdf=new PdfDocument(review.Plans[0].FinalPath))Check(pdf.ReadCanonicalAnnotations().Any(n=>n.Comment=="Saved after renaming"),"Automatic PDF writeback follows the retained file's new path");
                using var db=new SqliteConnection($"Data Source={Path.Combine(shared,LibraryStore.StoreName)}");db.Open();using var q=db.CreateCommand();q.CommandText="PRAGMA foreign_key_check";using var reader=q.ExecuteReader();Check(!reader.Read(),"Shared cleanup leaves all SQLite ownership relationships intact");
            }
            Console.WriteLine($"Verified {checks} bulk cleanup checks using temporary SQLite and synthetic PDFs.");
        }
        finally{SqliteConnection.ClearAllPools();if(Path.GetFullPath(area).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(area,true);}
    }
}
