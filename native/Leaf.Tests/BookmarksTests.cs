using Leaf.Core;
using System.Security.Cryptography;

internal static class BookmarksTests
{
    public static void Run()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var temp=Path.Combine(Path.GetTempPath(),"leaf-bookmarks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        int count=0;void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);count++;Console.WriteLine("PASS: "+name);}
        try
        {
            var path=Path.Combine(temp,"中文阅读.pdf");File.Copy(Path.Combine(root,"native/Leaf.Tests/Fixtures/reading.pdf"),path);
            var other=Path.Combine(temp,"other.pdf");File.Copy(path,other);var hash=SHA256.HashData(File.ReadAllBytes(path));
            var database=Path.Combine(temp,"library.db");string id,otherId;
            using(var catalog=new Catalog(database))
            {
                catalog.Discover([new(path),new(other)]);id=catalog.FindPath(path)!.Id;otherId=catalog.FindPath(other)!.Id;
                Check(catalog.ReadBookmarks(id).Count==0,"New document has no personal bookmarks");
                catalog.SaveBookmarks(id,[new(2,"  第二章  ","第一行\n第二行"),new(1," ","")]);
                var values=catalog.ReadBookmarks(id);Check(values.Count==2&&values[0].Title=="Page 1"&&values[1].Title=="第二章","SQLite saves bookmarks in page order with default names");
                Check(catalog.ReadBookmarks(otherId).Count==0,"Bookmarks belong only to their document");
                values[1]=values[1] with{Note="编辑后的中文备注"};catalog.SaveBookmarks(id,values);
                catalog.Progress(id,2,2,true);catalog.SetSetting("webDraft:"+id,"[]");
            }
            using(var reopened=new Catalog(database))
            {
                var saved=reopened.ReadBookmarks(id);Check(saved[1].Note=="编辑后的中文备注","Chinese names and notes survive closing and reopening the real database");
                bool rejected=false;try{reopened.SaveBookmarks(id,[new(1,"one",""),new(1,"duplicate","")]);}catch(ArgumentException){rejected=true;}
                Check(rejected&&reopened.ReadBookmarks(id).Count==2,"Invalid updates leave saved bookmarks intact");
                reopened.SaveBookmarks(otherId,[new(1,"Other","")]);reopened.SaveBookmarks(id,saved.Where(b=>b.Page!=1).ToList());
                Check(reopened.ReadBookmarks(id).Single().Page==2&&reopened.ReadBookmarks(otherId).Count==1,"Delete removes only the selected document bookmark");
            }
            Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(hash),"Bookmark edits never change PDF bytes");
            Console.WriteLine($"Verified {count} bookmark checks.");
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(temp,true);}
    }
}
