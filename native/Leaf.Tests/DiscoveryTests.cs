using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Security.Cryptography;

internal static class DiscoveryTests
{
    public static void Run()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var temp=Path.Combine(Path.GetTempPath(),"leaf-discovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        int checks=0;void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        string FileAt(string folder,string name){Directory.CreateDirectory(folder);var path=Path.Combine(folder,name);File.Copy(Path.Combine(root,"native/Leaf.Tests/Fixtures/reading.pdf"),path);return path;}
        int Count(WebSnapshot snapshot,string name)=>JsonSerializer.SerializeToElement(snapshot.Counts).GetProperty(name).GetInt32();
        try
        {
            string folder=Path.Combine(temp,"Books_%中文"),other=Path.Combine(temp,"Books_%中文-other");
            var a=new IndexedPdf(FileAt(folder,"old.pdf"),"stable-a",0);
            var b=new IndexedPdf(FileAt(other,"outside.pdf"),"stable-b",0);
            var db=Path.Combine(temp,"library.db");var volume=Path.GetPathRoot(temp)!;
            string restoredId,ignoredId;
            using(var catalog=new Catalog(db))
            {
                catalog.InitializeWebCatalog();
                catalog.ApplyNtfsIndex(volume,[a],[temp],[],live:false);
                catalog.ApplyNtfsIndex(volume,[a,b],[temp],[]);
                Check(catalog.Search(new(Filter:"new")).Total==0,"Cached data and the first live baseline do not mark the old library New");
                var c=new IndexedPdf(FileAt(Path.Combine(folder,"Notes"),"new.pdf"),"stable-c",0);
                catalog.ApplyNtfsIndex(volume,[a,b,c],[temp],[]);
                restoredId=catalog.FindPath(c.Path)!.Id;ignoredId=catalog.FindPath(a.Path)!.Id;
                var discovered=catalog.Get(restoredId).Discovered;
                Check(catalog.Search(new(Filter:"new")).Books.Single().Id==restoredId&&discovered>0,"An incremental index result records the first discovery time and New state");
                catalog.Progress(restoredId,2,5,false);
                Check(catalog.Get(restoredId).IsNew,"Loading page geometry without a successful open does not clear New");
                catalog.AddShelf("阅读");catalog.Metadata(restoredId,["中文"],["阅读"],"unread",true);
                var before=SHA256.HashData(File.ReadAllBytes(c.Path));
                catalog.IgnoreFolder(folder,true);
                var visible=catalog.WebSearch(new());
                Check(visible.Books.Single().Filename=="outside.pdf"&&visible.Total==Count(visible,"total")&&Count(visible,"newCount")==0,"Ignoring a folder updates results and counts without hiding similarly named folders");
                Check(catalog.Folders().All(f=>!Catalog.Within(f.Path,folder))&&catalog.Search(new(Filter:"ignored")).Total==2,"Folder navigation excludes ignored descendants and Ignored lists them");
                var d=new IndexedPdf(FileAt(folder,"future.pdf"),"stable-d",0);
                catalog.ApplyNtfsIndex(volume,[a,b,c,d],[temp],[]);
                Check(catalog.Search(new(Filter:"ignored")).Total==2&&catalog.WebSearch(new(Scope:"new")).Books.Single().Filename=="future.pdf"&&catalog.Folders().Any(f=>f.Path==folder),"Folder Ignore is a snapshot: a later PDF remains visible, marks New and returns its folder to navigation");
                catalog.IgnoreBook(ignoredId,true);
                catalog.IgnoreFolder(folder,false);
                Check(catalog.Search(new(Filter:"ignored")).Total==0&&catalog.Search(new(Filter:"new")).Books.Single().Name=="future.pdf","Bulk restore affects currently ignored PDFs without clearing a later PDF's New state");
                catalog.IgnoreFolder(folder,true);catalog.IgnoreBook(restoredId,false);
                var restored=catalog.WebSearch(new());
                Check(restored.Books.Any(x=>x.Id==restoredId)&&catalog.Search(new(Filter:"ignored")).Total==2,"One PDF can be restored while other PDFs from the same batch remain ignored");
                Check(catalog.Get(restoredId).Page==2&&catalog.Get(restoredId).Tags.SequenceEqual(["中文"])&&catalog.Get(restoredId).Shelves.SequenceEqual(["阅读"])&&SHA256.HashData(File.ReadAllBytes(c.Path)).SequenceEqual(before),"Ignore and restore preserve the PDF bytes, tags, shelves and reading progress");
                var renamed=c with{Path=Path.Combine(folder,"renamed.pdf")};File.Move(c.Path,renamed.Path);
                catalog.ApplyNtfsIndex(volume,[a,b,renamed,d],[temp],[]);
                Check(catalog.FindPath(renamed.Path)!.Id==restoredId&&!catalog.WebGet(restoredId).Ignored&&!catalog.Get(restoredId).IsNew&&catalog.Get(restoredId).Discovered==discovered,"Stable file identity preserves restored visibility and discovery state across renames");
                var e=new IndexedPdf(FileAt(other,"later.pdf"),"stable-e",0);
                catalog.ApplyNtfsIndex(volume,[a,b,renamed,d,e],[temp],[]);
                var eId=catalog.FindPath(e.Path)!.Id;
                Check(catalog.WebSearch(new(Scope:"new")).Books.Single().Id==eId,"New navigation returns only visible newly discovered PDFs");
                catalog.Progress(eId,1,2,true);catalog.ApplyNtfsIndex(volume,[a,b,renamed,d,e],[temp],[]);
                Check(!catalog.Get(eId).IsNew&&catalog.Search(new(Filter:"new")).Total==0,"Opening a PDF clears New permanently across repeated index updates");
                var f=new IndexedPdf(FileAt(other,"latest.pdf"),"stable-f",0);
                catalog.ApplyNtfsIndex(volume,[a,b,renamed,d,e,f],[temp],[]);catalog.MarkAllSeen();
                Check(catalog.Search(new(Filter:"new")).Total==0&&catalog.Get(catalog.FindPath(f.Path)!.Id).LastOpened==0,"Mark all as seen clears badges without marking PDFs as read");
                catalog.IgnoreBook(catalog.FindPath(f.Path)!.Id,true);
                var renamedIgnored=f with{Path=Path.Combine(other,"ignored-renamed.pdf")};File.Move(f.Path,renamedIgnored.Path);
                catalog.ApplyNtfsIndex(volume,[a,b,renamed,d,e,renamedIgnored],[temp],[]);
                Check(catalog.WebGet(catalog.FindPath(renamedIgnored.Path)!.Id).Ignored,"An individually ignored PDF stays ignored after a rename and reindex");
            }
            using(var reopened=new Catalog(db))
            {
                reopened.InitializeWebCatalog();
                Check(reopened.IgnoredFolders().Contains(folder)&&reopened.WebGet(ignoredId).Ignored&&!reopened.WebGet(restoredId).Ignored&&reopened.Search(new(Filter:"new")).Total==0,"Per-PDF Ignore, restored visibility and seen state survive restart");
            }
            // Exercise a real migration of pre-feature catalog rows, not only a fresh database.
            var oldDb=Path.Combine(temp,"old.db");
            using(var old=new Catalog(oldDb)){old.Discover([new(a.Path)]);}
            using(var connection=new SqliteConnection("Data Source="+oldDb))
            {
                connection.Open();using var command=connection.CreateCommand();
                command.CommandText="ALTER TABLE books DROP COLUMN discovered;ALTER TABLE books DROP COLUMN is_new;ALTER TABLE books DROP COLUMN ignored;DROP TABLE IF EXISTS ignored_folders;PRAGMA user_version=3;";command.ExecuteNonQuery();
            }
            using(var migrated=new Catalog(oldDb))Check(migrated.Search(new()).Total==1&&migrated.Search(new(Filter:"new")).Total==0,"Upgrading a previous catalog preserves its books without labelling them New");
            var rulesDb=Path.Combine(temp,"rules-032.db");
            var exception=FileAt(folder,"restored-in-032.pdf");
            using(var old=new Catalog(rulesDb)){old.Discover([new(a.Path),new(exception),new(b.Path)]);old.MarkAllSeen();}
            using(var connection=new SqliteConnection("Data Source="+rulesDb))
            {
                connection.Open();using var command=connection.CreateCommand();
                command.CommandText="CREATE TABLE ignored_folders(path TEXT PRIMARY KEY COLLATE NOCASE,prefix TEXT NOT NULL COLLATE NOCASE);INSERT INTO ignored_folders VALUES($folder,$prefix);UPDATE books SET ignored=-1 WHERE path=$exception;PRAGMA user_version=4;";
                command.Parameters.AddWithValue("$folder",folder);command.Parameters.AddWithValue("$prefix",folder+Path.DirectorySeparatorChar);command.Parameters.AddWithValue("$exception",exception);command.ExecuteNonQuery();
            }
            using(var migrated=new Catalog(rulesDb))
            {
                Check(migrated.Search(new(Filter:"ignored")).Books.Single().Path==a.Path&&migrated.Search(new()).Books.Any(book=>book.Path==exception),"Migrating 0.3.2 folder rules retains currently hidden PDFs and prior individual restores");
                var later=FileAt(folder,"after-upgrade.pdf");migrated.Discover([new(later)]);
                Check(migrated.Search(new(Filter:"new")).Books.Single().Path==later,"The migrated folder rule cannot hide PDFs discovered after upgrading");
            }
            using(var again=new Catalog(rulesDb))Check(again.Search(new(Filter:"ignored")).Total==1&&again.Search(new(Filter:"new")).Total==1,"The rule-to-snapshot migration is idempotent across restarts");
            SharedDiscovery(Path.Combine(temp,"shared"),Path.Combine(root,"native/Leaf.Tests/Fixtures/reading.pdf"),Check);
            Console.WriteLine($"Verified {checks} discovery and restore checks.");
        }
        finally{SqliteConnection.ClearAllPools();Directory.Delete(temp,true);}
    }
    static void SharedDiscovery(string directory,string sample,Action<bool,string> check)
    {
        string folder=Path.Combine(directory,"PDFs");Directory.CreateDirectory(folder);
        var host=new LegacyLibraryHost(new(directory,folder,null),_=>{});
        try
        {
            var catalog=host.Catalog;string volume=Path.GetPathRoot(folder)!;
            IndexedPdf Add(string name){string path=Path.Combine(folder,name+".pdf");File.Copy(sample,path);return new(path,Catalog.FileIdentity(path)!,0);}
            var old=Add("old");catalog.ApplyNtfsIndex(volume,[old],[folder],[],live:false);
            var baseline=Add("baseline");catalog.ApplyNtfsIndex(volume,[old,baseline],[folder],[]);
            check(catalog.WebSearch(new(Scope:"new")).Total==0,"Shared cached and first live discovery preserve the same baseline rule as legacy storage");
            catalog.IgnoreFolder(folder,true);var later=Add("later");catalog.ApplyNtfsIndex(volume,[old,baseline,later],[folder],[]);
            string id=catalog.FindPath(later.Path)!.Id;
            check(catalog.WebSearch(new(Scope:"new")).Books.Single().Id==id,"Shared incremental discovery marks only later arrivals New");
            catalog.IgnoreFolder(folder,false);
            check(catalog.WebSearch(new(Scope:"new")).Books.Single().Id==id&&catalog.WebSearch(new(Scope:"ignored")).Total==0,"Shared folder restore preserves the New state of documents outside the ignored snapshot");
            catalog.ApplyNtfsIndex(volume,[old,baseline,later],[folder],[],live:false);
            check(catalog.WebGet(id).IsNew,"Reading cached metadata does not clear an existing New badge");
            var client=catalog.OpenSharedClient("App");string operation=Guid.NewGuid().ToString("N");
            var command=JsonSerializer.SerializeToElement(new{operationId=operation,writerEpoch=client.WriterEpoch,action="mark-seen"},Leaf.Shared.Wire.Json);
            var accepted=catalog.LibraryCommand(client,"library.discovery",command);
            var newest=Add("newest");catalog.ApplyNtfsIndex(volume,[old,baseline,later,newest],[folder],[]);
            var replay=catalog.LibraryCommand(client,"library.discovery",command);
            check(accepted.GetRawText()==replay.GetRawText()&&catalog.WebSearch(new(Scope:"new")).Books.Single().Filename=="newest.pdf","Replaying mark-seen returns its receipt without acknowledging a newer arrival");
            var invalid=JsonSerializer.SerializeToElement(new{operationId="invalid-discovery",writerEpoch=client.WriterEpoch,action="ignore-folder"},Leaf.Shared.Wire.Json);
            var failure=catalog.LibraryCommand(client,"library.discovery",invalid);bool rejected=!failure.GetProperty("ok").GetBoolean()&&failure.GetProperty("error").GetProperty("code").GetString()=="InvalidRequest";
            check(rejected&&catalog.WebSearch(new(Scope:"ignored")).Total==0,"An invalid discovery request cannot partly change visibility");
        }
        finally{host.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        using var reopened=new Catalog(Path.Combine(directory,NotesMigration.StoreName),true);
        check(reopened.WebSearch(new(Scope:"new")).Books.Single().Filename=="newest.pdf","Shared discovery and acknowledgement survive reopening SQLite");
    }
}
