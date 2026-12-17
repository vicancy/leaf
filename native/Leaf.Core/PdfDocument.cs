using System.Runtime.InteropServices;
using System.Text;
using static Leaf.Core.PdfNative;

namespace Leaf.Core;

public record Box(double X,double Y,double Width,double Height)
{
    public bool Contains(double x,double y)=>x>=X&&x<=X+Width&&y>=Y&&y<=Y+Height;
}
public record Glyph(int Index,string Text,Box Box);
public record OutlineEntry(string Title,int Page,int Depth);
public record PageImage(int Page,int Width,int Height,byte[] Pixels,List<Glyph> Glyphs);
public record RemovedNote(int Page,int Index);

public sealed class PdfPasswordRequiredException():Exception("This PDF requires the correct password.") { }

public sealed partial class PdfDocument:IDisposable
{
    // PDFium is not thread-safe. Serialize all engine calls, including calls
    // made from independent render/thumbnail workers and different documents.
    internal static readonly object Gate=new();
    static bool _initialized;
    readonly byte[] _source;
    GCHandle _pin;
    IntPtr _doc;
    public int PageCount {get;}
    public bool CanPrint {get;}
    public bool ReadOnly {get;}
    public string? ReadOnlyReason {get;}
    public long FileVersion {get;}
    public long FileSize {get;}
    public PdfDocument(string path,string? password=null):this(File.ReadAllBytes(path),path,password){}
    public PdfDocument(byte[] source,string path="",string? password=null)
    {
        _source=source;
        lock(Gate)
        {
            if(!_initialized){FPDF_InitLibrary();_initialized=true;}
            _pin=GCHandle.Alloc(_source,GCHandleType.Pinned);
            _doc=FPDF_LoadMemDocument64(_pin.AddrOfPinnedObject(),(nuint)_source.Length,password);
            if(_doc==IntPtr.Zero){_pin.Free();if(FPDF_GetLastError()==4)throw new PdfPasswordRequiredException();throw new InvalidDataException("Unable to open this PDF. It may be damaged or unsupported.");}
            PageCount=FPDF_GetPageCount(_doc);
            CanPrint=(FPDF_GetDocPermissions(_doc)&0x04)!=0;
            ReadOnlyReason=FPDF_GetSignatureCount(_doc)>0?"Digitally signed PDF":FPDF_GetSecurityHandlerRevision(_doc)>=0?"Encrypted PDF":null;
            ReadOnly=ReadOnlyReason is not null;
        }
        if(File.Exists(path)){var f=new FileInfo(path);FileVersion=f.LastWriteTimeUtc.Ticks;FileSize=f.Length;}
    }
    public List<(double Width,double Height)> PageSizes()
    {
        lock(Gate){ObjectDisposedException.ThrowIf(_doc==IntPtr.Zero,this);var sizes=new List<(double,double)>();for(int i=0;i<PageCount;i++){if(FPDF_GetPageSizeByIndexF(_doc,i,out var size)==0||size.Width<=0||size.Height<=0)throw new InvalidDataException("Invalid PDF page dimensions.");sizes.Add((size.Width,size.Height));}return sizes;}
    }
    IntPtr LoadPage(int number)
    {
        ObjectDisposedException.ThrowIf(_doc==IntPtr.Zero,this);
        if(number<1||number>PageCount)throw new ArgumentOutOfRangeException(nameof(number));
        var page=FPDF_LoadPage(_doc,number-1);if(page==IntPtr.Zero)throw new InvalidDataException("Unable to load the page.");return page;
    }
    public PageImage Render(int number,int width,bool includeAnnotations=true,bool includeDetails=true)
    {
        lock(Gate)
        {
            var page=LoadPage(number);try
            {
                width=Math.Clamp(width,100,2600);int height=Math.Clamp((int)Math.Round(width*FPDF_GetPageHeightF(page)/FPDF_GetPageWidthF(page)),1,12000);
                var pixels=new byte[checked(width*height*4)];var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
                try
                {
                    var bitmap=FPDFBitmap_CreateEx(width,height,4,pin.AddrOfPinnedObject(),width*4);
                    if(bitmap==IntPtr.Zero)throw new InvalidOperationException("Unable to allocate the page image.");
                    try{FPDFBitmap_FillRect(bitmap,0,0,width,height,0xffffffff);FPDF_RenderPageBitmap(bitmap,page,0,0,width,height,0,(includeAnnotations?1:0)|2);}
                    finally{FPDFBitmap_Destroy(bitmap);}
                }
                finally{pin.Free();}
                return new(number,width,height,pixels,includeDetails?ReadGlyphs(page):[]);
            }
            finally{FPDF_ClosePage(page);}
        }
    }
    public List<Glyph> Text(int number)
    {lock(Gate){var page=LoadPage(number);try{return ReadGlyphs(page);}finally{FPDF_ClosePage(page);}}}
    static List<Glyph> ReadGlyphs(IntPtr page)
    {
        var text=FPDFText_LoadPage(page);var result=new List<Glyph>();if(text==IntPtr.Zero)return result;
        try{for(int i=0,count=FPDFText_CountChars(text);i<count;i++)
        {
            uint c=FPDFText_GetUnicode(text,i);if(c==0||c>0x10ffff||c is >=0xd800 and <=0xdfff)continue;
            if(FPDFText_GetCharBox(text,i,out double l,out double r,out double b,out double t)==0)continue;
            result.Add(new(i,char.ConvertFromUtf32((int)c),ToBox(page,l,t,r,b)));
        }}finally{FPDFText_ClosePage(text);}return result;
    }
    static Box ToBox(IntPtr page,double l,double t,double r,double b)
    {
        FPDF_PageToDevice(page,0,0,100000,100000,0,l,t,out int x1,out int y1);
        FPDF_PageToDevice(page,0,0,100000,100000,0,r,b,out int x2,out int y2);
        return new(Math.Min(x1,x2)/100000d,Math.Min(y1,y2)/100000d,Math.Abs(x2-x1)/100000d,Math.Abs(y2-y1)/100000d);
    }
    static Point ToPoint(IntPtr page,double x,double y)
    {FPDF_DeviceToPage(page,0,0,100000,100000,0,(int)Math.Round(x*100000),(int)Math.Round(y*100000),out var px,out var py);return new((float)px,(float)py);}
    static string ReadString(Func<IntPtr,uint,uint> read)
    {
        uint size=read(IntPtr.Zero,0);if(size<=2||size>8*1024*1024)return "";
        var ptr=Marshal.AllocHGlobal((int)size);try{read(ptr,size);return Marshal.PtrToStringUni(ptr)??"";}finally{Marshal.FreeHGlobal(ptr);}
    }
    public List<OutlineEntry> Outline()
    {
        lock(Gate){var result=new List<OutlineEntry>();var seen=new HashSet<IntPtr>();
            void Walk(IntPtr parent,int depth){if(depth>24)return;for(var b=FPDFBookmark_GetFirstChild(_doc,parent);b!=IntPtr.Zero&&result.Count<4000;b=FPDFBookmark_GetNextSibling(_doc,b))
            {if(!seen.Add(b))break;var dest=FPDFBookmark_GetDest(_doc,b);int page=dest==IntPtr.Zero?-1:FPDFDest_GetDestPageIndex(_doc,dest);var title=ReadString((p,n)=>FPDFBookmark_GetTitle(b,p,n));if(page>=0)result.Add(new(title,page+1,depth));Walk(b,depth+1);}}
            Walk(IntPtr.Zero,0);return result;
        }
    }
    void RemoveAnnotations(IReadOnlyList<RemovedNote> removed)
    {
        foreach(var group in removed.GroupBy(r=>r.Page))
        {var page=LoadPage(group.Key);try{foreach(var r in group.OrderByDescending(r=>r.Index))if(FPDFPage_RemoveAnnot(page,r.Index)==0)throw new InvalidOperationException("Unable to remove the annotation.");}finally{FPDF_ClosePage(page);}}
    }
    static void Check(int result){if(result==0)throw new InvalidOperationException("Unable to complete the annotation operation.");}
    public void Dispose(){lock(Gate){if(_doc!=IntPtr.Zero){FPDF_CloseDocument(_doc);_doc=IntPtr.Zero;}if(_pin.IsAllocated)_pin.Free();}GC.SuppressFinalize(this);}
}
