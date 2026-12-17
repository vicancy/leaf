using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class BookRecycleTests
{
    public static async Task Run()
    {
        var temp=Path.Combine(Path.GetTempPath(),"leaf-book-recycle-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        int checks=0;void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        try
        {
            var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
            var first=Path.Combine(temp,"中文阅读.pdf");var second=Path.Combine(temp,"Another.pdf");
            File.Copy(fixture,first);File.Copy(fixture,second);
            var recycled=Path.Combine(temp,"recycled");Directory.CreateDirectory(recycled);
            using var catalog=new Catalog(Path.Combine(temp,"library.db"));catalog.Discover([new(first),new(second)]);
            var id=catalog.FindPath(first)!.Id;var other=catalog.FindPath(second)!.Id;
            catalog.SetPage(id,2);catalog.BookmarkPage(id,1,"Keep","中文书签");
            using var session=new WebPdfSession(catalog);
            var token=JsonSerializer.SerializeToElement(session.Open(id)).GetProperty("session").GetString()!;
            bool failed=false;
            try{await session.RecycleBook(id,_=>throw new IOException("Windows could not recycle this PDF."));}catch(IOException){failed=true;}
            Check(failed&&File.Exists(first)&&catalog.WebSearch(new()).Total==2&&session.Text(token,1).Count>0,"A recycle failure preserves the PDF, its library entry and the open reading session");
            await session.RecycleBook(id,path=>File.Move(path,Path.Combine(recycled,Path.GetFileName(path))));
            Check(!File.Exists(first)&&File.Exists(second)&&catalog.WebSearch(new()).Total==1&&catalog.WebSearch(new()).Books.Single().Id==other,"Recycling one book removes only that file and updates the actual SQLite library");
            bool closed=false;try{session.Text(token,1);}catch(InvalidOperationException){closed=true;}
            Check(closed,"Recycling the open book invalidates its old PDF session");
            File.Move(Path.Combine(recycled,Path.GetFileName(first)),first);catalog.Discover([new(first)]);
            Check(catalog.FindPath(first)!.Id==id&&catalog.Get(id).Page==2&&catalog.SharedBookmarkList(catalog.OpenSharedClient("App"),id).Items.Single().Note=="中文书签","Restoring the PDF retains its identity, reading position and saved bookmark");
            token=JsonSerializer.SerializeToElement(session.Open(id)).GetProperty("session").GetString()!;
            await session.RecycleBook(other,path=>File.Move(path,Path.Combine(recycled,Path.GetFileName(path))));
            Check(session.Text(token,1).Count>0&&File.Exists(first),"Recycling a different book keeps the current document readable");
            Console.WriteLine($"Verified {checks} single-book recycling checks using temporary SQLite and PDFs.");
        }
        finally{SqliteConnection.ClearAllPools();if(Path.GetFullPath(temp).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(temp,true);}
    }
}
