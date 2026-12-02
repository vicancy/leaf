using Leaf.Core;
using System.Text.Json;

internal static class NotesTests
{
    public static async Task Run()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var temp=Path.Combine(Path.GetTempPath(),"leaf-notes-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        int checks=0;void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        try
        {
            var file=Path.Combine(temp,"notes.pdf");File.Copy(Path.Combine(root,"native/Leaf.Tests/Fixtures/mixed-pages.pdf"),file);
            using var catalog=new Catalog(Path.Combine(temp,"library.db"));catalog.Discover([new(file)]);
            var id=catalog.FindPath(file)!.Id;using var session=new WebPdfSession(catalog);
            string Open()=>JsonSerializer.SerializeToElement(session.Open(id)).GetProperty("session").GetString()!;
            var token=Open();
            var marks=Enumerable.Range(1,4).Select(page=>new WebMark("area-"+page,page,"highlight","#89b6e4",Quads:[[[.2,.3],[.6,.3],[.2,.5],[.6,.5]]],Comment:"区域评论 "+page,Region:true)).ToList();
            marks.Add(new("text",1,"highlight","#e89594",Quads:[[[.1,.1],[.6,.1],[.1,.13],[.6,.13]]],Text:"选中的中文",Comment:"中文评论\n第二行"));
            catalog.SetSetting("webDraft:"+id,JsonSerializer.Serialize(marks));
            var restored=JsonSerializer.Deserialize<List<WebMark>>(catalog.Setting("webDraft:"+id)!)!;
            Check(restored[0].Region&&restored[^1].Text=="选中的中文","Actual SQLite draft retains area and Chinese text anchors");
            using(var before=new PdfDocument(file))using(var output=new PdfDocument(session.Export(token,restored)))
            {
                for(int page=1;page<=4;page++)
                {
                    var note=output.ReadNotes(page).First();
                    Check(note.Region&&note.Color=="#89b6e4"&&note.Text=="区域评论 "+page,"Area color and comment survive PDF rotation "+((page-1)*90));
                    var a=before.Render(page,400);var b=output.Render(page,400);
                    Check(a.Pixels.Where((v,i)=>v!=b.Pixels[i]).Count()>100,"Saved region renders visibly on page "+page);
                }
                var text=output.ReadNotes(1).Last();Check(text.Excerpt=="选中的中文"&&text.Text=="中文评论\n第二行","Text quote stays separate from multiline comment");
            }
            await session.Save(token,restored);token=Open();
            var notes=JsonSerializer.SerializeToElement(session.Notes(token));
            Check(notes.GetArrayLength()==5&&notes[0].GetProperty("region").GetBoolean(),"Reopened desktop session returns the complete Notes overview");
            var edit=new WebMark("pdf-1-1",1,"existing",AnnotationIndex:1,Comment:"编辑后的评论");
            await session.Save(token,[edit]);await session.Save(token,[edit]);
            using(var saved=new PdfDocument(file))
            {
                var text=saved.ReadNotes(1).Last();Check(text.Text=="编辑后的评论"&&text.Excerpt=="选中的中文","Existing note edits preserve text anchors without duplicate annotations");
                Check(saved.ReadNotes(1).Count==2&&saved.ReadNotes(2).Single().Region,"Editing preserves other notes and area markers");
            }
            Check(catalog.Setting("webDraft:"+id)=="[]","Saving clears replayable drafts only after success");
            var scan=Path.Combine(root,"native/Leaf.Tests/Fixtures/scanned.pdf");using var scanned=new PdfDocument(scan);
            using var marked=new PdfDocument(scanned.Export(WebPdfSession.Marks([marks[0]]),[]));
            Check(scanned.Text(1).Count==0&&marked.ReadNotes(1).Single().Region,"Scanned PDF accepts a colored area comment without OCR or image capture");
            Console.WriteLine($"Verified {checks} Notes checks.");
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(temp,true);}
    }
}
