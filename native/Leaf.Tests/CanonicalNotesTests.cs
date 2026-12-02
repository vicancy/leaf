using Leaf.Core;
using System.Security.Cryptography;

internal static class CanonicalNotesTests
{
    public static void Run()
    {
        var fixture=new SharedLibraryFixtures("canonical-notes");fixture.Create();int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(Exception e)when(e is ArgumentException or InvalidDataException){rejected=true;}Check(rejected,label);}
        var files=new List<object>();
        SharedLibraryFixtures.WriteGeometryPdf(Path.Combine(fixture.PdfRoot,"inherited.pdf"),true);
        foreach(string filename in new[]{"geometry.pdf","mixed-pages.pdf","scanned.pdf","inherited.pdf"})
        {
            string source=Path.Combine(fixture.PdfRoot,filename);byte[] before=File.ReadAllBytes(source);
            using var pdf=new PdfDocument(source);var manifest=pdf.PageManifest();var marks=new List<AnnotationWrite>();
            for(int page=0;page<pdf.PageCount;page++)
            {
                var info=manifest[page];
                if(filename=="geometry.pdf")Check(info.UserUnit==2&&info.Rotate==page*90&&info.MediaBox.SequenceEqual(new double[]{-20,-10,600,800})&&info.CropBox.SequenceEqual(new double[]{30,40,570,740}),"Explicit MediaBox/CropBox/UserUnit/Rotate page "+page);
                if(filename=="inherited.pdf")Check(info.UserUnit==1.5&&info.Rotate==(page==0?270:page*90)&&info.CropBox.SequenceEqual(new double[]{-120,-60,500,740}),"Inherited negative CropBox/Rotate and indirect non-inherited UserUnit page "+page);
                var point=info.ToPdf(.2,.3);var roundtrip=info.ToNormalized(point[0],point[1]);
                Check(Math.Abs(roundtrip[0]-.2)<1e-10&&Math.Abs(roundtrip[1]-.3)<1e-10,"Canonical transform roundtrip "+filename+" page "+page);
                // A skewed quad tests preservation of all four corners, not a bounding box.
                double[][] quad=[info.ToPdf(.2,.3),info.ToPdf(.5,.32),info.ToPdf(.21,.36),info.ToPdf(.51,.38)];
                marks.Add(new("text-"+page,page,"highlight",new(Quads:[quad]),"中文批注\n第二行 😀","中文跨行 excerpt","#315bdc"));
                marks.Add(new("region-"+page,page,"region",new(Quad:quad),"区域","","#e3b552"));
                marks.Add(new("point-"+page,page,"note",new(Point:point),"点注释","","#315bdc"));
                marks.Add(new("ink-"+page,page,"ink",new(Paths:[[info.ToPdf(.1,.5),info.ToPdf(.4,.6),info.ToPdf(.6,.5)]],Width:3),"笔迹","","#315bdc"));
            }
            string output=Path.Combine(fixture.PdfRoot,"canonical-"+filename);File.WriteAllBytes(output,pdf.ExportCanonical(marks,[]));
            using var reread=new PdfDocument(output);var read=reread.ReadCanonicalAnnotations();
            foreach(var mark in marks)
            {
                var note=read.Single(n=>n.Nm==mark.Id);var expected=mark.Geometry.Coordinates().SelectMany(p=>p).ToArray();var actual=note.Geometry!.Coordinates().SelectMany(p=>p).ToArray();
                Check(note.Kind==mark.Kind&&note.Comment==mark.Comment&&note.Excerpt==mark.Excerpt&&note.Color==mark.Color&&actual.Length==expected.Length&&actual.Zip(expected).All(p=>Math.Abs(p.First-p.Second)<.001),"Canonical PDF readback "+filename+" "+mark.Id);
                if(mark.Kind=="ink")Check(note.Geometry.Width==3,"Ink width survives PDF readback");
            }
            Check(before.SequenceEqual(File.ReadAllBytes(source)),"Export leaves source untouched "+filename);
            Check(read.Count(n=>n.Kind=="unsupported")==pdf.ReadCanonicalAnnotations().Count(n=>n.Kind=="unsupported"),"Unknown PDF objects survive "+filename);
            var original=read.First(n=>n.Nm=="text-0");var changed=marks[0] with{Comment="修改"};
            using var edited=new PdfDocument(reread.ExportCanonical([changed],[original with{IndexHint=999}]));
            Check(edited.ReadCanonicalAnnotations().Single(n=>n.Nm==changed.Id).Comment=="修改","Fingerprint identifies annotation independently of index hint");
            Reject(()=>reread.ExportCanonical([changed],[original with{Fingerprint="different"}]),"Mismatched binding refuses to edit another PDF object");
            Reject(()=>reread.ExportCanonical([changed],[]),"Duplicate NM does not overwrite an unrelated object");
            files.Add(new{source,output,manifest,notes=marks});
        }
        using(var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"geometry.pdf")))
        {
            var page=pdf.PageManifest()[1];var draft=new WebMark("legacy",2,"highlight",Quads:[[[.2,.3],[.5,.3],[.2,.4],[.5,.4]]]);
            Reject(()=>LegacyAnnotationGeometry.Convert(draft,page,true,false),"Unproven legacy source remains unresolved");
            var converted=LegacyAnnotationGeometry.Convert(draft,page,true,true);
            Check(converted.Quads![0][0].SequenceEqual(page.ToPdf(.2,.3)),"Verified normalized draft uses exact source transform");
        }
        Reject(()=>new AnnotationGeometry(Point:[double.NaN,3]).Validate("note"),"Non-finite coordinates rejected");
        Reject(()=>new AnnotationGeometry(Point:[1,2],Paths:[[[1,2],[3,4]]]).Validate("note"),"Mixed geometry kinds rejected");
        AnnotationGeometry.ValidateText(string.Concat(Enumerable.Repeat("😀",8000)));
        Reject(()=>AnnotationGeometry.ValidateText(new string('中',8001)),"Text limit counts Unicode scalars");
        fixture.Write("canonical-notes.json",new{checks,files});Console.WriteLine("Canonical Notes evidence: "+Path.Combine(fixture.Root,"canonical-notes.json"));
    }
}
