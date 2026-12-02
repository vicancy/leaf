using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Reflection;
using System.Text.Json;

internal static class UnifiedLibraryVerification
{
    static JsonElement J(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    sealed class Clock:TimeProvider{public long Ticks;public override long GetTimestamp()=>Ticks;public override long TimestampFrequency=>1000;}
    public static void CheckStore(string path,Action<bool,string> check)
    {
        var clock=new Clock();using var catalog=new Catalog(path,true,clock);var client=catalog.OpenSharedClient("App");
        JsonElement Command(string method,object payload){var p=J(payload).EnumerateObject().ToDictionary(x=>x.Name,x=>(object?)x.Value);p["writerEpoch"]=client.WriterEpoch;p["operationId"]=Guid.NewGuid().ToString("N");return catalog.LibraryCommand(client,method,J(p));}
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(catalog)!;
        object? Scalar(string sql){using var q=db.CreateCommand();q.CommandText=sql;return q.ExecuteScalar();}
        void Sql(string sql){using var q=db.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
        const string doc="legacy-reading";var revision=catalog.HeadRevision(doc)!;
        var collision=catalog.ImportReview().Single(i=>i.Namespace=="library-metadata"&&i.LegacyId=="tag:collision-two");
        check(collision.RawJson.Contains("collision-two")&&!catalog.Get("legacy-copy").Tags.Contains("Café"),"Unicode migration collisions retain original IDs and memberships without silently merging");
        var collisionResolved=Command("library.resolveImport",new{@namespace=collision.Namespace,legacyId=collision.LegacyId,action="use-imported",name="Cafe alternate"});
        check(collisionResolved.GetProperty("ok").GetBoolean()&&catalog.Get("legacy-copy").Tags.Contains("Cafe alternate"),"A reviewed distinct name restores the original tag identity and membership");
        var before=catalog.MetadataValue(doc);string? notes=catalog.Setting("webDraft:"+doc);
        string lease=J(catalog.ActivateReading("a",doc,revision.RevisionId)).GetProperty("leaseId").GetString()!;
        object Progress(long seq,int page)=>new{documentId=doc,leaseId=lease,sequence=seq,pageIndex=page,pageOffset=.25};
        check(J(catalog.UpdateReading("a",J(Progress(2,1)))).GetProperty("accepted").GetBoolean()&&!J(catalog.UpdateReading("a",J(Progress(1,0)))).GetProperty("accepted").GetBoolean(),"Reading sequence rejects out-of-order messages");
        clock.Ticks=31000;check(!J(catalog.UpdateReading("a",J(Progress(100,0)))).GetProperty("accepted").GetBoolean(),"Expired foreground leases cannot write even with a later sequence");
        lease=J(catalog.ActivateReading("a",doc,revision.RevisionId)).GetProperty("leaseId").GetString()!;catalog.ReleaseReading("a",doc,"old-lease");
        check(J(catalog.UpdateReading("a",J(Progress(1,0)))).GetProperty("accepted").GetBoolean(),"Late release of an older lease cannot revoke a new activation");
        catalog.ReleaseReading("a");check(!J(catalog.UpdateReading("a",J(Progress(2,1)))).GetProperty("accepted").GetBoolean(),"Disconnect revokes the active lease");
        check(catalog.MetadataValue(doc).GetRawText()==before.GetRawText()&&catalog.Setting("webDraft:"+doc)==notes,"Scrolling and focus leave metadata and legacy Notes unchanged");
        var tag=Command("tag.create",new{name="Straße",color="#123456"}).GetProperty("value");string tagId=tag.GetProperty("id").GetString()!;
        check(!Command("tag.create",new{name="STRASSE",color="#123456"}).GetProperty("ok").GetBoolean(),"Unicode-equivalent names conflict in real SQLite");
        Command("membership.add",new{documentId=doc,kind="tag",targetId=tagId});
        var updates=new List<string>();SQLitePCL.strdelegate_update hook=(_,_,_,table,_)=>updates.Add(table);SQLitePCL.raw.sqlite3_update_hook(db.Handle,hook,null);
        try{check(Command("tag.rename",new{id=tagId,expectedVersion=1,name="Renamed tag"}).GetProperty("ok").GetBoolean(),"A tag rename succeeds without requiring a color field");}
        finally{SQLitePCL.raw.sqlite3_update_hook(db.Handle,(SQLitePCL.strdelegate_update)null!,null);}
        check(updates.SequenceEqual(new[]{"tags","change_log","operation_receipts"})&&catalog.WebGet(doc).Tags.Contains(tagId),"Renaming touches one tag, one event and one receipt; relationships retain their IDs");
        long version=catalog.MetadataValue(doc).GetProperty("metadataVersion").GetInt64();long receipts=Convert.ToInt64(Scalar("SELECT count(*) FROM operation_receipts"));
        Sql("CREATE TEMP TRIGGER fail_receipt BEFORE INSERT ON operation_receipts BEGIN SELECT RAISE(ABORT,'Injected failure');END");bool failed=false;
        try{Command("document.patchMetadata",new{documentId=doc,expectedVersion=version,changes=new{title="must roll back"}});}catch(SqliteException){failed=true;}finally{Sql("DROP TRIGGER fail_receipt");}
        check(failed&&catalog.MetadataValue(doc).GetProperty("metadataVersion").GetInt64()==version&&Convert.ToInt64(Scalar("SELECT count(*) FROM operation_receipts"))==receipts,"Receipt failure rolls back metadata and its event atomically");
        updates.Clear();SQLitePCL.raw.sqlite3_update_hook(db.Handle,hook,null);
        try{Command("document.patchMetadata",new{documentId=doc,expectedVersion=version,changes=new{favorite=false}});}finally{SQLitePCL.raw.sqlite3_update_hook(db.Handle,(SQLitePCL.strdelegate_update)null!,null);}
        check(updates.All(t=>t is "documents" or "change_log" or "operation_receipts"),"Metadata patches never rewrite progress, Notes or memberships");
        check(catalog.WebSearch(new(Folder:catalog.Get(doc).Folder)).Books.Any(b=>b.Id==doc)&&catalog.WebSearch(new(Filters:[new("tag",tagId)])).Books.Any(b=>b.Id==doc),"Folder and stable-ID tag filters query the final tables");
        catalog.IgnoreBook(doc,true);check(catalog.WebSearch(new(Scope:"ignored")).Books.Any(b=>b.Id==doc),"Ignore uses document metadata through the final schema");catalog.IgnoreFolder(catalog.Get(doc).Folder,false);catalog.MarkAllSeen();check(!catalog.WebGet(doc).Ignored&&!catalog.WebGet(doc).IsNew,"Folder restore and discovery acknowledgement retain legacy behavior");
        var raw=JsonSerializer.Serialize(new{title="Browser title",favorite=true,finished=false,tags=new[]{"Imported"},shelves=new[]{"Imported shelf"},page=2,lastOpened=123L});
        catalog.AssociateDocument("browser-meta","browser-book",doc,revision.Sha256,revision.ByteLength);
        var preview=J(catalog.StageLibraryImport("browser-meta","browser-book",raw,true));check(!catalog.ImportReview().Any(i=>i.Namespace.StartsWith("metadata:")),"Metadata preview leaves active values and pending decisions untouched");
        catalog.StageLibraryImport("browser-meta","browser-book",raw,false);var pending=catalog.ImportReview().Single(i=>i.Namespace.StartsWith("metadata:"));int pageBefore=catalog.Get(doc).Page;
        var resolved=Command("library.resolveImport",new{@namespace=pending.Namespace,legacyId=pending.LegacyId,action="use-imported",expectedVersion=catalog.MetadataValue(doc).GetProperty("metadataVersion").GetInt64()});
        check(resolved.GetProperty("ok").GetBoolean()&&catalog.WebGet(doc).Title=="Browser title"&&catalog.Get(doc).Tags.Contains("Imported")&&catalog.Get(doc).Page==pageBefore,"Reviewed browser import applies metadata and memberships while preserving existing reading position");
        long importedVersion=catalog.MetadataValue(doc).GetProperty("metadataVersion").GetInt64();catalog.StageLibraryImport("browser-meta","browser-book",raw,false);Command("library.resolveImport",new{@namespace=pending.Namespace,legacyId=pending.LegacyId,action="use-imported",expectedVersion=0});
        check(catalog.MetadataValue(doc).GetProperty("metadataVersion").GetInt64()==importedVersion,"Restaging and resolving an imported source is idempotent");
        Sql("PRAGMA foreign_key_check");
    }
}
