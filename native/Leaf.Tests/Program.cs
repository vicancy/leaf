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
    var marks=new List<AnnotationWrite>();
    var locations=new List<List<Box>>();
    for(int page=1;page<=4;page++)
    {
        var glyphs=mixed.Text(page);Check(string.Concat(glyphs.Select(g=>g.Text)).Contains("中文阅读测试"),$"Chinese text extraction at rotation {(page-1)*90}");
        var boxes=glyphs.Where(g=>g.Text is "中" or "文" or "阅" or "读").Select(g=>g.Box).ToList();
        locations.Add(boxes);
        var manifest=mixed.PageManifest()[page-1];
        marks.Add(new("rotated-"+page,page-1,"highlight",new(Quads:boxes.Select(b=>new[]{manifest.ToPdf(b.X,b.Y),manifest.ToPdf(b.X+b.Width,b.Y),manifest.ToPdf(b.X,b.Y+b.Height),manifest.ToPdf(b.X+b.Width,b.Y+b.Height)}).ToArray()),"旋转页面测试","","#EDC74C"));
    }
    File.WriteAllBytes(Path.Combine(qa,"mixed-annotated.pdf"),mixed.ExportCanonical(marks,[]));
    using var reopened=new PdfDocument(Path.Combine(qa,"mixed-annotated.pdf"));
    for(int page=1;page<=4;page++)
    {
        var before=mixed.Render(page,500);var after=reopened.Render(page,500);int differences=0;
        var boxes=locations[page-1];
        for(int i=0;i<before.Pixels.Length;i+=4)if(before.Pixels[i]!=after.Pixels[i]){int x=i/4%before.Width,y=i/4/before.Width;if(boxes.Any(b=>new Box(b.X-.01,b.Y-.01,b.Width+.02,b.Height+.02).Contains((double)x/before.Width,(double)y/before.Height)))differences++;}
        Check(differences>100,$"Saved highlight aligns with rotated glyphs on page {page}");
    }
}
using(var scan=new PdfDocument(Path.Combine(fixtures,"scanned.pdf")))
{
    Check(scan.Text(1).Count==0,"Scanned page reports no searchable text");
    using var marked=new PdfDocument(scan.ExportCanonical([new("scan-ink",0,"ink",new(Paths:[[[70,180],[150,240]]]),"扫描件笔迹","","#315BDC")],[]));
    Check(marked.ReadCanonicalAnnotations().Count==1,"Scanned page supports ink annotations");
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
    Check(document.CanPrint,"An unrestricted PDF allows printing");
    var rendered=document.Render(1,800);
    Check(rendered.Pixels.Any(v=>v<150),"Native rendering produces nonblank pixels");
    Check(string.Concat(rendered.Glyphs.Select(g=>g.Text)).Contains("quiet art"),"Text extraction and positions");
    Check(rendered.Glyphs.Where(g=>!string.IsNullOrWhiteSpace(g.Text)).All(g=>g.Box.Width>=0&&g.Box.Height>=0),"Character geometry");
    AnnotationWrite[] marks=[
        new("highlight-test",0,"highlight",new(Quads:[[[60,520],[380,520],[60,500],[380,500]]]),"Highlighted passage","","#EDC74C"),
        new("underline-test",0,"underline",new(Quads:[[[60,450],[360,450],[60,430],[360,430]]]),"Underlined passage","","#315BDC"),
        new("ink-test",0,"ink",new(Paths:[[[100,220],[145,245],[180,210]]],Width:2.5),"Ink stroke","","#315BDC"),
        new("note-test",0,"note",new(Point:[400,550]),"中文批注：值得再读一次","","#EDC74C")];
    var output=document.ExportCanonical(marks,[]);File.WriteAllBytes(Path.Combine(qa,"annotations.pdf"),output);
    using var reopened=new PdfDocument(output);
    var notes=reopened.ReadCanonicalAnnotations();
    Check(notes.Count==4&&notes.Select(n=>n.Kind).SequenceEqual(marks.Select(n=>n.Kind)),"Four standard PDF annotation types survive reopen");
    Check(notes[3].Comment==marks[3].Comment,"Chinese annotation text survives save");
    var after=reopened.Render(1,800);
    Check(after.Pixels.Where((v,i)=>v!=rendered.Pixels[i]).Count()>400,"Persisted annotations render on the page");
    WriteBmp(Path.Combine(qa,"annotations.bmp"),after);
    using var deleted=new PdfDocument(reopened.ExportCanonical([], [notes[1]]));
    Check(deleted.ReadCanonicalAnnotations().Count==3,"Existing annotation deletion survives save");
    using var repeated=new PdfDocument(reopened.ExportCanonical(marks,notes));
    Check(repeated.ReadCanonicalAnnotations().Count==4,"Replacing bound annotations does not duplicate them");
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
