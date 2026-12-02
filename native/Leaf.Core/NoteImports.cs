using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed partial class Catalog
{
    static readonly JsonSerializerOptions LegacyNoteJson=new(JsonSerializerDefaults.Web);
    public object ImportBrowserNotes(string source,string legacyId,string raw,bool dryRun)
    {
        if(!NotesEnabled)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable shared Notes before importing drafts.");
        if(source.Length is <1 or >120||legacyId.Length is <1 or >2000)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid import identity.");
        string ns="notes-browser:"+source+":"+Digest(legacyId),document,revision;
        lock(_gate)
        {
            RegisterMigrationSource(ns,raw);
            document=Scalar("SELECT document_id FROM document_associations WHERE namespace=$ns AND legacy_id=$id",("$ns",source),("$id",legacyId)) as string??"";
            string? hash=Scalar("SELECT sha256 FROM document_associations WHERE namespace=$ns AND legacy_id=$id",("$ns",source),("$id",legacyId)) as string;
            var head=document.Length>0?HeadRevision(document):null;revision=head is not null&&head.Sha256==hash?head.RevisionId:"";
        }
        return ImportDraftRows(ns,legacyId,document,revision,raw,false,dryRun);
    }
    object ImportDraftRows(string ns,string legacyId,string document,string revision,string raw,bool normalized,bool dryRun)
    {
        lock(_gate)
        {
            RegisterMigrationSource(ns,raw);using var tx=_db.BeginTransaction();int imported=0,unresolved=0;
            void Issue(string key,string reason,string payload)
            {
                unresolved++;if(!dryRun)Execute("INSERT OR IGNORE INTO migration_items VALUES($ns,$id,$doc,NULL,'unresolved',$reason,$raw)",("$ns",ns),("$id",key),("$doc",document.Length>0?document:null),("$reason",reason),("$raw",payload));
            }
            JsonDocument input;
            try{input=JsonDocument.Parse(raw);}catch(JsonException){Issue(legacyId,"The draft JSON cannot be read. Original data is retained.",raw);tx.Commit();return new{documentId=document,dryRun,imported,unresolved};}
            using(input)
            {
                var items=input.RootElement.ValueKind==JsonValueKind.Array?input.RootElement:input.RootElement.ValueKind==JsonValueKind.Object&&input.RootElement.TryGetProperty("marks",out var marks)?marks:default;
                if(items.ValueKind!=JsonValueKind.Array||items.GetArrayLength()>10000){Issue(legacyId,"Unsupported draft format or too many Notes.",raw);tx.Commit();return new{documentId=document,dryRun,imported,unresolved};}
                IReadOnlyList<PdfPageManifest>? manifest=null;
                if(document.Length>0&&revision.Length>0)
                {
                    try{RequireAnchor(document,revision,0);var json=Scalar("SELECT manifest_json FROM note_revision_imports WHERE revision_id=$id",("$id",revision)) as string;if(json is not null)manifest=JsonSerializer.Deserialize<PdfPageManifest[]>(json,Wire.Json);}
                    catch(ProtocolException){}
                }
                int index=0;var ids=items.EnumerateArray().Select(p=>p.ValueKind==JsonValueKind.Object&&p.TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.String?id.GetString():null).ToArray();
                foreach(var item in items.EnumerateArray())
                {
                    string key=legacyId+":"+(index++),payload=item.GetRawText();
                    if(Scalar("SELECT annotation_id FROM note_import_map WHERE namespace=$ns AND legacy_id=$id",("$ns",ns),("$id",key)) is not null){imported++;continue;}
                    if(manifest is null){Issue(key,"A matching immutable source revision is required. Coordinates were not guessed.",payload);continue;}
                    try
                    {
                        var mark=item.Deserialize<WebMark>(LegacyNoteJson)??throw new InvalidDataException("Invalid Note.");
                        if(mark.Page<1||mark.Page>manifest.Count||mark.Id is null||ids.Count(id=>id==mark.Id)>1)throw new InvalidDataException("Invalid page or duplicate draft identity.");
                        if(mark.Type=="existing")throw new InvalidDataException("Existing-object edits require explicit review of their source binding.");
                        var geometry=LegacyAnnotationGeometry.Convert(mark,manifest[mark.Page-1],normalized,true);string kind=mark.Region?"region":mark.Type,comment=mark.Comment??"",excerpt=mark.Text??"";
                        ValidateAnnotation(kind,geometry,comment,excerpt,mark.Color);
                        if(Scalar("SELECT annotation_id FROM pdf_annotation_bindings WHERE revision_id=$rev AND pdf_nm=$nm",("$rev",revision),("$nm",mark.Id)) is not null)throw new InvalidDataException("This draft names an existing PDF object. Review its binding before merging.");
                        string id=mark.Id.Length is >0 and <=100&&Scalar("SELECT id FROM annotations WHERE id=$id",("$id",mark.Id)) is null?mark.Id:NewId();
                        if(!dryRun)
                        {
                            InsertAnnotation(id,document,revision,mark.Page-1,kind,comment,excerpt,mark.Color,geometry);
                            Execute("INSERT INTO note_import_map VALUES($ns,$legacy,$id)",("$ns",ns),("$legacy",key),("$id",id));
                            Execute("INSERT OR REPLACE INTO migration_items VALUES($ns,$legacy,$doc,NULL,'imported','Imported into Leaf; original draft retained. PDF writeback was not scheduled.',$raw)",("$ns",ns),("$legacy",key),("$doc",document),("$raw",payload));
                            Execute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,'annotation.import',1,$now)",("$doc",document),("$id",id),("$now",Now));
                        }
                        imported++;
                    }
                    catch(Exception e)when(e is JsonException or ArgumentException or InvalidDataException or InvalidOperationException or ProtocolException){Issue(key,e.Message,payload);}
                }
            }
            tx.Commit();return new{documentId=document,dryRun,imported,unresolved};
        }
    }
    internal bool MigrateVerifiedNativeDraft(string key,string raw,string? document)
    {
        if(document is null)return false;string? revision=null;
        try{using var input=JsonDocument.Parse(raw);if(input.RootElement.ValueKind==JsonValueKind.Object&&input.RootElement.TryGetProperty("revisionId",out var r)&&r.ValueKind==JsonValueKind.String)revision=r.GetString();}catch(JsonException){}
        if(revision is null)return false;
        ImportDraftRows("notes-native:"+Digest(key+raw),key,document,revision,raw,true,false);return true;
    }
}
