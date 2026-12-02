using Leaf.Core;
using System.Text.Json;

internal static class WebIntegrationTests
{
    public static async Task Run()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));var temp=Path.Combine(Path.GetTempPath(),"leaf-web-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        int count=0;void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);count++;Console.WriteLine("PASS: "+name);}
        try
        {
            var sample=Path.Combine(root,"native","Leaf.Tests","Fixtures","mixed-pages.pdf");var reading=Path.Combine(temp,"中文阅读.pdf");File.Copy(sample,reading);
            var db=Path.Combine(temp,"library.db");string tagId,shelfId,bookId;
            using(var catalog=new Catalog(db))
            {
                var files=new List<FileInfo>{new(reading)};
                for(int i=0;i<225;i++){var file=Path.Combine(temp,$"Book {i:000}.pdf");File.WriteAllText(file,"%PDF-1.7\n");files.Add(new(file));}
                catalog.Discover(files);bookId=catalog.FindPath(reading)!.Id;catalog.AddShelf("正在读");catalog.AddShelf("Research");catalog.Metadata(bookId,["中文","Old tag"],["正在读","Research"],"reading",true);catalog.Progress(bookId,3,4,true);
                catalog.InitializeWebCatalog();var first=catalog.WebSearch(new());
                Check(first.Total==226&&first.Books.Count==200,"Desktop library reports full count with bounded pages");
                var next=catalog.WebSearch(new(Offset:200));Check(next.Books.Count==26&&!first.Books.Select(b=>b.Id).Intersect(next.Books.Select(b=>b.Id)).Any(),"Next page contains no duplicate books");
                var book=catalog.WebGet(bookId);shelfId=first.Shelves.Single(s=>s.Name=="正在读").Id;tagId=first.Tags.Single(t=>t.Name=="中文").Id;
                Check(book.Page==3&&book.Tags.Contains(tagId)&&book.Shelves.Contains(shelfId),"Existing tags, shelves and reading position migrate without replacement");
                var tags=first.Tags.Select(t=>t.Id==tagId?t with{Name="中文研究",Color="#805040"}:t).ToList();
                catalog.WebCommit(new(first.Revision,[],tags));
                var filtered=catalog.WebSearch(new(Filters:[new("tag",tagId),new("shelf",shelfId),new("status","reading")]));
                Check(filtered.Total==1&&filtered.Books[0].Id==bookId&&catalog.Get(bookId).Tags.Contains("中文研究"),"Global rename keeps tag ID and composed filters resolve correctly");
                bool stale=false;try{catalog.WebCommit(new(first.Revision,[]));}catch(InvalidOperationException){stale=true;}Check(stale,"Stale edits cannot overwrite newer metadata");
                var current=catalog.WebSearch(new());var bad=current.Tags.Select(t=>t.Id==tagId?t with{Color="invalid"}:t).ToList();bool rejected=false;
                try{catalog.WebCommit(new(current.Revision,[],bad));}catch(ArgumentException){rejected=true;}
                Check(rejected&&catalog.WebSearch(new()).Revision==current.Revision,"Invalid edits roll back the actual SQLite transaction");
                var research=current.Shelves.Single(s=>s.Name=="Research").Id;
                catalog.WebCommit(new(current.Revision,[new(bookId,[tagId],[research],true,false)]));
                Check(catalog.Get(bookId).Path==reading&&catalog.Get(bookId).Page==3&&catalog.Get(bookId).Shelves.SequenceEqual(["Research"]),"Inline membership edits preserve file path and progress");
                using var session=new WebPdfSession(catalog);
                var opened=JsonSerializer.SerializeToElement(session.Open(bookId));var token=opened.GetProperty("session").GetString()!;
                Check(string.Concat(session.Text(token,1).Select(g=>g.Text)).Contains("中文阅读测试"),"Shared reader receives Chinese glyph positions from PDFium");
                var image=session.Render(token,1,480);Check(image[0]=='B'&&image[1]=='M'&&image.Length>480*100,"PDFium supplies a real page image to the web surface");
                var cover=session.Cover(bookId)!;
                Check(cover[0]=='B'&&cover[1]=='M'&&BitConverter.ToInt32(cover,18)==240&&cover.Skip(54).Where((_,i)=>i%4!=3).Any(value=>value<150),"Library cover contains real first-page pixels at thumbnail resolution");
                Check(ReferenceEquals(cover,session.Cover(bookId)),"Unchanged PDF thumbnails reuse the bounded cache");
                var alternate=Path.Combine(temp,"alternate.pdf");File.Copy(Path.Combine(root,"native","Leaf.Tests","Fixtures","scanned.pdf"),alternate);catalog.Discover([new(alternate)]);var alternateId=catalog.FindPath(alternate)!.Id;
                Check(session.Cover(alternateId) is {Length:>54}&&session.Text(token,1).Count>0,"Reading another book's cover leaves the current PDF session open");
                var oldCover=session.Cover(alternateId)!;File.Copy(sample,alternate,true);File.SetLastWriteTimeUtc(alternate,DateTime.UtcNow.AddSeconds(2));
                Check(!session.Cover(alternateId)!.SequenceEqual(oldCover),"Replacing a PDF invalidates its cached first-page image");
                File.Delete(alternate);Check(session.Cover(alternateId) is null,"A deleted PDF cannot keep showing a stale cover");
                var broken=catalog.FindPath(Path.Combine(temp,"Book 000.pdf"))!;
                Check(session.Cover(broken.Id) is null,"Invalid PDFs have no decorative fallback cover");
                var locked=Path.Combine(temp,"locked.pdf");File.Copy(Path.Combine(root,"native","Leaf.Tests","Fixtures","encrypted.pdf"),locked);catalog.Discover([new(locked)]);
                Check(session.Cover(catalog.FindPath(locked)!.Id) is null,"Password-protected PDFs omit the cover without interrupting browsing");
                var marks=new List<WebMark>{new("note",1,"note",Point:[.5,.5],Comment:"共享界面批注"),new("highlight",1,"highlight",Quads:[[[.1,.2],[.5,.2],[.1,.25],[.5,.25]]])};
                using(var exported=new PdfDocument(session.Export(token,marks)))Check(exported.ReadNotes(1).Any(n=>n.Text=="共享界面批注")&&exported.ReadNotes(1).Count>=2,"Web annotation coordinates export as standard PDF annotations");
                await session.Save(token,marks);await session.Save(token,marks);
                using(var saved=new PdfDocument(reading))Check(saved.ReadNotes(1).Count==2,"Repeated original saves do not duplicate annotations");
                Check(catalog.Setting("webDraft:"+bookId)=="[]","Saved original clears the replayable draft");
                session.Open(bookId);bool closed=false;try{session.Text(token,1);}catch(InvalidOperationException){closed=true;}Check(closed,"Requests from a closed document cannot read a newly opened PDF");
            }
            using(var reopened=new Catalog(db)){reopened.InitializeWebCatalog();var snapshot=reopened.WebSearch(new());Check(snapshot.Tags.Single(t=>t.Name=="中文研究").Id==tagId&&reopened.Get(bookId).Page==3,"Stable tag IDs and progress survive reopening the database");}
            Console.WriteLine($"Verified {count} shared-interface checks.");
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(temp,true);}
    }
}
