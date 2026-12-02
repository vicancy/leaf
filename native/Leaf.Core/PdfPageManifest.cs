using PdfLexer;
using static Leaf.Core.PdfNative;

namespace Leaf.Core;

public sealed partial class PdfDocument
{
    PdfPageManifest[]? _manifest;
    public IReadOnlyList<PdfPageManifest> PageManifest()
    {
        lock(Gate)
        {
            ObjectDisposedException.ThrowIf(_doc==IntPtr.Zero,this);
            if(_manifest is not null)return _manifest;
            // Parse the real object graph (including indirect/compressed objects).
            // Rendering and annotation output remain PDFium's responsibility.
            using var metadata=PdfLexer.PdfDocument.Open(_source,new DocumentOptions());
            if(metadata.Pages.Count!=PageCount)throw new InvalidDataException("The PDF page tree is inconsistent.");
            var result=new PdfPageManifest[PageCount];
            for(int index=0;index<PageCount;index++)
            {
                var dictionary=metadata.Pages[index].NativeObject;
                IPdfObject? Inherited(string key)
                {
                    var node=dictionary;var seen=new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
                    for(int depth=0;depth<128;depth++)
                    {
                        if(!seen.Add(node))throw new InvalidDataException("Cyclic PDF page tree.");
                        if(node.TryGetValue(key,out var value)&&value.Resolve() is not PdfNull)return value.Resolve();
                        if(!node.TryGetValue("Parent",out var parent))return null;
                        node=parent.Resolve() as PdfDictionary??throw new InvalidDataException("Invalid PDF page parent.");
                    }
                    throw new InvalidDataException("PDF page tree is too deep.");
                }
                double[] Box(IPdfObject? value)
                {
                    if(value is not PdfArray array||array.Count!=4)throw new InvalidDataException("Missing or invalid PDF page box.");
                    var box=array.Select(v=>v.Resolve() is PdfNumber n?(double)n:double.NaN).ToArray();
                    if(box.Any(v=>!double.IsFinite(v))||box[0]>=box[2]||box[1]>=box[3])throw new InvalidDataException("Invalid PDF page box.");
                    return box;
                }
                var media=Box(Inherited("MediaBox"));var crop=Inherited("CropBox") is { } c?Box(c):[..media];
                double rotate=Inherited("Rotate") is PdfNumber r?(double)r:0;
                // UserUnit is a page entry, not an inheritable page-tree attribute.
                double unit=dictionary.TryGetValue("UserUnit",out var u)?u.Resolve() is PdfNumber n?(double)n:double.NaN:1;
                if(!double.IsFinite(unit)||unit<=0||unit>75000||!double.IsFinite(rotate)||rotate%90!=0)throw new InvalidDataException("Invalid PDF page units or rotation.");
                var page=LoadPage(index+1);
                try
                {
                    double[] At(int x,int y)
                    {if(FPDF_DeviceToPage(page,0,0,1000000,1000000,0,x,y,out var px,out var py)==0)throw new InvalidDataException("Unable to map PDF coordinates.");return [px,py];}
                    var origin=At(0,0);var right=At(1000000,0);var bottom=At(0,1000000);
                    double[] transform=[right[0]-origin[0],right[1]-origin[1],bottom[0]-origin[0],bottom[1]-origin[1],origin[0],origin[1]];
                    if(transform.Any(v=>!double.IsFinite(v))||Math.Abs(transform[0]*transform[3]-transform[1]*transform[2])<1e-8)throw new InvalidDataException("Invalid PDF coordinate transform.");
                    result[index]=new(index,media,crop,unit,(int)((rotate%360+360)%360),FPDF_GetPageWidthF(page)*unit,FPDF_GetPageHeightF(page)*unit,transform);
                }
                finally{FPDF_ClosePage(page);}
            }
            return _manifest=result;
        }
    }
}
