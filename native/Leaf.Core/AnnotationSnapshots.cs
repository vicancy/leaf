using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed record AnnotationSnapshot(CapturedRevision Source,IReadOnlyList<LibraryAnnotation> Notes,IReadOnlyList<PdfAnnotation> Bindings);
public sealed partial class Catalog
{
    public (CapturedRevision Source,IReadOnlyList<PdfPageManifest>? Pages,string? ReadOnlyReason) NotesReadingView(CapturedRevision source)
    {
        try{return (NotesDisplay(source),AnnotationPageManifest(source),null);}
        catch(Exception error) when(error is not (OutOfMemoryException or OperationCanceledException))
        {
            // Metadata/annotation parsing is an optional reading capability. Keep the
            // verified original readable, but never guess coordinates or enable edits.
            return (source,null,"Notes are read-only for this PDF: "+error.Message);
        }
    }
    public AnnotationSnapshot CaptureAnnotationSnapshot(string document)
    {
        lock(_revisionGate)
        {
            var source=FixedHead(document);EnsureAnnotations(source);
            lock(_gate)
            {
                var notes=Annotations(document);var bindings=new List<PdfAnnotation>();
                using var q=Command("SELECT page_index,index_hint,pdf_nm,fingerprint FROM pdf_annotation_bindings WHERE revision_id=$rev AND present=1",("$rev",source.Revision.RevisionId));using var r=q.ExecuteReader();
                while(r.Read())bindings.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetString(2),"bound",null,"","","",Convert.ToHexString((byte[])r.GetValue(3))));
                return new(source,notes,bindings);
            }
        }
    }
    public static byte[] GenerateAnnotationPdf(AnnotationSnapshot snapshot)
    {
        using var pdf=new PdfDocument(snapshot.Source.Bytes);
        return pdf.ExportCanonical(snapshot.Notes.Where(n=>!n.Deleted&&!n.NeedsReview&&n.Kind!="unsupported").Select(n=>new AnnotationWrite(n.Id,n.PageIndex,n.Kind,n.Geometry!,n.Comment,n.Excerpt,n.Color,n.Opacity)).ToArray(),snapshot.Bindings);
    }
    public CapturedRevision NotesDisplay(CapturedRevision source)
    {
        EnsureAnnotations(source);
        lock(_revisionGate)
        {
            // Bindings belong to the fixed revision even when the document head advances.
            var bindings=new List<PdfAnnotation>();
            lock(_gate)
            {
                using var q=Command("SELECT page_index,index_hint,pdf_nm,fingerprint FROM pdf_annotation_bindings WHERE revision_id=$rev AND present=1",("$rev",source.Revision.RevisionId));using var r=q.ExecuteReader();
                while(r.Read())bindings.Add(new(r.GetInt32(0),r.GetInt32(1),r.GetString(2),"bound",null,"","","",Convert.ToHexString((byte[])r.GetValue(3))));
            }
            if(bindings.Count==0)return source;
            using var pdf=new PdfDocument(source.Bytes);var bytes=pdf.ExportCanonical([],bindings);string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var display=source.Revision with{Sha256=hash,ByteLength=bytes.Length};StoreBytes(display,bytes);return new(display,bytes,source.SourceVersion);
        }
    }
    public IReadOnlyList<PdfPageManifest> AnnotationPageManifest(CapturedRevision source)
    {using var pdf=new PdfDocument(source.Bytes);return pdf.PageManifest();}
}
