using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed record LibraryAnnotation(string Id,string DocumentId,string AnchorRevisionId,int PageIndex,string Kind,string Comment,string Excerpt,string Color,AnnotationGeometry? Geometry,long Version,bool Deleted,bool NeedsReview,double Opacity=1,long Created=0,long Updated=0);

public sealed partial class Catalog
{
    public bool NotesEnabled {get;private set;}
    internal void CreateNotesSchema()
    {
        lock(_gate)
        {
            if(NotesEnabled)return;if(!Unified)throw new InvalidOperationException("Migrate library metadata before Notes.");
            using var tx=_db.BeginTransaction();using var resource=new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream("Leaf.Core.NotesSchema.sql")!);Execute(resource.ReadToEnd());
            Execute("CREATE TABLE note_revision_imports(revision_id TEXT PRIMARY KEY REFERENCES document_revisions(id),manifest_json TEXT NOT NULL);CREATE TABLE note_import_map(namespace TEXT NOT NULL,legacy_id TEXT NOT NULL,annotation_id TEXT NOT NULL REFERENCES annotations(id),PRIMARY KEY(namespace,legacy_id));PRAGMA user_version=8");
            tx.Commit();NotesEnabled=true;CreateCopySchema();
        }
    }
    public void EnsureAnnotations(CapturedRevision source)
    {
        if(!NotesEnabled)return;
        lock(_gate)if(Scalar("SELECT revision_id FROM note_revision_imports WHERE revision_id=$id",("$id",source.Revision.RevisionId)) is not null)return;
        using var pdf=new PdfDocument(source.Bytes);var manifest=pdf.PageManifest();var annotations=pdf.ReadCanonicalAnnotations();
        if(annotations.Count>10000)throw new ProtocolException(ErrorCode.ResourceLimit,"This PDF contains too many annotations.");
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            if(Scalar("SELECT revision_id FROM note_revision_imports WHERE revision_id=$id",("$id",source.Revision.RevisionId)) is not null)return;
            foreach(var item in annotations)
            {
                // Links and empty popup containers are PDF navigation/UI objects,
                // not reading notes. They stay untouched in the original PDF.
                if(item.Subtype==2||item.Subtype==16&&item.Comment.Length==0)continue;
                string id=NewId();bool ambiguous=item.Nm.Length>0&&annotations.Count(a=>a.Nm==item.Nm)>1;
                bool valid=!ambiguous&&item.Kind!="unsupported";
                try{BookmarkText(item.Comment,8000);BookmarkText(item.Excerpt,8000);}catch(ProtocolException){valid=false;}
                // Unsupported source objects are left in the PDF; retain their full raw
                // metadata separately instead of truncating content to fit editable fields.
                if(!valid){RegisterMigrationSource("notes-pdf:"+source.Revision.RevisionId,"{}");Execute("INSERT OR IGNORE INTO migration_items VALUES($ns,$id,$doc,NULL,'unresolved',$reason,$raw)",("$ns","notes-pdf:"+source.Revision.RevisionId),("$id",id),("$doc",source.Revision.DocumentId),("$reason",ambiguous?"Duplicate PDF annotation name. Original objects remain read-only.":"Unsupported PDF annotation retained unchanged."),("$raw",JsonSerializer.Serialize(item,Wire.Json)));Execute("INSERT INTO annotations(id,document_id,anchor_revision_id,page_index,kind,comment,geometry_json,created_at,updated_at) VALUES($id,$doc,$rev,$page,'unsupported',$comment,NULL,$now,$now)",("$id",id),("$doc",source.Revision.DocumentId),("$rev",source.Revision.RevisionId),("$page",item.PageIndex),("$comment","Read-only PDF object. Original content is retained in the PDF and import report."),("$now",Now));continue;}
                InsertAnnotation(id,source.Revision.DocumentId,source.Revision.RevisionId,item.PageIndex,item.Kind,item.Comment,item.Excerpt,item.Color,item.Geometry!);
                Execute("UPDATE annotations SET opacity=$opacity WHERE id=$id",("$opacity",item.Opacity),("$id",id));
                BindAnnotation(source.Revision.DocumentId,source.Revision.RevisionId,id,1,item);
            }
            Execute("INSERT INTO note_revision_imports VALUES($id,$json)",("$id",source.Revision.RevisionId),("$json",JsonSerializer.Serialize(manifest,Wire.Json)));tx.Commit();
        }
    }
    void InsertAnnotation(string id,string document,string revision,int page,string kind,string comment,string excerpt,string color,AnnotationGeometry geometry)
    {
        Execute("INSERT INTO annotations(id,document_id,anchor_revision_id,page_index,kind,comment,excerpt,color_rgb,geometry_json,created_at,updated_at) VALUES($id,$doc,$rev,$page,$kind,$comment,$excerpt,$color,$geometry,$now,$now)",("$id",id),("$doc",document),("$rev",revision),("$page",page),("$kind",kind),("$comment",comment),("$excerpt",excerpt),("$color",Convert.ToInt32(color[1..],16)),("$geometry",JsonSerializer.Serialize(geometry,Wire.Json)),("$now",Now));
        if(kind is "highlight" or "region")Execute("UPDATE annotations SET opacity=$opacity WHERE id=$id",("$opacity",90/255d),("$id",id));
    }
    void BindAnnotation(string document,string revision,string id,long version,PdfAnnotation? item)
    {
        Execute("INSERT INTO pdf_annotation_bindings VALUES($doc,$rev,$id,$version,$present,$page,$nm,$fingerprint,$index)",("$doc",document),("$rev",revision),("$id",id),("$version",version),("$present",item is null?0:1),("$page",item?.PageIndex),("$nm",item?.Nm),("$fingerprint",item is null?null:Convert.FromHexString(item.Fingerprint)),("$index",item?.IndexHint));
    }
    const string AnnotationSelect="SELECT a.id,a.document_id,a.anchor_revision_id,a.page_index,a.kind,a.comment,a.excerpt,a.color_rgb,a.geometry_json,a.version,a.deleted_at IS NOT NULL,r.anchor_epoch_revision_id<>h.anchor_epoch_revision_id,a.opacity,a.created_at,a.updated_at FROM annotations a JOIN document_revisions r ON r.id=a.anchor_revision_id JOIN documents d ON d.id=a.document_id JOIN document_revisions h ON h.id=d.current_revision_id ";
    static LibraryAnnotation AnnotationRow(Microsoft.Data.Sqlite.SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetString(4),r.GetString(5),r.GetString(6),"#"+r.GetInt32(7).ToString("x6"),r.IsDBNull(8)?null:JsonSerializer.Deserialize<AnnotationGeometry>(r.GetString(8),Wire.Json),r.GetInt64(9),r.GetBoolean(10),r.GetBoolean(11),r.GetDouble(12),r.GetInt64(13),r.GetInt64(14));
    public IReadOnlyList<LibraryAnnotation> Annotations(string document)
    {
        lock(_gate){RequireDocument(document);using var q=Command(AnnotationSelect+"WHERE a.document_id=$doc ORDER BY a.id",("$doc",document));using var r=q.ExecuteReader();var notes=new List<LibraryAnnotation>();while(r.Read())notes.Add(AnnotationRow(r));return notes;}
    }
    LibraryAnnotation? Annotation(string document,string id)
    {
        using var q=Command(AnnotationSelect+"WHERE a.document_id=$doc AND a.id=$id",("$doc",document),("$id",id));
        using var r=q.ExecuteReader();return r.Read()?AnnotationRow(r):null;
    }
    public object AnnotationList(string document,string? after=null,string? snapshot=null)
    {
        if(!NotesEnabled)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable shared Notes first.");
        lock(_gate)
        {
            if(snapshot is not null&&snapshot!=Cursor.ToString())throw new ProtocolException(ErrorCode.ResyncRequired,"Notes changed while loading. Reload the snapshot.");
            RequireDocument(document);
            using var q=Command(AnnotationSelect+"WHERE a.document_id=$doc"+(after is null?"":" AND a.id>$after")+" ORDER BY a.id LIMIT 33",after is null?[("$doc",document)]:[("$doc",document),("$after",after)]);
            using var r=q.ExecuteReader();
            var rows=new List<object>();int bytes=0;bool more=false;string? last=null;
            while(r.Read())
            {if(rows.Count==32){more=true;break;}var item=AnnotationRow(r);int length=JsonSerializer.SerializeToUtf8Bytes(item,Wire.Json).Length;object value=item;if(length>180000){value=new{id=item.Id,documentId=document,version=item.Version,partial=true};length=300;}if(rows.Count>0&&bytes+length>180000){more=true;break;}rows.Add(value);bytes+=length;last=item.Id;}
            return new{items=rows,snapshotToken=Cursor.ToString(),after=more?last:null};
        }
    }
    public object AnnotationRead(string document,string id,long version,int offset)
    {
        lock(_gate)
        {
            RequireDocument(document);var note=Annotation(document,id)??throw new ProtocolException(ErrorCode.NotFound,"Note not found.");
            if(note.Version!=version)throw new ProtocolException(ErrorCode.ResyncRequired,"The Note changed while loading.");
            var raw=JsonSerializer.Serialize(note,Wire.Json);if(offset<0||offset>raw.Length)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid Note offset.");
            string data=raw.Substring(offset,Math.Min(16000,raw.Length-offset));return new{data,nextOffset=offset+data.Length,total=raw.Length};
        }
    }
    LibraryMutation ApplyAnnotationMutation(string method,JsonElement p)
    {
        if(!NotesEnabled)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable shared Notes first.");
        string Text(string key)=>p.GetProperty(key).GetString()!;
        string document=Text("documentId"),id=Text("id");RequireDocument(document);
        if(Scalar("SELECT revision_id FROM note_revision_imports WHERE revision_id=(SELECT current_revision_id FROM documents WHERE id=$doc)",("$doc",document)) is null)
            throw new ProtocolException(ErrorCode.ReadOnly,"Open and verify this PDF's Notes before editing. Its page geometry may require review.");
        if(string.IsNullOrWhiteSpace(id)||id.Length>100)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid annotation identity.");
        var existing=Annotation(document,id);
        if(method=="annotation.create")
        {
            if(existing is not null||Scalar("SELECT id FROM annotations WHERE id=$id",("$id",id)) is not null)throw new ProtocolException(ErrorCode.AlreadyExists,"This annotation identity is already in use.");
            if(Convert.ToInt32(Scalar("SELECT count(*) FROM annotations WHERE document_id=$doc",("$doc",document)))>=10000)throw new ProtocolException(ErrorCode.ResourceLimit,"This document has too many retained Notes.");
            var geometry=p.GetProperty("geometry").Deserialize<AnnotationGeometry>(Wire.Json)!;string kind=Text("kind"),revision=Text("revisionId"),comment=Text("comment"),excerpt=Text("excerpt"),color=Text("color");int page=p.GetProperty("pageIndex").GetInt32();
            ValidateAnnotation(kind,geometry,comment,excerpt,color);RequireAnchor(document,revision,page);InsertAnnotation(id,document,revision,page,kind,comment,excerpt,color,geometry);
        }
        else
        {
            if(existing is null)throw new ProtocolException(ErrorCode.NotFound,"This annotation is unavailable.");
            if(existing.Version!=p.GetProperty("expectedVersion").GetInt64())throw new ProtocolException(ErrorCode.Conflict,"This Note changed. Your input is kept.",JsonSerializer.SerializeToElement(new{id=existing.Id,version=existing.Version},Wire.Json));
            if(existing.Kind=="unsupported")throw new ProtocolException(ErrorCode.ReadOnly,"This PDF annotation is read-only.");
            if(method=="annotation.delete")
            {if(existing.Deleted)return new(existing,document,id,existing.Version,false);Execute("UPDATE annotations SET deleted_at=$now,updated_at=$now,version=version+1 WHERE id=$id",("$now",Now),("$id",id));}
            else if(method=="annotation.update"||method=="annotation.reanchor")
            {
                var next=existing;
                foreach(var field in p.GetProperty("changes").EnumerateObject())next=field.Name switch
                {
                    "comment"=>next with{Comment=field.Value.GetString()!},"excerpt"=>next with{Excerpt=field.Value.GetString()!},"color"=>next with{Color=field.Value.GetString()!},
                    "geometry"=>next with{Geometry=field.Value.Deserialize<AnnotationGeometry>(Wire.Json)},"deleted"=>next with{Deleted=field.Value.GetBoolean()},
                    "revisionId" when method=="annotation.reanchor"=>next with{AnchorRevisionId=field.Value.GetString()!},"pageIndex" when method=="annotation.reanchor"=>next with{PageIndex=field.Value.GetInt32()},
                    _=>throw new ProtocolException(ErrorCode.InvalidRequest,"Unsupported Note field.")
                };
                ValidateAnnotation(next.Kind,next.Geometry!,next.Comment,next.Excerpt,next.Color);RequireAnchor(document,next.AnchorRevisionId,next.PageIndex);
                if(JsonSerializer.Serialize(next,Wire.Json)==JsonSerializer.Serialize(existing,Wire.Json))return new(existing,document,id,existing.Version,false);
                Execute("UPDATE annotations SET anchor_revision_id=$rev,page_index=$page,comment=$comment,excerpt=$excerpt,color_rgb=$color,geometry_json=$geometry,deleted_at=$deleted,updated_at=$now,version=version+1 WHERE id=$id",("$rev",next.AnchorRevisionId),("$page",next.PageIndex),("$comment",next.Comment),("$excerpt",next.Excerpt),("$color",Convert.ToInt32(next.Color[1..],16)),("$geometry",JsonSerializer.Serialize(next.Geometry,Wire.Json)),("$deleted",next.Deleted?Now:null),("$now",Now),("$id",id));
            }
            else throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown Note command.");
        }
        QueueWriteback(document);var changed=Annotation(document,id)!;return new(changed,document,id,changed.Version);
    }
    static void ValidateAnnotation(string kind,AnnotationGeometry geometry,string comment,string excerpt,string color)
    {
        try{geometry.Validate(kind);}catch(ArgumentException e){throw new ProtocolException(ErrorCode.InvalidRequest,e.Message);}
        BookmarkText(comment,8000);BookmarkText(excerpt,8000);if(color is null||!System.Text.RegularExpressions.Regex.IsMatch(color,"^#[0-9a-fA-F]{6}$"))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose an annotation color.");
    }
}
