using System.Runtime.InteropServices;
using System.Text;
using static Leaf.Core.PdfNative;

namespace Leaf.Core;

public record Box(double X,double Y,double Width,double Height)
{
    public bool Contains(double x,double y)=>x>=X&&x<=X+Width&&y>=Y&&y<=Y+Height;
}
public record Glyph(int Index,string Text,Box Box);
public record ExistingNote(int Page,int Index,int Kind,string Text,Box Box,string Color="#e3b552",string? Excerpt=null,bool Region=false);
public record OutlineEntry(string Title,int Page,int Depth);
public record PageImage(int Page,int Width,int Height,byte[] Pixels,List<Glyph> Glyphs,List<ExistingNote> Notes);
public record Mark(string Id,int Page,int Kind,string Color,double Width,List<Box> Boxes,List<(double X,double Y)> Points,string Text,string? Excerpt=null,bool Region=false);
public record RemovedNote(int Page,int Index);
public record EditedNote(int Page,int Index,string Comment);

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
    public bool ReadOnly {get;}
    public string? ReadOnlyReason {get;}
    public string FilePath {get;}
    public long FileVersion {get;private set;}
    public long FileSize {get;private set;}
    public PdfDocument(string path,string? password=null):this(File.ReadAllBytes(path),path,password){}
    public PdfDocument(byte[] source,string path="",string? password=null)
    {
        FilePath=path;_source=source;
        lock(Gate)
        {
            if(!_initialized){FPDF_InitLibrary();_initialized=true;}
            _pin=GCHandle.Alloc(_source,GCHandleType.Pinned);
            _doc=FPDF_LoadMemDocument64(_pin.AddrOfPinnedObject(),(nuint)_source.Length,password);
            if(_doc==IntPtr.Zero){_pin.Free();if(FPDF_GetLastError()==4)throw new PdfPasswordRequiredException();throw new InvalidDataException("Unable to open this PDF. It may be damaged or unsupported.");}
            PageCount=FPDF_GetPageCount(_doc);
            ReadOnlyReason=FPDF_GetSignatureCount(_doc)>0?"Digitally signed PDF":FPDF_GetSecurityHandlerRevision(_doc)>=0?"Encrypted PDF":null;
            ReadOnly=ReadOnlyReason is not null;
        }
        if(File.Exists(path)){var f=new FileInfo(path);FileVersion=f.LastWriteTimeUtc.Ticks;FileSize=f.Length;}
    }
    public (double Width,double Height) PageSize(int number)
    {
        lock(Gate){var page=LoadPage(number);try{return(FPDF_GetPageWidthF(page),FPDF_GetPageHeightF(page));}finally{FPDF_ClosePage(page);}}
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
    public PageImage Render(int number,int width,IReadOnlyList<RemovedNote>? removed=null,bool includeAnnotations=true,bool includeDetails=true)
    {
        lock(Gate)
        {
            if(removed?.Any(r=>r.Page==number)==true)
            {
                using var copy=new PdfDocument(_source);
                copy.RemoveAnnotations(removed);
                var rendered=copy.Render(number,width,includeAnnotations:includeAnnotations,includeDetails:includeDetails);
                // Keep original annotation indices for stable undo/delete semantics.
                return includeDetails?rendered with{Notes=ReadNotes(number).Where(n=>!removed.Contains(new(n.Page,n.Index))).ToList()}:rendered;
            }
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
                return new(number,width,height,pixels,includeDetails?ReadGlyphs(page):[],includeDetails?ReadNotes(page,number):[]);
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
    public List<ExistingNote> ReadNotes(int number)
    {lock(Gate){var page=LoadPage(number);try{return ReadNotes(page,number);}finally{FPDF_ClosePage(page);}}}
    static List<ExistingNote> ReadNotes(IntPtr page,int number)
    {
        var result=new List<ExistingNote>();
        for(int i=0;i<FPDFPage_GetAnnotCount(page);i++)
        {
            var annot=FPDFPage_GetAnnot(page,i);if(annot==IntPtr.Zero)continue;
            try{var kind=FPDFAnnot_GetSubtype(annot);if(kind is not(1 or 3 or 4 or 9 or 10 or 11 or 12 or 15))continue;
                FPDFAnnot_GetRect(annot,out var r);var value=ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,"Contents",p,n));
                var excerpt=ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,"LeafExcerpt",p,n));
                if(excerpt.Length>0)value=ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,"LeafComment",p,n));
                var color=FPDFAnnot_GetColor(annot,0,out var red,out var green,out var blue,out _)!=0?$"#{red:x2}{green:x2}{blue:x2}":"#e3b552";
                var region=ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,"LeafRegion",p,n))=="true";
                result.Add(new(number,i,kind,value,ToBox(page,r.Left,r.Top,r.Right,r.Bottom),color,excerpt.Length>0?excerpt:null,region));
            }finally{FPDFPage_CloseAnnot(annot);}
        }return result;
    }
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
    public byte[] Export(IReadOnlyList<Mark> marks,IReadOnlyList<RemovedNote> removed,IReadOnlyList<EditedNote>? edited=null)
    {
        if(ReadOnly)throw new InvalidOperationException("This PDF is read-only.");
        lock(Gate)
        {
            using var output=new PdfDocument(_source);output.EditAnnotations(edited??[]);output.RemoveAnnotations(removed);
            foreach(var mark in marks)output.AddAnnotation(mark);
            using var stream=new MemoryStream();Exception? writeError=null;
            WriteCallback callback=(_,pointer,length)=>{try{var buffer=new byte[length];Marshal.Copy(pointer,buffer,0,(int)length);stream.Write(buffer);return 1;}catch(Exception e){writeError=e;return 0;}};
            var writer=new Writer{Version=1,WriteBlock=Marshal.GetFunctionPointerForDelegate(callback)};
            var result=FPDF_SaveAsCopy(output._doc,ref writer,2);GC.KeepAlive(callback);
            if(result==0||writeError is not null)throw new IOException("Unable to save the PDF.",writeError);
            return stream.ToArray();
        }
    }
    void RemoveAnnotations(IReadOnlyList<RemovedNote> removed)
    {
        foreach(var group in removed.GroupBy(r=>r.Page))
        {var page=LoadPage(group.Key);try{foreach(var r in group.OrderByDescending(r=>r.Index))if(FPDFPage_RemoveAnnot(page,r.Index)==0)throw new InvalidOperationException("Unable to remove the annotation.");}finally{FPDF_ClosePage(page);}}
    }
    void EditAnnotations(IReadOnlyList<EditedNote> edited)
    {
        foreach(var edit in edited)
        {
            var page=LoadPage(edit.Page);try
            {
                var annot=FPDFPage_GetAnnot(page,edit.Index);
                if(annot==IntPtr.Zero)throw new InvalidOperationException("The original annotation could not be found.");
                try
                {
                    if(FPDFAnnot_GetSubtype(annot)==3)throw new InvalidOperationException("This PDF text annotation is read-only.");
                    Check(FPDFAnnot_SetStringValue(annot,"Contents",edit.Comment));
                    if(ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,"LeafExcerpt",p,n)).Length>0)
                        Check(FPDFAnnot_SetStringValue(annot,"LeafComment",edit.Comment));
                }finally{FPDFPage_CloseAnnot(annot);}
            }finally{FPDF_ClosePage(page);}
        }
    }
    void AddAnnotation(Mark mark)
    {
        var page=LoadPage(mark.Page);var annot=FPDFPage_CreateAnnot(page,mark.Kind);
        if(annot==IntPtr.Zero){FPDF_ClosePage(page);throw new InvalidOperationException("This annotation type is not supported.");}
        try
        {
            var color=mark.Color.TrimStart('#');uint r=Convert.ToUInt32(color[..2],16),g=Convert.ToUInt32(color[2..4],16),b=Convert.ToUInt32(color[4..6],16);
            var points=new List<Point>();
            foreach(var box in mark.Boxes){points.Add(ToPoint(page,box.X,box.Y));points.Add(ToPoint(page,box.X+box.Width,box.Y+box.Height));}
            points.AddRange(mark.Points.Select(p=>ToPoint(page,p.X,p.Y)));
            if(points.Count==0)throw new InvalidDataException("The annotation has no position.");
            var rect=new Rect{Left=points.Min(p=>p.X)-2,Right=points.Max(p=>p.X)+2,Bottom=points.Min(p=>p.Y)-2,Top=points.Max(p=>p.Y)+2};
            Check(FPDFAnnot_SetRect(annot,ref rect));Check(FPDFAnnot_SetFlags(annot,4));
            Check(FPDFAnnot_SetStringValue(annot,"Contents",mark.Text));Check(FPDFAnnot_SetStringValue(annot,"T","Leaf"));Check(FPDFAnnot_SetStringValue(annot,"NM",mark.Id));
            if(!string.IsNullOrEmpty(mark.Excerpt)){Check(FPDFAnnot_SetStringValue(annot,"LeafExcerpt",mark.Excerpt));Check(FPDFAnnot_SetStringValue(annot,"LeafComment",mark.Text));}
            if(mark.Region)Check(FPDFAnnot_SetStringValue(annot,"LeafRegion","true"));
            Check(FPDFAnnot_SetColor(annot,0,r,g,b,mark.Kind==9?90u:255u));
            if(mark.Kind is 9 or 10)
                foreach(var box in mark.Boxes){var tl=ToPoint(page,box.X,box.Y);var tr=ToPoint(page,box.X+box.Width,box.Y);var bl=ToPoint(page,box.X,box.Y+box.Height);var br=ToPoint(page,box.X+box.Width,box.Y+box.Height);var quad=new Quad{X1=tl.X,Y1=tl.Y,X2=tr.X,Y2=tr.Y,X3=bl.X,Y3=bl.Y,X4=br.X,Y4=br.Y};Check(FPDFAnnot_AppendAttachmentPoints(annot,ref quad));}
            if(mark.Kind==15){var stroke=mark.Points.Select(p=>ToPoint(page,p.X,p.Y)).ToArray();if(stroke.Length==1)stroke=[stroke[0],new(stroke[0].X+.1f,stroke[0].Y+.1f)];if(FPDFAnnot_AddInkStroke(annot,stroke,(nuint)stroke.Length)<0)throw new InvalidOperationException("Unable to save the ink stroke.");Check(FPDFAnnot_SetBorder(annot,0,0,(float)mark.Width));}
        }
        finally{FPDFPage_CloseAnnot(annot);FPDF_ClosePage(page);}
    }
    static void Check(int result){if(result==0)throw new InvalidOperationException("Unable to complete the annotation operation.");}
    public async Task SaveAsync(string target,IReadOnlyList<Mark> marks,IReadOnlyList<RemovedNote> removed,bool overwriteOriginal,IReadOnlyList<EditedNote>? edited=null)
    {
        if(overwriteOriginal){var info=new FileInfo(target);if(!info.Exists||info.LastWriteTimeUtc.Ticks!=FileVersion||info.Length!=FileSize)throw new IOException("The original file changed in another app. Save a copy or reopen the latest version.");}
        var bytes=await Task.Run(()=>Export(marks,removed,edited));
        var temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!,".leaf-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp,bytes);
            if(overwriteOriginal){var latest=new FileInfo(target);if(latest.LastWriteTimeUtc.Ticks!=FileVersion||latest.Length!=FileSize)throw new IOException("The original file changed during saving. Save a copy instead.");}
            if(File.Exists(target))File.Replace(temp,target,null);else File.Move(temp,target);
            if(overwriteOriginal){var info=new FileInfo(target);FileVersion=info.LastWriteTimeUtc.Ticks;FileSize=info.Length;}
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Dispose(){lock(Gate){if(_doc!=IntPtr.Zero){FPDF_CloseDocument(_doc);_doc=IntPtr.Zero;}if(_pin.IsAllocated)_pin.Free();}GC.SuppressFinalize(this);}
}
