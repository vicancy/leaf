using Leaf.Core;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static Leaf.Core.PdfNative;

internal static class SharedLibraryPdfRiskTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string newFile,string existing,IntPtr security);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("pdf-risks");fixture.Create();int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        string source=Path.Combine(fixture.PdfRoot,"geometry.pdf"),export=Path.Combine(fixture.PdfRoot,"geometry-export.pdf");
        var sourceBytes=File.ReadAllBytes(source);var points=new List<object>();
        using(var pdf=new PdfDocument(source))
        {
            var pages=pdf.PageManifest();
            var marks=pages.Select(p=>new AnnotationWrite("geometry-"+(p.PageIndex+1),p.PageIndex,"region",new(Quad:[p.ToPdf(.2,.3),p.ToPdf(.45,.3),p.ToPdf(.2,.38),p.ToPdf(.45,.38)]),"几何回读","","#edc74c")).ToList();
            File.WriteAllBytes(export,pdf.ExportCanonical(marks,[]));
            using var reopened=new PdfDocument(export);
            var annotations=reopened.ReadCanonicalAnnotations();
            foreach(var page in pages)
            {
                var note=annotations.Single(n=>n.PageIndex==page.PageIndex&&n.Kind=="region");
                var point=note.Geometry!.Quad![0];
                var normalized=page.ToNormalized(point[0],point[1]);
                Check(note.Comment=="几何回读"&&Math.Abs(normalized[0]-.2)<.00003&&Math.Abs(normalized[1]-.3)<.00003,"PDF annotation coordinates survive rotation "+page.Rotate);
            }
        }
        // Use the same global gate as all production PDFium calls.
        lock(PdfDocument.Gate)
        {
            var pin=GCHandle.Alloc(sourceBytes,GCHandleType.Pinned);var doc=FPDF_LoadMemDocument64(pin.AddrOfPinnedObject(),(nuint)sourceBytes.Length,null);
            try
            {
                for(int page=0;page<4;page++)
                {
                    var handle=FPDF_LoadPage(doc,page);
                    try
                    {
                        FPDF_PageToDevice(handle,0,0,100000,100000,0,120,450,out int x,out int y);
                        FPDF_DeviceToPage(handle,0,0,100000,100000,0,x,y,out double px,out double py);
                        Check(Math.Abs(px-120)<.01&&Math.Abs(py-450)<.01,"PDFium default user-space transform reverses at rotation "+page*90);
                        points.Add(new{pageIndex=page,canonical=new[]{120d,450d},normalized=new[]{x/100000d,y/100000d},pdfiumSize=new[]{(double)FPDF_GetPageWidthF(handle),FPDF_GetPageHeightF(handle)}});
                    }
                    finally{FPDF_ClosePage(handle);}
                }
            }
            finally{FPDF_CloseDocument(doc);pin.Free();}
        }
        Check(sourceBytes.SequenceEqual(File.ReadAllBytes(source)),"Export preserves all source bytes");
        for(int i=0;i<4;i++)Check(RenderContentOnly(sourceBytes,i).SequenceEqual(RenderContentOnly(File.ReadAllBytes(export),i)),"Annotation-free content raster is unchanged on page "+(i+1));
        string target=Path.Combine(fixture.PdfRoot,"replace.pdf"),alias=Path.Combine(fixture.PdfRoot,"hardlink.pdf"),stage=Path.Combine(fixture.PdfRoot,"stage.pdf");
        File.Copy(source,target);Check(CreateHardLink(alias,target,IntPtr.Zero),"Independent fixture supports actual Windows hard links");
        File.Copy(export,stage);File.Replace(stage,target,null);
        Check(File.ReadAllBytes(alias).SequenceEqual(sourceBytes)&&File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(export)),"Atomic replace detaches the named hard link; aliases retain the old physical file");
        File.Copy(source,stage);bool sharingConflict=false;
        using(var held=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read))
        {try{File.Replace(stage,target,null);}catch(IOException){sharingConflict=true;}}
        Check(sharingConflict&&File.Exists(stage),"A reader denying delete sharing blocks replacement without consuming the staged file");
        File.Replace(stage,target,null);
        // Show why size/mtime alone cannot be the future save precondition.
        using(var pdf=new PdfDocument(target))
        {
            var time=File.GetLastWriteTimeUtc(target);var external=File.ReadAllBytes(target);
            int offset=System.Text.Encoding.ASCII.GetString(external).IndexOf("Unknown stamp",StringComparison.Ordinal);external[offset]=(byte)'X';
            File.WriteAllBytes(target,external);File.SetLastWriteTimeUtc(target,time);
            Check(new FileInfo(target).Length==pdf.FileSize&&File.GetLastWriteTimeUtc(target).Ticks==pdf.FileVersion&&!SHA256.HashData(external).SequenceEqual(SHA256.HashData(sourceBytes)),"Same size and timestamp can hide a genuine external content change");
        }
        using(var encrypted=new PdfDocument(Path.Combine(fixture.PdfRoot,"encrypted.pdf"),"leaf-test"))
            Check(encrypted.ReadOnly,"Encrypted input stays read-only under current PDF policy");
        fixture.Write("pdf-risk.json",new{checks,points,source,export,conclusions=new[]{"Normalized/default user space is reversible in PDFium; independent PDF.js check still required","Content-only raster is unchanged for these synthetic fixtures, not a general content-equivalence proof","Hardlink aliases require physical identity locking and an explicit replacement policy","Source hash/identity verification must replace size/mtime-only safety","Read-only/encrypted and sharing conflicts require explicit export/blocked states"}});
        Console.WriteLine("PDF risk evidence: "+Path.Combine(fixture.Root,"pdf-risk.json"));await Task.CompletedTask;
    }
    static byte[] RenderContentOnly(byte[] bytes,int number)
    {
        lock(PdfDocument.Gate)
        {
            var pinned=GCHandle.Alloc(bytes,GCHandleType.Pinned);var doc=FPDF_LoadMemDocument64(pinned.AddrOfPinnedObject(),(nuint)bytes.Length,null);
            try
            {
                var page=FPDF_LoadPage(doc,number);
                try
                {
                    var pixels=new byte[600*800*4];var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
                    try
                    {
                        var bitmap=FPDFBitmap_CreateEx(600,800,4,pin.AddrOfPinnedObject(),2400);
                        try{FPDFBitmap_FillRect(bitmap,0,0,600,800,0xffffffff);FPDF_RenderPageBitmap(bitmap,page,0,0,600,800,0,0);return SHA256.HashData(pixels);}
                        finally{FPDFBitmap_Destroy(bitmap);}
                    }
                    finally{pin.Free();}
                }
                finally{FPDF_ClosePage(page);}
            }
            finally{FPDF_CloseDocument(doc);pinned.Free();}
        }
    }
}
