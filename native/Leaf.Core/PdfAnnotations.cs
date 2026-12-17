using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using static Leaf.Core.PdfNative;

namespace Leaf.Core;

public sealed record PdfAnnotation(int PageIndex,int IndexHint,string Nm,string Kind,AnnotationGeometry? Geometry,string Comment,string Excerpt,string Color,string Fingerprint,double Opacity=1,int Subtype=0);
public sealed record AnnotationWrite(string Id,int PageIndex,string Kind,AnnotationGeometry Geometry,string Comment,string Excerpt,string Color,double Opacity=-1);

public sealed partial class PdfDocument
{
    public IReadOnlyList<PdfAnnotation> ReadCanonicalAnnotations()
    {
        lock(Gate)
        {
            var result=new List<PdfAnnotation>();
            for(int number=1;number<=PageCount;number++)
            {
                var page=LoadPage(number);
                try
                {
                    for(int index=0;index<FPDFPage_GetAnnotCount(page);index++)
                    {
                        var annot=FPDFPage_GetAnnot(page,index);if(annot==IntPtr.Zero)throw new InvalidDataException("Unreadable PDF annotation.");
                        try
                        {
                            string Text(string key)=>ReadString((p,n)=>FPDFAnnot_GetStringValue(annot,key,p,n));
                            int subtype=FPDFAnnot_GetSubtype(annot);Check(FPDFAnnot_GetRect(annot,out var rect));
                            string kind=subtype switch{9=>Text("LeafRegion")=="true"?"region":"highlight",10=>"underline",1=>"note",15=>"ink",_=>"unsupported"};
                            double[][][] Quads()
                            {
                                var count=FPDFAnnot_CountAttachmentPoints(annot);if(count>8192)throw new InvalidDataException("Too many PDF annotation quads.");
                                return Enumerable.Range(0,(int)count).Select(i=>{Check(FPDFAnnot_GetAttachmentPoints(annot,(nuint)i,out var q));return new double[][]{[q.X1,q.Y1],[q.X2,q.Y2],[q.X3,q.Y3],[q.X4,q.Y4]};}).ToArray();
                            }
                            double[][][] Paths()
                            {
                                var count=FPDFAnnot_GetInkListCount(annot);if(count>8192)throw new InvalidDataException("Too many PDF ink paths.");
                                int total=0;return Enumerable.Range(0,(int)count).Select(i=>
                                {
                                    var length=FPDFAnnot_GetInkListPath(annot,(nuint)i,null,0);if(length>8192||(total+=(int)length)>8192)throw new InvalidDataException("Too many PDF ink points.");
                                    var points=new Point[length];if(FPDFAnnot_GetInkListPath(annot,(nuint)i,points,length)!=length)throw new InvalidDataException("Unreadable ink path.");
                                    return points.Select(p=>new double[]{p.X,p.Y}).ToArray();
                                }).ToArray();
                            }
                            AnnotationGeometry? geometry=kind switch
                            {
                                "highlight" or "underline"=>new(Quads:Quads()),
                                "region"=>Quads() is {Length:1} q?new(Quad:q[0]):null,
                                "note"=>new(Point:[rect.Left,rect.Top]),
                                "ink"=>new(Paths:Paths(),Width:FPDFAnnot_GetBorder(annot,out _,out _,out float width)!=0?width:2),_=>null
                            };
                            if(geometry is not null){try{geometry.Validate(kind);}catch(ArgumentException){geometry=null;kind="unsupported";}}
                            if(geometry is null)kind="unsupported";
                            string nm=Text("NM"),contents=Text("Contents"),excerpt=Text("LeafExcerpt"),comment=excerpt.Length>0?Text("LeafComment"):contents;
                            var color=FPDFAnnot_GetColor(annot,0,out uint r,out uint g,out uint b,out uint a)!=0?$"#{r:x2}{g:x2}{b:x2}":"#e3b552";
                            var fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{subtype,nm,geometry,contents,excerpt,comment,color,a,rect=new[]{rect.Left,rect.Bottom,rect.Right,rect.Top}})));
                            result.Add(new(number-1,index,nm,kind,geometry,comment,excerpt,color,fingerprint,a/255d,subtype));
                        }
                        finally{FPDFPage_CloseAnnot(annot);}
                    }
                }
                finally{FPDF_ClosePage(page);}
            }
            return result;
        }
    }

    // The caller supplies bindings for this exact immutable source revision. Index is
    // merely a hint; a fingerprint is always required and ambiguity is a conflict.
    public byte[] ExportCanonical(IReadOnlyList<AnnotationWrite> notes,IReadOnlyList<PdfAnnotation> replace)
    {
        lock(Gate)
        {
            if(ReadOnly)throw new InvalidOperationException(ReadOnlyReason+" cannot be modified.");
            if(notes.Count>10000||notes.Select(n=>n.Id).Distinct(StringComparer.Ordinal).Count()!=notes.Count)throw new ArgumentException("Invalid annotation snapshot.");
            // Validate against the exact bytes we will edit. Rendering may generate
            // in-memory annotation appearances and change the live document's fingerprint.
            using var output=new PdfDocument(_source);
            var originals=output.ReadCanonicalAnnotations();var removals=new HashSet<RemovedNote>();
            foreach(var binding in replace)
            {
                var candidates=originals.Where(a=>a.PageIndex==binding.PageIndex&&a.Fingerprint==binding.Fingerprint&&a.Nm==binding.Nm).ToArray();
                if(candidates.Length!=1||candidates[0].Kind=="unsupported"||!removals.Add(new(binding.PageIndex+1,candidates[0].IndexHint)))throw new InvalidDataException("The original PDF annotation is missing or ambiguous.");
            }
            if(originals.Any(a=>!removals.Contains(new(a.PageIndex+1,a.IndexHint))&&notes.Any(n=>n.Id==a.Nm)))throw new InvalidDataException("An annotation name already belongs to another PDF object.");
            output.RemoveAnnotations(removals.ToArray());
            foreach(var note in notes)output.AddCanonicalAnnotation(note);
            return output.SerializePdf();
        }
    }
    byte[] SerializePdf()
    {
        using var stream=new MemoryStream();Exception? writeError=null;
        WriteCallback callback=(_,pointer,length)=>{try{var buffer=new byte[length];Marshal.Copy(pointer,buffer,0,(int)length);stream.Write(buffer);return 1;}catch(Exception e){writeError=e;return 0;}};
        var writer=new Writer{Version=1,WriteBlock=Marshal.GetFunctionPointerForDelegate(callback)};
        int result=FPDF_SaveAsCopy(_doc,ref writer,2);GC.KeepAlive(callback);
        if(result==0||writeError is not null)throw new IOException("Unable to save the PDF.",writeError);
        return stream.ToArray();
    }
    void AddCanonicalAnnotation(AnnotationWrite note)
    {
        note.Geometry.Validate(note.Kind);AnnotationGeometry.ValidateText(note.Comment);AnnotationGeometry.ValidateText(note.Excerpt);
        if(string.IsNullOrWhiteSpace(note.Id)||note.Id.Length>200||!System.Text.RegularExpressions.Regex.IsMatch(note.Color,"^#[0-9a-fA-F]{6}$"))throw new ArgumentException("Invalid annotation identity or color.");
        int subtype=note.Kind switch{"highlight" or "region"=>9,"underline"=>10,"note"=>1,"ink"=>15,_=>throw new ArgumentException("Unsupported annotation type.")};
        var page=LoadPage(note.PageIndex+1);var annot=FPDFPage_CreateAnnot(page,subtype);
        if(annot==IntPtr.Zero){FPDF_ClosePage(page);throw new InvalidOperationException("Unable to create PDF annotation.");}
        try
        {
            var coordinates=note.Geometry.Coordinates().ToArray();
            // A text-note icon uses its top-left point as anchor. Quad order is
            // top-left, top-right, bottom-left, bottom-right in reading direction.
            var rect=new Rect{Left=(float)coordinates.Min(p=>p[0]),Right=(float)coordinates.Max(p=>p[0]),Bottom=(float)coordinates.Min(p=>p[1]),Top=(float)coordinates.Max(p=>p[1])};
            if(note.Kind=="note"){rect.Right+=20;rect.Bottom-=20;}
            if(note.Kind=="ink"){float pad=(float)note.Geometry.Width;rect.Left-=pad;rect.Right+=pad;rect.Bottom-=pad;rect.Top+=pad;}
            Check(FPDFAnnot_SetRect(annot,ref rect));Check(FPDFAnnot_SetFlags(annot,4));
            Check(FPDFAnnot_SetStringValue(annot,"NM",note.Id));Check(FPDFAnnot_SetStringValue(annot,"T","Leaf"));Check(FPDFAnnot_SetStringValue(annot,"Contents",note.Comment));
            Check(FPDFAnnot_SetStringValue(annot,"LeafExcerpt",note.Excerpt));Check(FPDFAnnot_SetStringValue(annot,"LeafComment",note.Comment));
            if(note.Kind=="region")Check(FPDFAnnot_SetStringValue(annot,"LeafRegion","true"));
            double opacity=note.Opacity<0?(subtype==9?90/255d:1):note.Opacity;if(!double.IsFinite(opacity)||opacity<0||opacity>1)throw new ArgumentException("Invalid opacity.");
            var color=note.Color;Check(FPDFAnnot_SetColor(annot,0,Convert.ToUInt32(color[1..3],16),Convert.ToUInt32(color[3..5],16),Convert.ToUInt32(color[5..7],16),(uint)Math.Round(opacity*255)));
            foreach(var points in note.Geometry.Quads??(note.Geometry.Quad is { } q?[q]:[]))
            {
                var quad=new Quad{X1=(float)points[0][0],Y1=(float)points[0][1],X2=(float)points[1][0],Y2=(float)points[1][1],X3=(float)points[2][0],Y3=(float)points[2][1],X4=(float)points[3][0],Y4=(float)points[3][1]};
                Check(FPDFAnnot_AppendAttachmentPoints(annot,ref quad));
            }
            foreach(var path in note.Geometry.Paths??[])
                if(FPDFAnnot_AddInkStroke(annot,path.Select(p=>new Point((float)p[0],(float)p[1])).ToArray(),(nuint)path.Length)<0)throw new IOException("Unable to write PDF ink.");
            if(note.Kind=="ink")Check(FPDFAnnot_SetBorder(annot,0,0,(float)note.Geometry.Width));
        }
        finally{FPDFPage_CloseAnnot(annot);FPDF_ClosePage(page);}
    }
}
