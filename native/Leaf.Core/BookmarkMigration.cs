using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record BookmarkMigrationPlan(string LibraryId,string SourceHash,string SourceBackup,int Imported,int Unresolved,bool Prepared);

public static class BookmarkMigration
{
    public const string StoreName="library-shared.db";
    const string PlanName="bookmark-migration.json";
    public static BookmarkMigrationPlan Prepare(string directory,int interruptAfter=-1)
    {
        directory=Path.GetFullPath(directory);
        using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("Open the legacy library before preparing shared bookmarks.");
        if(manifest.Profile=="Bookmarks")return ReadPlan(directory);
        if(manifest.Schema>6)throw new InvalidDataException("This library already uses a newer schema; do not prepare an older migration.");
        string backup=LegacyStore.Backup(Path.Combine(directory,manifest.Store)),hash=FileHash(backup),target=Path.Combine(directory,StoreName);
        if(File.Exists(target))
        {
            var prior=ReadPlan(directory);if(prior.LibraryId!=manifest.LibraryId||prior.SourceHash!=hash)throw new InvalidDataException("The legacy source changed. Keep this work copy and prepare a new isolated migration directory.");
        }
        else File.Copy(backup,target);
        var plan=new BookmarkMigrationPlan(manifest.LibraryId,hash,backup,0,0,false);WritePlan(directory,plan);
        using(var catalog=new Catalog(target,true))
        {
            catalog.CreateBookmarkSchema();catalog.SetSetting("minimumWriter",LegacyStore.WriterVersion);
            catalog.MigrateBookmarks("native:"+manifest.LibraryId,interruptAfter);
            var counts=catalog.MigrationCounts();plan=plan with{Imported=counts.Imported,Unresolved=counts.Unresolved,Prepared=true};
            catalog.SetSetting("bookmarkMigrationSource",hash);
        }
        using(var db=new SqliteConnection($"Data Source={target};Pooling=False")){db.Open();using var check=db.CreateCommand();check.CommandText="PRAGMA integrity_check";if((string?)check.ExecuteScalar()!="ok")throw new InvalidDataException("Shared library integrity check failed.");check.CommandText="PRAGMA foreign_key_check";using var r=check.ExecuteReader();if(r.Read())throw new InvalidDataException("Shared library has invalid references.");}
        WritePlan(directory,plan);return plan;
    }
    public static BookmarkMigrationPlan Activate(string directory)
    {
        directory=Path.GetFullPath(directory);
        using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("The source library has no manifest.");var plan=ReadPlan(directory);
        if(manifest.Profile=="Bookmarks")return plan;
        if(manifest.Schema>6)throw new InvalidDataException("This library already uses a newer schema; do not activate an older migration.");
        if(!plan.Prepared||manifest.LibraryId!=plan.LibraryId)throw new InvalidDataException("Prepare and review this migration before activation.");
        if(FileHash(LegacyStore.Backup(Path.Combine(directory,manifest.Store)))!=plan.SourceHash)throw new InvalidDataException("The legacy source changed after preparation. Shared writes were not enabled.");
        using(var catalog=new Catalog(Path.Combine(directory,StoreName),true))
        {
            if(catalog.Setting("bookmarkMigrationSource")!=plan.SourceHash)throw new InvalidDataException("Migration work copy does not match its plan.");
            foreach(var item in catalog.CurrentRevisions())
            {var path=catalog.Get(item.DocumentId).Path;if(!File.Exists(path)||FileHash(path)!=item.Sha256)throw new InvalidDataException("A PDF changed after preparation. Shared writes were not enabled.");}
        }
        string destination=Path.Combine(directory,LegacyStore.ManifestName),temporary=destination+".switch-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary,JsonSerializer.Serialize(new LibraryManifest(plan.LibraryId,6,StoreName,LegacyStore.WriterVersion,"Bookmarks")));
        File.Move(temporary,destination,true);return plan;
    }
    static string FileHash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    public static object SourceStatus(string directory)
    {
        if(!File.Exists(Path.Combine(directory,PlanName)))return new{status="unavailable",message="The legacy migration plan is unavailable; the shared store remains authoritative."};
        return CheckFrozenSource(directory,"library.db",ReadPlan(directory).SourceHash);
    }
    internal static object CheckFrozenSource(string directory,string store,string expectedHash)
    {
        if(!File.Exists(Path.Combine(directory,store)))return new{status="missing",message="The frozen source is unavailable. Shared data was not changed."};
        string temporary=Path.Combine(directory,"source-check-"+Guid.NewGuid().ToString("N")+".db");
        try
        {
            using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(directory,store),Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
            using(var copy=new SqliteConnection($"Data Source={temporary};Pooling=False")){source.Open();copy.Open();source.BackupDatabase(copy);}
            bool changed=FileHash(temporary)!=expectedHash;
            return new{status=changed?"changed":"unchanged",message=changed?"The old library has changed since migration. Its separate changes need review; they were not reimported.":"The old source remains frozen. The current shared store is authoritative."};
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    static BookmarkMigrationPlan ReadPlan(string directory)=>JsonSerializer.Deserialize<BookmarkMigrationPlan>(File.ReadAllText(Path.Combine(directory,PlanName)))!;
    static void WritePlan(string directory,BookmarkMigrationPlan plan)=>File.WriteAllText(Path.Combine(directory,PlanName),JsonSerializer.Serialize(plan,new JsonSerializerOptions{WriteIndented=true}));
}

public sealed partial class Catalog
{
    public object AssociateDocument(string source,string legacyId,string document,string hash,long length)
    {
        if(source.Length is <1 or >200||legacyId.Length is <1 or >2000)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid source identity.");
        var captured=CaptureRevision(document);
        if(!captured.Revision.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase)||captured.Revision.ByteLength!=length)throw new ProtocolException(ErrorCode.SourceChanged,"These PDFs have different contents. They cannot be associated.");
        lock(_gate)
        {
            var previous=Scalar("SELECT document_id FROM document_associations WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)) as string;
            if(previous is not null&&previous!=document)throw new ProtocolException(ErrorCode.Conflict,"This browser document is already associated with another book.");
            Execute("INSERT INTO document_associations VALUES($source,$id,$doc,$hash) ON CONFLICT(namespace,legacy_id) DO UPDATE SET sha256=excluded.sha256",("$source",source),("$id",legacyId),("$doc",document),("$hash",captured.Revision.Sha256));
        }
        return captured.Revision;
    }
    public object ImportBrowserBookmarks(string source,string legacyId,string raw,bool dryRun=false)
    {
        if(source.Length is <1 or >120||legacyId.Length is <1 or >2000)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid import source identity.");
        string importSource=source+":"+Digest(legacyId);RegisterMigrationSource(importSource,raw);
        string? document,expected;
        lock(_gate)
        {using var c=Command("SELECT document_id,sha256 FROM document_associations WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId));using var r=c.ExecuteReader();document=r.Read()?r.GetString(0):null;expected=document is null?null:r.GetString(1);}
        RevisionRef? revision=null;string? issue=null;
        try{revision=document is null?null:CaptureRevision(document).Revision;}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or PdfPasswordRequiredException or ProtocolException){issue=e.Message;}
        if(revision is not null&&revision.Sha256!=expected){issue="The associated PDF changed. Review the association before importing.";revision=null;}
        var counts=ImportBookmarks(importSource,legacyId,document,raw,revision,issue,dryRun:dryRun,resetUnresolved:revision is not null);
        return new{counts.Imported,counts.Unresolved,documentId=document,dryRun};
    }
    internal void MigrateBookmarks(string source,int interruptAfter)
    {
        List<(string Id,string Raw)> inputs;
        lock(_gate)
        {
            inputs=[];using var c=Command("SELECT substr(key,11),value FROM settings WHERE key LIKE 'bookmarks:%' ORDER BY key");using var r=c.ExecuteReader();while(r.Read())inputs.Add((r.GetString(0),r.GetString(1)));
        }
        string snapshot=JsonSerializer.Serialize(inputs.Select(x=>new{id=x.Id,raw=x.Raw}));RegisterMigrationSource(source,snapshot);
        int completed=0;
        foreach(var input in inputs)
        {
            RevisionRef? revision=null;string? issue=null;
            try{revision=CaptureRevision(input.Id).Revision;}catch(Exception e)when(e is IOException or InvalidDataException or PdfPasswordRequiredException or ArgumentException or ProtocolException){issue=e.Message;}
            ImportBookmarks(source,input.Id,input.Id,input.Raw,revision,issue);
            if(interruptAfter>=0&&++completed>=interruptAfter)throw new OperationCanceledException("Injected interruption after a committed migration batch.");
        }
    }
    public void RegisterMigrationSource(string source,string raw)
    {
        if(source.Length is <1 or >200||raw.Length>4*1024*1024)throw new ProtocolException(ErrorCode.ResourceLimit,"Import snapshot is too large.");
        lock(_gate)
        {
            string hash=Digest(raw);var previous=Scalar("SELECT source_hash FROM migration_sources WHERE namespace=$source",("$source",source)) as string;
            if(previous is not null&&previous!=hash)throw new ProtocolException(ErrorCode.Conflict,"This import namespace already belongs to a different fixed snapshot.");
            Execute("INSERT OR IGNORE INTO migration_sources VALUES($source,$hash,$raw,$now)",("$source",source),("$hash",hash),("$raw",raw),("$now",Now));
        }
    }
    public (int Imported,int Unresolved) ImportBookmarks(string source,string legacyId,string? document,string raw,RevisionRef? revision,string? issue=null,bool dryRun=false,bool resetUnresolved=false)
    {
        var entries=new List<(string Id,string Raw)>();
        try{using var json=JsonDocument.Parse(raw);if(json.RootElement.ValueKind!=JsonValueKind.Array)throw new JsonException();int index=0;foreach(var item in json.RootElement.EnumerateArray())entries.Add((legacyId+":"+index++,item.GetRawText()));}
        catch(JsonException){entries.Add((legacyId+":raw",raw));issue="The original bookmark JSON is invalid; its raw content is retained.";}
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            if(resetUnresolved)Execute("DELETE FROM migration_items WHERE namespace=$source AND status='unresolved'",("$source",source));
            foreach(var item in entries)
            {
                if(Scalar("SELECT status FROM migration_items WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",item.Id)) is string)continue;
                string status="unresolved",reason=issue??"The source PDF must be verified before anchoring this bookmark.";string? bookmark=null;
                if(issue is null&&revision is not null&&document is not null)
                try
                {
                    using var json=JsonDocument.Parse(item.Raw);var value=json.RootElement;
                    JsonElement Field(string name)=>value.EnumerateObject().First(p=>p.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).Value;
                    int page=Field("page").GetInt32()-1;string title=Field("title").GetString()!,note=Field("note").GetString()!;if(string.IsNullOrWhiteSpace(title))title=$"Page {page+1}";
                    BookmarkText(title,200,true);BookmarkText(note,8000);RequireAnchor(document,revision.RevisionId,page);
                    using(var existing=Command("SELECT id,title,note FROM bookmarks WHERE document_id=$doc AND page_index=$page AND deleted_at IS NULL",("$doc",document),("$page",page)))
                    using(var r=existing.ExecuteReader())if(r.Read())
                    {
                        if(r.GetString(1)==title&&r.GetString(2)==note){bookmark=r.GetString(0);status="deduplicated";reason="Identical bookmark already exists.";}
                        else {bookmark=r.GetString(0);status="conflict";reason="This page has another bookmark. Both original values are retained for review.";}
                    }
                    if(status=="unresolved")
                    {
                        if(Convert.ToInt32(Scalar("SELECT count(*) FROM bookmarks WHERE document_id=$doc AND deleted_at IS NULL",("$doc",document)))>=10000)throw new ProtocolException(ErrorCode.ResourceLimit,"This document already has 10,000 bookmarks.");
                        bookmark=NewId();Execute("INSERT INTO bookmarks VALUES($id,$doc,$rev,$page,$title,$note,1,$now,$now,NULL)",("$id",bookmark),("$doc",document),("$rev",revision.RevisionId),("$page",page),("$title",title),("$note",note),("$now",Now));status="imported";reason="";
                        Execute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,'bookmark.import',1,$now)",("$doc",document),("$id",bookmark),("$now",Now));
                    }
                }
                catch(Exception e)when(e is ProtocolException or JsonException or InvalidOperationException or FormatException or OverflowException){reason=e.Message;}
                Execute("INSERT INTO migration_items VALUES($source,$id,$doc,$bookmark,$status,$reason,$raw)",("$source",source),("$id",item.Id),("$doc",document),("$bookmark",bookmark),("$status",status),("$reason",reason),("$raw",item.Raw));
            }
            var counts=(Convert.ToInt32(Scalar("SELECT count(*) FROM migration_items WHERE namespace=$source AND status IN('imported','deduplicated')",("$source",source))),Convert.ToInt32(Scalar("SELECT count(*) FROM migration_items WHERE namespace=$source AND status IN('unresolved','conflict')",("$source",source))));
            if(dryRun)tx.Rollback();else tx.Commit();return counts;
        }
    }
    public (int Imported,int Unresolved) MigrationCounts()
    {
        lock(_gate)return(Convert.ToInt32(Scalar("SELECT count(*) FROM migration_items WHERE status IN('imported','deduplicated')")),Convert.ToInt32(Scalar("SELECT count(*) FROM migration_items WHERE status IN('unresolved','conflict')")));
    }
    public List<ImportItem> ImportReview(string? document=null,int offset=0)
    {
        lock(_gate)
        {
            var rows=new List<ImportItem>();int bytes=0;using var c=Command("SELECT namespace,legacy_id,document_id,bookmark_id,status,reason,raw_json FROM migration_items WHERE status IN('unresolved','conflict') AND ($doc IS NULL OR document_id=$doc) ORDER BY namespace,legacy_id LIMIT 50 OFFSET $offset",("$doc",document),("$offset",Math.Max(0,offset)));using var r=c.ExecuteReader();
            while(r.Read()){string raw=r.GetString(6);int end=Math.Min(raw.Length,2048);if(end>0&&char.IsHighSurrogate(raw[end-1]))end--;var row=new ImportItem(r.GetString(0),r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.GetString(4),r.IsDBNull(5)?null:r.GetString(5),raw[..end],raw.Length);int size=JsonSerializer.SerializeToUtf8Bytes(row,Wire.Json).Length;if(rows.Count>0&&bytes+size>128*1024)break;rows.Add(row);bytes+=size;}return rows;
        }
    }
    public object ImportRaw(string source,string legacyId,int offset)
    {
        lock(_gate)
        {
            string raw=Scalar("SELECT raw_json FROM migration_items WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)) as string??throw new ProtocolException(ErrorCode.NotFound,"This import item is unavailable.");
            if(offset<0||offset>raw.Length||offset>0&&offset<raw.Length&&char.IsLowSurrogate(raw[offset])&&char.IsHighSurrogate(raw[offset-1]))throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid raw content offset.");
            int end=Math.Min(raw.Length,offset+8192);if(end<raw.Length&&char.IsHighSurrogate(raw[end-1]))end--;
            return new{rawJson=raw[offset..end],nextOffset=end,rawLength=raw.Length};
        }
    }
    public object ResolveImport(string source,string legacyId,string action,string bookmarkId,long expectedVersion)
    {
        if(action is not("keep-current" or "use-imported"))throw new ProtocolException(ErrorCode.InvalidRequest,"Choose how to resolve this conflict.");
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();string document,status,raw;
            using(var c=Command("SELECT document_id,bookmark_id,status,raw_json FROM migration_items WHERE namespace=$source AND legacy_id=$id",("$source",source),("$id",legacyId)))
            using(var r=c.ExecuteReader())
            {
                if(!r.Read()||r.IsDBNull(0)||r.IsDBNull(1)||r.GetString(1)!=bookmarkId)throw new ProtocolException(ErrorCode.NotFound,"This import has no matching saved bookmark.");document=r.GetString(0);status=r.GetString(2);raw=r.GetString(3);
            }
            if(status=="resolved:"+action)return new{resolved=true};
            if(status!="conflict")throw new ProtocolException(ErrorCode.Conflict,"This import has already been resolved.");
            var current=ReadBookmark(document,bookmarkId);
            if(current is null||current.Deleted||current.Version!=expectedVersion)throw new ProtocolException(ErrorCode.Conflict,"The saved bookmark changed. Reload the report before choosing.");
            if(action=="use-imported")
            {
                using var json=JsonDocument.Parse(raw);var fields=json.RootElement.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value,StringComparer.OrdinalIgnoreCase);string title=fields["title"].GetString()!,note=fields["note"].GetString()!;
                if(fields["page"].GetInt32()!=current.PageIndex+1)throw new ProtocolException(ErrorCode.Conflict,"The bookmark moved. Review its current page first.");
                BookmarkText(title,200,true);BookmarkText(note,8000);RequireAnchor(document,current.RevisionId,current.PageIndex);
                Execute("UPDATE bookmarks SET title=$title,note=$note,version=version+1,updated_at=$now WHERE id=$id",("$title",title),("$note",note),("$now",Now),("$id",bookmarkId));
                Execute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,'bookmark.import-resolved',$version,$now)",("$doc",document),("$id",bookmarkId),("$version",current.Version+1),("$now",Now));
            }
            Execute("UPDATE migration_items SET status=$status WHERE namespace=$source AND legacy_id=$id",("$status","resolved:"+action),("$source",source),("$id",legacyId));tx.Commit();return new{resolved=true};
        }
    }
}
