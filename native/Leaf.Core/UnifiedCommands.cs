using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed partial class Catalog
{
    public JsonElement LibraryCommand(SharedClient client,string method,JsonElement p)
    {
        if(!Unified)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable the shared library profile first.");
        return ExecuteSharedCommand(client,method,p,()=>ApplyLibraryMutation(method,p),
            new ApiError(ErrorCode.Conflict,"That name or relationship already exists, or its owner changed."));
    }
    LibraryMutation ApplyLibraryMutation(string method,JsonElement p)
    {
        string Text(string key)=>p.GetProperty(key).GetString()!;
        if(method=="library.edit")return ApplyLibraryEdit(p);
        if(method=="library.discovery")return ApplyDiscovery(Text("action"),p.TryGetProperty("id",out var id)?id.GetString():null,p.TryGetProperty("folder",out var folder)?folder.GetString():null);
        if(method.StartsWith("annotation.",StringComparison.Ordinal))return ApplyAnnotationMutation(method,p);
        if(method=="library.resolveImport")return ResolveLibraryImport(p);
        if(method=="document.patchMetadata")
        {
            string document=Text("documentId");RequireDocument(document);var before=MetadataValue(document);long version=before.GetProperty("metadataVersion").GetInt64();
            if(version!=p.GetProperty("expectedVersion").GetInt64())throw new ProtocolException(ErrorCode.Conflict,"The document metadata changed. Your input is kept.",before);
            var fields=new List<string>();var values=new List<(string,object?)>{("$doc",document),("$version",version)};
            foreach(var field in p.GetProperty("changes").EnumerateObject())
            {
                if(fields.Contains(field.Name+"=$"+field.Name))throw new ProtocolException(ErrorCode.InvalidRequest,"Duplicate metadata field.");
                object value;
                switch(field.Name)
                {
                    case "title":value=field.Value.GetString()!;BookmarkText((string)value,1000,true);break;
                    case "status":value=field.Value.GetString()!;if((string)value is not("unread" or "reading" or "finished"))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose a reading status.");break;
                    case "favorite":case "ignored":value=field.Value.GetBoolean()?1:0;break;
                    default:throw new ProtocolException(ErrorCode.InvalidRequest,"This field is not document metadata.");
                }
                if(field.Value.GetRawText()==before.GetProperty(field.Name).GetRawText())continue;
                fields.Add(field.Name+"=$"+field.Name);values.Add(("$"+field.Name,value));
            }
            if(fields.Count==0)return new(before,document,document,version,false);
            Execute("UPDATE documents SET "+string.Join(',',fields)+",metadata_version=metadata_version+1 WHERE id=$doc AND metadata_version=$version",values.ToArray());return new(MetadataValue(document),document,document,version+1);
        }
        var parts=method.Split('.');if(parts.Length!=2||parts[0] is not("tag" or "shelf" or "membership"))throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown library command.");
        if(parts[0]=="membership")
        {
            if(parts[1]=="move")
            {
                string documentId=Text("documentId");RequireDocument(documentId);
                string[] Ids(string key)
                {
                    if(!p.TryGetProperty(key,out var values)||values.ValueKind!=JsonValueKind.Array||values.GetArrayLength() is 0 or >1000)
                        throw new ProtocolException(ErrorCode.InvalidRequest,"Choose shelves to move from and to.");
                    return values.EnumerateArray().Select(value=>value.ValueKind==JsonValueKind.String&&value.GetString() is {Length:>=1 and <=100} id?id:throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid shelf identity.")).Distinct().ToArray();
                }
                var removeIds=Ids("removeIds");var addIds=Ids("addIds");
                if(removeIds.Intersect(addIds).Any())throw new ProtocolException(ErrorCode.InvalidRequest,"Source and destination shelves must differ.");
                foreach(string shelf in removeIds.Concat(addIds))
                    if(Scalar("SELECT id FROM shelves WHERE id=$id",("$id",shelf)) is null)throw new ProtocolException(ErrorCode.NotFound,"The selected shelf was deleted.");
                // ExecuteSharedCommand commits all relationships, the event and receipt together.
                bool moveChanged=false;
                foreach(string shelf in removeIds)
                {using var remove=Command("DELETE FROM document_shelves WHERE document_id=$doc AND shelf_id=$id",("$doc",documentId),("$id",shelf));moveChanged|=remove.ExecuteNonQuery()!=0;}
                foreach(string shelf in addIds)
                {using var add=Command("INSERT OR IGNORE INTO document_shelves VALUES($doc,$id)",("$doc",documentId),("$id",shelf));moveChanged|=add.ExecuteNonQuery()!=0;}
                return new(new{documentId,removeIds,addIds},documentId,documentId,1,moveChanged);
            }
            string document=Text("documentId"),kind=Text("kind"),id=Text("targetId");if(kind is not("tag" or "shelf")||parts[1] is not("add" or "remove"))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose an explicit membership intent.");RequireDocument(document);
            string table=kind=="tag"?"tags":"shelves",relation=kind=="tag"?"document_tags":"document_shelves";
            if(Scalar("SELECT id FROM "+table+" WHERE id=$id",("$id",id)) is null)throw new ProtocolException(ErrorCode.NotFound,"The selected item was deleted.");
            using var q=Command(parts[1]=="add"?"INSERT OR IGNORE INTO "+relation+" VALUES($doc,$id)":"DELETE FROM "+relation+" WHERE document_id=$doc AND "+kind+"_id=$id",("$doc",document),("$id",id));bool changed=q.ExecuteNonQuery()!=0;return new(new{documentId=document,targetId=id,present=parts[1]=="add"},document,id,1,changed);
        }
        string taxonomy=parts[0]=="tag"?"tags":"shelves",entity=parts[1]=="create"?(p.TryGetProperty("id",out var requested)?requested.GetString()!:NewId()):Text("id");long current=0;
        if(string.IsNullOrWhiteSpace(entity)||entity.Length>100)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid item identity.");
        if(parts[1]!="create")
        {
            var found=Scalar("SELECT version FROM "+taxonomy+" WHERE id=$id",("$id",entity));if(found is null)throw new ProtocolException(ErrorCode.NotFound,"This item was deleted.");current=Convert.ToInt64(found);if(current!=p.GetProperty("expectedVersion").GetInt64())throw new ProtocolException(ErrorCode.Conflict,"This name changed. Reload before editing it.");
        }
        if(parts[1]=="delete"){Execute("DELETE FROM "+taxonomy+" WHERE id=$id",("$id",entity));return new(new{id=entity,deleted=true},"",entity,current+1);}
        if(parts[1] is not("create" or "rename"))throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown name command.");
        string name=NameKey.Display(Text("name")),key=NameKey.Create(name);int color=p.TryGetProperty("color",out var rgb)?Convert.ToInt32(rgb.GetString()!.TrimStart('#'),16):parts[0]=="tag"&&parts[1]!="create"?Convert.ToInt32(Scalar("SELECT color_rgb FROM tags WHERE id=$id",("$id",entity))):0xe9e1ce;if(color is <0 or >0xffffff)throw new ProtocolException(ErrorCode.InvalidRequest,"Choose a color.");
        if(parts[1]=="create")Execute("INSERT INTO "+taxonomy+(parts[0]=="tag"?"(id,name,name_key,color_rgb) VALUES($id,$name,$key,$color)":"(id,name,name_key) VALUES($id,$name,$key)"),("$id",entity),("$name",name),("$key",key),("$color",color));
        else Execute("UPDATE "+taxonomy+" SET name=$name,name_key=$key,version=version+1"+(parts[0]=="tag"?",color_rgb=$color":"")+" WHERE id=$id",("$name",name),("$key",key),("$color",color),("$id",entity));
        return new(new{id=entity,name,color="#"+color.ToString("x6"),version=current+1},"",entity,current+1);
    }
    LibraryMutation ApplyLibraryEdit(JsonElement p)
    {
        if(!p.TryGetProperty("edits",out var edits)||edits.ValueKind!=JsonValueKind.Array||edits.GetArrayLength() is 0 or >1000)
            throw new ProtocolException(ErrorCode.InvalidRequest,"Provide 1–1000 metadata edits.");
        var values=new List<object>();
        foreach(var edit in edits.EnumerateArray())
        {
            if(edit.ValueKind!=JsonValueKind.Object||!edit.TryGetProperty("method",out var name)||name.ValueKind!=JsonValueKind.String||!edit.TryGetProperty("payload",out var payload)||payload.ValueKind!=JsonValueKind.Object)
                throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid metadata edit.");
            string method=name.GetString()!;
            if(method!="document.patchMetadata"&&!method.StartsWith("tag.",StringComparison.Ordinal)&&!method.StartsWith("shelf.",StringComparison.Ordinal)&&!method.StartsWith("membership.",StringComparison.Ordinal))
                throw new ProtocolException(ErrorCode.InvalidRequest,"Only metadata and membership changes can be combined.");
            var mutation=ApplyLibraryMutation(method,payload);
            RecordSharedMutation(method,mutation);values.Add(mutation.Value);
        }
        // The enclosing command owns the transaction and receipt. Its individual
        // events above roll back with all preceding edits if any later edit fails.
        return new(values,"","",0,false);
    }
    public JsonElement MetadataValue(string document)
    {
        lock(_gate){using var q=Command("SELECT title,status,favorite,ignored,metadata_version FROM documents WHERE id=$doc AND deleted_at IS NULL",("$doc",document));using var r=q.ExecuteReader();if(!r.Read())throw new ProtocolException(ErrorCode.NotFound,"The document is unavailable.");return JsonSerializer.SerializeToElement(new{documentId=document,title=r.GetString(0),status=r.GetString(1),favorite=r.GetInt32(2)!=0,ignored=r.GetInt32(3)!=0,metadataVersion=r.GetInt64(4)},Wire.Json);}
    }
    sealed record ReadingLease(string Owner,string Id,string Revision,long Sequence,long Expires);
    readonly Dictionary<string,ReadingLease> _readingLeases=new();
    long ReadingNow=>(_readingClock.GetTimestamp()*1000L)/_readingClock.TimestampFrequency;
    public object ActivateReading(string owner,string document,string revision)
    {
        lock(_gate)
        {
            RequireDocument(document);RequireAnchor(document,revision,0);string lease=NewId();long now=Now;
            using var tx=_db.BeginTransaction();var previous=Rows("SELECT page_index,page_offset,anchor_revision_id FROM reading_state WHERE document_id='"+document.Replace("'","''")+"'").FirstOrDefault();
            int page=previous is null?0:Convert.ToInt32(previous[0]);double offset=previous is null?0:Convert.ToDouble(previous[1]);
            if(previous is not null&&Scalar("SELECT anchor_epoch_revision_id FROM document_revisions WHERE id=$id",("$id",previous[2])) as string!=HeadRevision(document)!.AnchorEpochRevisionId){page=0;offset=0;}
            Execute("INSERT INTO reading_state VALUES($doc,$rev,$page,$offset,$lease,0,$now,$now,$now) ON CONFLICT(document_id) DO UPDATE SET anchor_revision_id=$rev,page_index=$page,page_offset=$offset,accepted_lease_id=$lease,accepted_sequence=0,first_opened_at=CASE WHEN first_opened_at=0 THEN $now ELSE first_opened_at END,last_opened_at=$now",("$doc",document),("$rev",revision),("$page",page),("$offset",offset),("$lease",lease),("$now",now));
            Execute("UPDATE documents SET status='reading',metadata_version=metadata_version+1 WHERE id=$doc AND status='unread'",("$doc",document));
            tx.Commit();_readingLeases[document]=new(owner,lease,revision,0,ReadingNow+30000);return new{leaseId=lease,pageIndex=page,pageOffset=offset,expiresInMs=30000};
        }
    }
    public object UpdateReading(string owner,JsonElement p)
    {
        string document=p.GetProperty("documentId").GetString()!,leaseId=p.GetProperty("leaseId").GetString()!;long sequence=p.GetProperty("sequence").GetInt64();
        lock(_gate)
        {
            if(!_readingLeases.TryGetValue(document,out var lease)||lease.Owner!=owner||lease.Id!=leaseId||lease.Expires<ReadingNow||sequence<=lease.Sequence)return new{accepted=false};
            int page=p.GetProperty("pageIndex").GetInt32();double offset=p.GetProperty("pageOffset").GetDouble();if(!double.IsFinite(offset)||offset is <0 or >1)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid reading offset.");RequireAnchor(document,lease.Revision,page);
            Execute("UPDATE reading_state SET page_index=$page,page_offset=$offset,accepted_sequence=$sequence,position_updated_at=$now WHERE document_id=$doc AND accepted_lease_id=$lease",("$page",page),("$offset",offset),("$sequence",sequence),("$now",Now),("$doc",document),("$lease",leaseId));_readingLeases[document]=lease with{Sequence=sequence,Expires=ReadingNow+30000};return new{accepted=true};
        }
    }
    public void ReleaseReading(string owner,string? document=null,string? lease=null){lock(_gate)foreach(var id in _readingLeases.Where(p=>p.Value.Owner==owner&&(document is null||p.Key==document&&p.Value.Id==lease)).Select(p=>p.Key).ToArray())_readingLeases.Remove(id);}
}
