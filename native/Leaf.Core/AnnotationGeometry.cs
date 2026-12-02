using System.Text;
using System.Text.Json;

namespace Leaf.Core;

// Coordinates are unrotated PDF default user space, never normalized or rebased.
public sealed record AnnotationGeometry(double[][][]? Quads=null,double[][]? Quad=null,double[]? Point=null,double[][][]? Paths=null,double Width=2)
{
    public void Validate(string kind)
    {
        if(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(this))>131072)throw new ArgumentException("Annotation geometry exceeds 128 KiB.");
        bool P(double[]? p)=>p is {Length:2}&&p.All(v=>double.IsFinite(v)&&Math.Abs(v)<=1e9);
        bool Q(double[][]? q)
        {
            if(q is not {Length:4}||!q.All(P))return false;
            var edge=new[]{Cross(q[0],q[1],q[3]),Cross(q[1],q[3],q[2]),Cross(q[3],q[2],q[0]),Cross(q[2],q[0],q[1])};
            return edge.All(v=>v>1e-8)||edge.All(v=>v< -1e-8);
        }
        int fields=(Quads is null?0:1)+(Quad is null?0:1)+(Point is null?0:1)+(Paths is null?0:1);
        bool valid=fields==1&&kind switch
        {
            "highlight" or "underline"=>Quads is {Length:>0}&&Quads.All(Q),
            "region"=>Q(Quad),"note"=>P(Point),
            "ink"=>Paths is {Length:>0}&&Paths.All(path=>path.Length>=2&&path.All(P))&&double.IsFinite(Width)&&Width>0&&Width<=1000,
            _=>false
        };
        if(!valid)throw new ArgumentException("Invalid geometry for annotation kind.");
    }
    static double Cross(double[] a,double[] b,double[] c)=>(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
    public IEnumerable<double[]> Coordinates()=>Quads?.SelectMany(q=>q)??Quad??(Point is null?Paths?.SelectMany(p=>p)??[]:[Point]);
    public static void ValidateText(string text)
    {try{Catalog.BookmarkText(text,8000);}catch(Leaf.Shared.ProtocolException e){throw new ArgumentException(e.Message);}}
}

public sealed record AnnotationAnchor(string DocumentId,string RevisionId,int PageIndex,int GeometryVersion=1);
public sealed record PdfPageManifest(int PageIndex,double[] MediaBox,double[] CropBox,double UserUnit,int Rotate,double Width,double Height,double[] NormalizedToPdf)
{
    public double[] ToPdf(double x,double y)=>[NormalizedToPdf[0]*x+NormalizedToPdf[2]*y+NormalizedToPdf[4],NormalizedToPdf[1]*x+NormalizedToPdf[3]*y+NormalizedToPdf[5]];
    public double[] ToNormalized(double x,double y)
    {
        var m=NormalizedToPdf;double det=m[0]*m[3]-m[1]*m[2];
        return [(m[3]*(x-m[4])-m[2]*(y-m[5]))/det,(-m[1]*(x-m[4])+m[0]*(y-m[5]))/det];
    }
}

public static class LegacyAnnotationGeometry
{
    public static AnnotationGeometry Convert(WebMark mark,PdfPageManifest page,bool normalized,bool sourceVerified)
    {
        if(!sourceVerified||mark.Page!=page.PageIndex+1)throw new InvalidDataException("The draft's source revision and viewport must be verified before conversion.");
        double[] Point(double[] p)
        {if(p.Length!=2||p.Any(v=>!double.IsFinite(v)))throw new InvalidDataException("Invalid legacy point.");return normalized?page.ToPdf(p[0],p[1]):[..p];}
        var kind=mark.Region?"region":mark.Type;
        AnnotationGeometry value=kind switch
        {
            "highlight" or "underline"=>new(Quads:mark.Quads?.Select(q=>q.Select(Point).ToArray()).ToArray()),
            "region" when mark.Quads is {Length:1}=>new(Quad:mark.Quads[0].Select(Point).ToArray()),
            "note"=>new(Point:Point(mark.Point??[])),
            "ink"=>new(Paths:[(mark.Points??[]).Select(Point).ToArray()],Width:mark.Width),
            _=>throw new InvalidDataException("Unsupported legacy annotation geometry.")
        };
        value.Validate(kind);return value;
    }
}
