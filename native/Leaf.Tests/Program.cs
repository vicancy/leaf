using Leaf.Core;
using System.Text;
using System.Diagnostics;

if(args is ["--native-relay",var probePipe,var origin]){await SharedLibraryProtocolTests.Relay(probePipe,origin);return;}
if(args is ["--protocol-server",var serverPipe]){await SharedLibraryProtocolTests.Serve(serverPipe);return;}
if(args is ["--writeback-crash",var crashStore,var crashPhase]){PdfWritebackTests.CrashProcess(crashStore,crashPhase);return;}
if(args.Length>0&&args[0].StartsWith("chrome-extension://",StringComparison.Ordinal))
{
    using var config=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"probe-relay.json")));
    await Leaf.Shared.NativeRelay.RunAsync(Console.OpenStandardInput(),Console.OpenStandardOutput(),config.RootElement.GetProperty("pipeName").GetString()!,args[0],[config.RootElement.GetProperty("origin").GetString()!]);return;
}
if(args is ["--feature",var feature]){ReaderFeatureTests.Run(feature);return;}
if(args.Length>0)throw new ArgumentException("Use --feature review-regressions, --feature titlebar, or --feature chinese.");

var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
var qa=Path.Combine(root,".qa","native");Directory.CreateDirectory(qa);
var sample=Path.Combine(root,"native","Leaf.Tests","Fixtures","reading.pdf");
var checks=0;
void Check(bool value,string name){if(!value)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
var fixtures=Path.Combine(root,"native","Leaf.Tests","Fixtures");
using(var mixed=new PdfDocument(Path.Combine(fixtures,"mixed-pages.pdf")))
{
    var sizes=mixed.PageSizes();Check(sizes[0].Width<sizes[0].Height&&sizes[1].Width>sizes[1].Height,"Mixed page sizes honor crop boxes and rotation");
    Check(mixed.Outline().Count==2,"Chinese outline is readable");
    var marks=new List<Mark>();
    for(int page=1;page<=4;page++)
    {
        var glyphs=mixed.Text(page);Check(string.Concat(glyphs.Select(g=>g.Text)).Contains("中文阅读测试"),$"Chinese text extraction at rotation {(page-1)*90}");
        var boxes=glyphs.Where(g=>g.Text is "中" or "文" or "阅" or "读").Select(g=>g.Box).ToList();
        marks.Add(new("rotated-"+page,page,9,"#EDC74C",2,boxes,[],"旋转页面测试"));
    }
    File.WriteAllBytes(Path.Combine(qa,"mixed-annotated.pdf"),mixed.Export(marks,[]));
    using var reopened=new PdfDocument(Path.Combine(qa,"mixed-annotated.pdf"));
    for(int page=1;page<=4;page++)
    {
        var before=mixed.Render(page,500);var after=reopened.Render(page,500);int differences=0;
        var mark=marks[page-1];
        for(int i=0;i<before.Pixels.Length;i+=4)if(before.Pixels[i]!=after.Pixels[i]){int x=i/4%before.Width,y=i/4/before.Width;if(mark.Boxes.Any(b=>new Box(b.X-.01,b.Y-.01,b.Width+.02,b.Height+.02).Contains((double)x/before.Width,(double)y/before.Height)))differences++;}
        Check(differences>100,$"Saved highlight aligns with rotated glyphs on page {page}");
    }
}
using(var scan=new PdfDocument(Path.Combine(fixtures,"scanned.pdf")))
{
    Check(scan.Text(1).Count==0,"Scanned page reports no searchable text");
    using var marked=new PdfDocument(scan.Export([new("scan-ink",1,15,"#315BDC",2,[],[(.2,.3),(.6,.4)],"扫描件笔迹")],[]));
    Check(marked.ReadNotes(1).Count==1,"Scanned page supports ink annotations");
}
using(var encrypted=new PdfDocument(Path.Combine(fixtures,"encrypted.pdf"),"leaf-test"))Check(encrypted.ReadOnly&&encrypted.Render(1,200).Width==200,"Encrypted PDF opens read-only with its password");
using(var large=new PdfDocument(Path.Combine(fixtures,"long-document.pdf")))
{
    var clock=Stopwatch.StartNew();var sizes=large.PageSizes();var page=large.Render(160,800);
    Check(sizes.Count==160&&page.Glyphs.Count>0,"Long document supports direct last-page rendering");Console.WriteLine($"INFO: 160-page sizes + last-page render {clock.ElapsedMilliseconds} ms");
}
Check(Catalog.Within(@"C:\Books\one.pdf",@"C:\")&&!Catalog.Within(@"C:\Bookshelf\one.pdf",@"C:\Books"),"Drive roots and directory boundaries are handled correctly");
using(var document=new PdfDocument(sample))
{
    Check(document.PageCount==2,"PDF opens with expected page count");
    var rendered=document.Render(1,800);
    Check(rendered.Pixels.Any(v=>v<150),"Native rendering produces nonblank pixels");
    Check(string.Concat(rendered.Glyphs.Select(g=>g.Text)).Contains("quiet art"),"Text extraction and positions");
    Check(rendered.Glyphs.Where(g=>!string.IsNullOrWhiteSpace(g.Text)).All(g=>g.Box.Width>=0&&g.Box.Height>=0),"Character geometry");
    var marks=new List<Mark>{
        new("highlight-test",1,9,"#EDC74C",2,[new(.1,.39,.65,.025)],[],"Highlighted passage"),
        new("underline-test",1,10,"#315BDC",2,[new(.1,.46,.55,.025)],[],"Underlined passage"),
        new("ink-test",1,15,"#315BDC",2.5,[],[(.15,.72),(.20,.68),(.28,.73)],"Ink stroke"),
        new("note-test",1,1,"#EDC74C",2,[new(.8,.32,.035,.025)],[],"中文批注：值得再读一次")};
    var output=document.Export(marks,[]);File.WriteAllBytes(Path.Combine(qa,"annotations.pdf"),output);
    using var reopened=new PdfDocument(output);
    var notes=reopened.ReadNotes(1);
    Check(notes.Count==4&&notes.Select(n=>n.Kind).SequenceEqual(new[]{9,10,15,1}),"Four standard PDF annotation types survive reopen");
    Check(notes[3].Text==marks[3].Text,"Chinese annotation text survives save");
    var after=reopened.Render(1,800);
    Check(after.Pixels.Where((v,i)=>v!=rendered.Pixels[i]).Count()>400,"Persisted annotations render on the page");
    WriteBmp(Path.Combine(qa,"annotations.bmp"),after);
    using var deleted=new PdfDocument(reopened.Export([], [new(1,1)]));
    Check(deleted.ReadNotes(1).Count==3,"Existing annotation deletion survives save");
    var target=Path.Combine(qa,"conflict.pdf");File.Copy(sample,target,true);
    using var conflict=new PdfDocument(target);
    File.SetLastWriteTimeUtc(target,DateTime.UtcNow.AddMinutes(2));
    bool rejected=false;try{await conflict.SaveAsync(target,marks,[],true);}catch(IOException){rejected=true;}
    Check(rejected,"External file change prevents overwrite");
    var repeated=Path.Combine(qa,"repeated-save.pdf");File.Copy(sample,repeated,true);
    using(var saving=new PdfDocument(repeated)){await saving.SaveAsync(repeated,marks,[],true);await saving.SaveAsync(repeated,marks,[],true);}
    using(var saved=new PdfDocument(repeated))Check(saved.ReadNotes(1).Count==4,"Repeated saves do not duplicate annotations");
    var tasks=Enumerable.Range(0,4).Select(i=>Task.Run(()=>document.Render(i%2+1,200))).ToArray();
    await Task.WhenAll(tasks);Check(tasks.All(t=>t.Result.Width==200),"Concurrent requests serialize safely through PDFium");
}
await NtfsFeatureTests.Run();
Console.WriteLine($"Verified {checks} checks. Artifacts: {qa}");

static void WriteBmp(string path,PageImage image)
{
    using var writer=new BinaryWriter(File.Create(path));int size=image.Pixels.Length;
    writer.Write((ushort)0x4d42);writer.Write(54+size);writer.Write(0);writer.Write(54);writer.Write(40);writer.Write(image.Width);writer.Write(-image.Height);writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(0);writer.Write(size);writer.Write(3780);writer.Write(3780);writer.Write(0);writer.Write(0);writer.Write(image.Pixels);
}


