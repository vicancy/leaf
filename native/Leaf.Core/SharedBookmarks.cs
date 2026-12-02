using Leaf.Shared;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Leaf.Core;

public sealed record SharedClient(string ClientId,string Token,string WriterEpoch,long ExpiresAt);
public sealed record ImportItem(string Namespace,string LegacyId,string? DocumentId,string? BookmarkId,string Status,string? Reason,string RawJson,int RawLength=0);

public sealed partial class Catalog
{
    // The finite bookmark command shapes reuse prepared statements under _gate.
    // This avoids recompiling joins and mutation statements on every keystroke save.
    readonly Dictionary<string,Microsoft.Data.Sqlite.SqliteCommand> _bookmarkSql=new();
    Microsoft.Data.Sqlite.SqliteCommand BookmarkSql(string sql,params (string,object?)[] args)
    {
        if(!_bookmarkSql.TryGetValue(sql,out var command))
        {
            command=Command(sql,args);command.Prepare();_bookmarkSql.Add(sql,command);
        }
        else
        {
            // CreateCommand exposes this connection's current ADO transaction;
            // cached statements must not retain a transaction from an earlier call.
            using var binding=_db.CreateCommand();command.Transaction=binding.Transaction;
            foreach(var (key,value) in args)command.Parameters[key].Value=value??DBNull.Value;
        }
        return command;
    }
    object? BookmarkScalar(string sql,params (string,object?)[] args)=>BookmarkSql(sql,args).ExecuteScalar();
    void BookmarkExecute(string sql,params (string,object?)[] args)=>BookmarkSql(sql,args).ExecuteNonQuery();
    static long Now=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    static string NewId()=>Guid.NewGuid().ToString("N");
    static string Digest(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static void BookmarkText(string value,int maximum,bool required=false)=>UnicodeText.Validate(value,maximum,required);
    public SharedClient OpenSharedClient(string kind,string? token=null)
    {
        lock(_gate)
        {
            long now=Now;
            BookmarkExecute("DELETE FROM operation_receipts WHERE writer_epoch IN(SELECT id FROM client_epochs WHERE expires_at<$before);DELETE FROM client_epochs WHERE expires_at<$before",("$before",now-86400000));
            string? id=token is null?null:BookmarkScalar("SELECT id FROM shared_clients WHERE token_hash=$hash AND kind=$kind",("$hash",Digest(token)),("$kind",kind)) as string;
            if(token is not null&&id is null)throw new ProtocolException(ErrorCode.Forbidden,"The saved library client identity is invalid.");
            // Retain every client with a replayable epoch/receipt, and the one
            // reconnecting now. Closed, expired sessions need not consume quota.
            BookmarkExecute("DELETE FROM shared_clients WHERE id<>COALESCE($id,'') AND NOT EXISTS(SELECT 1 FROM client_epochs e WHERE e.client_id=shared_clients.id) AND NOT EXISTS(SELECT 1 FROM operation_receipts r WHERE r.client_id=shared_clients.id)",("$id",id));
            if(id is null)
            {
                if(Convert.ToInt32(BookmarkScalar("SELECT count(*) FROM shared_clients"))>=500)throw new ProtocolException(ErrorCode.ResourceLimit,"Too many registered library clients.");
                id=NewId();token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                BookmarkExecute("INSERT INTO shared_clients VALUES($id,$hash,$kind,$now)",("$id",id),("$hash",Digest(token)),("$kind",kind),("$now",now));
            }
            var c=BookmarkSql("SELECT id,expires_at FROM client_epochs WHERE client_id=$id AND expires_at>$now ORDER BY expires_at DESC LIMIT 1",("$id",id),("$now",now));
            string epoch;long expires;
            using(var r=c.ExecuteReader()){if(r.Read())return new(id,token!,r.GetString(0),r.GetInt64(1));}
            epoch=NewId();expires=now+86400000;BookmarkExecute("INSERT INTO client_epochs VALUES($epoch,$id,$expires)",("$epoch",epoch),("$id",id),("$expires",expires));return new(id,token!,epoch,expires);
        }
    }
    long Cursor=>Convert.ToInt64(BookmarkScalar("SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name='change_log'),0)"));
    void RequireDocument(string id)
    {
        if(Convert.ToInt32(BookmarkScalar("SELECT count(*) FROM books WHERE id=$id AND recycled=0",("$id",id)))!=1)throw new ProtocolException(ErrorCode.NotFound,"This document is unavailable.");
    }
    void RequireAnchor(string document,string revision,int page)
    {
        var valid=BookmarkScalar("SELECT r.page_count FROM document_revisions r JOIN document_heads h ON h.document_id=r.document_id JOIN document_revisions head ON head.id=h.revision_id WHERE r.document_id=$doc AND r.id=$rev AND r.anchor_epoch_revision_id=head.anchor_epoch_revision_id",("$doc",document),("$rev",revision));
        if(valid is null||valid is DBNull)throw new ProtocolException(ErrorCode.SourceChanged,"This bookmark needs the current document version. Reopen the document.");
        if(page<0||page>=Convert.ToInt32(valid))throw new ProtocolException(ErrorCode.InvalidRequest,"This page is outside the document.");
    }
    const string BookmarkSelect="SELECT b.document_id,b.id,b.anchor_revision_id,b.page_index,b.title,b.note,b.version,b.deleted_at IS NOT NULL,r.anchor_epoch_revision_id<>head.anchor_epoch_revision_id FROM bookmarks b JOIN document_revisions r ON r.id=b.anchor_revision_id JOIN document_heads h ON h.document_id=b.document_id JOIN document_revisions head ON head.id=h.revision_id ";
    static Bookmark BookmarkRow(Microsoft.Data.Sqlite.SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetString(4),r.GetString(5),r.GetInt64(6),r.GetBoolean(7),r.GetBoolean(8));
    Bookmark? ReadBookmark(string document,string id)
    {
        var c=BookmarkSql(BookmarkSelect+"WHERE b.document_id=$doc AND b.id=$id",("$doc",document),("$id",id));using var r=c.ExecuteReader();return r.Read()?BookmarkRow(r):null;
    }
    static string Canonical(JsonElement value)
    {
        using var stream=new MemoryStream();using(var writer=new Utf8JsonWriter(stream))Write(value,writer);return Encoding.UTF8.GetString(stream.ToArray());
        static void Write(JsonElement value,Utf8JsonWriter writer)
        {
            if(value.ValueKind==JsonValueKind.Object){writer.WriteStartObject();foreach(var p in value.EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal)){writer.WritePropertyName(p.Name);Write(p.Value,writer);}writer.WriteEndObject();}
            else if(value.ValueKind==JsonValueKind.Array){writer.WriteStartArray();foreach(var item in value.EnumerateArray())Write(item,writer);writer.WriteEndArray();}
            else value.WriteTo(writer);
        }
    }
    public JsonElement SharedBookmarkCommand(SharedClient client,string method,JsonElement p)=>
        ExecuteSharedCommand(client,method,p,()=>ApplyBookmarkMutation(method,p),
            new ApiError(ErrorCode.AlreadyExists,"That page already has a bookmark, or the anchor is invalid."));

    LibraryMutation ApplyBookmarkMutation(string method,JsonElement p)
    {
        string Text(string name)=>p.GetProperty(name).GetString()??throw new ProtocolException(ErrorCode.InvalidRequest,"Missing "+name);
        string document=Text("documentId");
        RequireDocument(document);string id=method=="bookmark.create"?NewId():Text("bookmarkId");long now=Now;Bookmark value;
        if(method=="bookmark.create")
        {
            string revision=Text("revisionId");int page=p.GetProperty("pageIndex").GetInt32();RequireAnchor(document,revision,page);
            string title=p.TryGetProperty("title",out var t)&&!string.IsNullOrWhiteSpace(t.GetString())?t.GetString()!:$"Page {page+1}",note=p.TryGetProperty("note",out var n)?n.GetString()!:"";BookmarkText(title,200,true);BookmarkText(note,8000);
            if(Convert.ToInt32(BookmarkScalar("SELECT count(*) FROM bookmarks WHERE document_id=$doc AND deleted_at IS NULL",("$doc",document)))>=10000)throw new ProtocolException(ErrorCode.ResourceLimit,"This document has 10,000 bookmarks.");
            if(BookmarkScalar("SELECT id FROM bookmarks WHERE document_id=$doc AND page_index=$page AND deleted_at IS NULL",("$doc",document),("$page",page)) is string existing)throw new ProtocolException(ErrorCode.AlreadyExists,"This page already has a bookmark.",JsonSerializer.SerializeToElement(ReadBookmark(document,existing),Wire.Json));
            BookmarkExecute("INSERT INTO bookmarks VALUES($id,$doc,$rev,$page,$title,$note,1,$now,$now,NULL)",("$id",id),("$doc",document),("$rev",revision),("$page",page),("$title",title),("$note",note),("$now",now));
            value=new(document,id,revision,page,title,note,1);
        }
        else
        {
            long expected=p.GetProperty("expectedVersion").GetInt64();var existing=ReadBookmark(document,id);
            if(existing is null||existing.Deleted)throw new ProtocolException(ErrorCode.NotFound,"This bookmark was deleted.");
            if(existing.Version!=expected)throw new ProtocolException(ErrorCode.Conflict,"This bookmark changed in another reader. Your input has been kept.",JsonSerializer.SerializeToElement(existing,Wire.Json));
            value=existing with{Version=existing.Version+1};
            string update;var parameters=new List<(string,object?)>{("$id",id),("$doc",document),("$version",expected),("$now",now)};
            if(method=="bookmark.delete"){update="deleted_at=$now";value=value with{Deleted=true};}
            else if(method=="bookmark.reanchor")
            {
                string revision=Text("revisionId");int page=p.GetProperty("pageIndex").GetInt32();RequireAnchor(document,revision,page);update="anchor_revision_id=$rev,page_index=$page";parameters.Add(("$rev",revision));parameters.Add(("$page",page));
                value=value with{RevisionId=revision,PageIndex=page,NeedsReview=false};
            }
            else if(method=="bookmark.update")
            {
                var changes=p.GetProperty("changes");var fields=new List<string>();
                foreach(var change in changes.EnumerateObject())
                {if(change.Name is not("title" or "note")||fields.Contains(change.Name+"=$"+change.Name))throw new ProtocolException(ErrorCode.InvalidRequest,"Only name and note can be edited.");string fieldValue=change.Value.GetString()!;BookmarkText(fieldValue,change.Name=="title"?200:8000,change.Name=="title");fields.Add(change.Name+"=$"+change.Name);parameters.Add(("$"+change.Name,fieldValue));value=change.Name=="title"?value with{Title=fieldValue}:value with{Note=fieldValue};}
                if(fields.Count==0)throw new ProtocolException(ErrorCode.InvalidRequest,"No bookmark changes supplied.");update=string.Join(',',fields);
            }
            else throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown bookmark command.");
            var mutation=BookmarkSql("UPDATE bookmarks SET "+update+",version=version+1,updated_at=$now WHERE id=$id AND document_id=$doc AND version=$version AND deleted_at IS NULL",parameters.ToArray());
            if(mutation.ExecuteNonQuery()!=1)throw new ProtocolException(ErrorCode.Conflict,"The bookmark changed.");
        }
        return new(value,document,id,value.Version);
    }
    public object? SharedReceipt(SharedClient client,string epoch,string operation)
    {
        lock(_gate)
        {
            var json=BookmarkScalar("SELECT result_json FROM operation_receipts WHERE client_id=$client AND writer_epoch=$epoch AND operation_id=$operation",("$client",client.ClientId),("$epoch",epoch),("$operation",operation)) as string;
            return json is null?null:JsonDocument.Parse(json).RootElement.Clone();
        }
    }
    readonly Dictionary<string,(string Client,string Document,long Cursor,long Expires)> _bookmarkSnapshots=new();
    public object SharedBookmarkList(SharedClient client,string document,string? token=null,int after=-1,int limit=100)
    {
        lock(_gate)
        {
            RequireDocument(document);long now=Now;foreach(var old in _bookmarkSnapshots.Where(p=>p.Value.Expires<now).Select(p=>p.Key).ToArray())_bookmarkSnapshots.Remove(old);
            long cursor=Cursor;
            if(token is not null)
            {
                long floor=Convert.ToInt64(BookmarkScalar("SELECT COALESCE(MIN(sequence)-1,$cursor) FROM change_log",("$cursor",Cursor)));
                if(!_bookmarkSnapshots.TryGetValue(token,out var snapshot)||snapshot.Client!=client.ClientId||snapshot.Document!=document||snapshot.Cursor<floor||snapshot.Cursor<Convert.ToInt64(BookmarkScalar("SELECT COALESCE(MAX(sequence),0) FROM change_log WHERE document_id=$doc",("$doc",document))))throw new ProtocolException(ErrorCode.ResyncRequired,"The bookmark snapshot changed or expired. Reload the list.");
                cursor=snapshot.Cursor;
            }
            else
            {
                if(_bookmarkSnapshots.Count>=128)throw new ProtocolException(ErrorCode.ResourceLimit,"Too many active bookmark snapshots.");
                token=NewId();_bookmarkSnapshots[token]=(client.ClientId,document,cursor,now+30000);
            }
            var items=new List<Bookmark>();bool more=false;int bytes=0;
            var c=BookmarkSql(BookmarkSelect+"WHERE b.document_id=$doc AND b.deleted_at IS NULL AND b.page_index>$after ORDER BY b.page_index LIMIT $limit",("$doc",document),("$after",after),("$limit",Math.Clamp(limit,1,100)+1));
            using(var r=c.ExecuteReader())while(r.Read())
            {var item=BookmarkRow(r);int size=JsonSerializer.SerializeToUtf8Bytes(item,Wire.Json).Length;if(items.Count>0&&(bytes+size>128*1024||items.Count>=Math.Clamp(limit,1,100))){more=true;break;}items.Add(item);bytes+=size;}
            if(!more)_bookmarkSnapshots.Remove(token);
            return new BookmarkSnapshot(items,cursor.ToString(),token,DateTimeOffset.FromUnixTimeMilliseconds(now+30000),more?items[^1].PageIndex:null);
        }
    }
    public object SharedEvents(string cursor,int limit=100)
    {
        if(!long.TryParse(cursor,out long after)||after<0)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid event cursor.");
        lock(_gate)
        {
            BookmarkExecute("DELETE FROM change_log WHERE created_at<$before OR sequence<=(SELECT COALESCE(MAX(sequence),0)-100000 FROM change_log)",("$before",Now-7L*86400000));
            long head=Cursor,floor=Convert.ToInt64(BookmarkScalar("SELECT COALESCE(MIN(sequence)-1,$head) FROM change_log",("$head",head)));
            if(after<floor||after>head)throw new ProtocolException(ErrorCode.ResyncRequired,"Event history expired. Reload a current snapshot.");
            var events=new List<ChangeEvent>();var c=BookmarkSql("SELECT sequence,document_id,entity_id,kind,version FROM change_log WHERE sequence>$after ORDER BY sequence LIMIT $limit",("$after",after),("$limit",Math.Clamp(limit,1,100)));using var r=c.ExecuteReader();while(r.Read())events.Add(new(r.GetInt64(0).ToString(),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4)));
            return new{events,eventCursor=(events.Count>0?events[^1].Sequence:head.ToString()),hasMore=events.Count>0&&long.Parse(events[^1].Sequence)<head};
        }
    }
}
