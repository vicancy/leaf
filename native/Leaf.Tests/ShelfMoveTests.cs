using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class ShelfMoveTests
{
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("atomic-shelf-move");fixture.Create();int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
        BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);
        LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);
        using var catalog=new Catalog(Path.Combine(fixture.Root,LibraryMigration.StoreName),true);
        var client=catalog.OpenSharedClient("app");const string document="legacy-reading";
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;
        JsonElement Command(string method,object payload,string? operation=null)
        {
            var fields=JsonSerializer.SerializeToElement(payload,Wire.Json).EnumerateObject().ToDictionary(x=>x.Name,x=>(object)x.Value);
            fields["operationId"]=operation??Guid.NewGuid().ToString("N");fields["writerEpoch"]=client.WriterEpoch;
            return catalog.LibraryCommand(client,method,JsonSerializer.SerializeToElement(fields,Wire.Json));
        }
        void Sql(string sql){using var q=db.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
        long Cursor(){using var q=db.CreateCommand();q.CommandText="SELECT COALESCE(MAX(sequence),0) FROM change_log";return Convert.ToInt64(q.ExecuteScalar());}
        string[] Shelves()=>catalog.WebSearch(new()).Books.Single(b=>b.Id==document).Shelves.Order().ToArray();
        foreach(string id in new[]{"from","to","keep"})
            Check(Command("shelf.create",new{id,name="Move test "+id}).GetProperty("ok").GetBoolean(),"Created shelf "+id);
        Sql("DELETE FROM document_shelves WHERE document_id='legacy-reading'");
        foreach(string id in new[]{"from","keep"})Command("membership.add",new{documentId=document,kind="shelf",targetId=id});
        var move=new{documentId=document,removeIds=new[]{"from"},addIds=new[]{"to"}};
        MethodAccess.Require(FeatureProfile.Library,new("test-extension",ClientKind.Extension,false),"membership.move");
        Check(MethodAccess.IsShared(FeatureProfile.Library,"membership.move"),"Atomic moves use the shared command access rules");
        long cursor=Cursor();
        // Only fail the destination insert after the source membership has actually been removed.
        Sql("CREATE TRIGGER fail_move BEFORE INSERT ON document_shelves WHEN NEW.shelf_id='to' AND NOT EXISTS(SELECT 1 FROM document_shelves WHERE document_id=NEW.document_id AND shelf_id='from') BEGIN SELECT RAISE(ABORT,'Destination insert failed after source removal'); END");
        var failed=Command("membership.move",move,"failed-move");
        Check(!failed.GetProperty("ok").GetBoolean()&&Shelves().SequenceEqual(new[]{"from","keep"}),"A failed destination insert rolls back the successful source removal");
        Check(Cursor()==cursor,"A rolled-back move publishes no partial change event");
        Sql("DROP TRIGGER fail_move");
        Check(Command("membership.move",move,"failed-move").GetRawText()==failed.GetRawText()&&Shelves().Contains("from"),"Retrying a failed receipt cannot silently apply a new move");
        var invalid=Command("membership.move",new{documentId=document,removeIds=new[]{"from"},addIds=new[]{"missing"}});
        Check(!invalid.GetProperty("ok").GetBoolean()&&Shelves().SequenceEqual(new[]{"from","keep"}),"Missing destinations are validated before removing memberships");
        var accepted=Command("membership.move",move,"accepted-move");
        Check(accepted.GetProperty("ok").GetBoolean()&&Shelves().SequenceEqual(new[]{"keep","to"})&&Cursor()==cursor+1,"A successful move commits both changes, preserves other shelves and emits one event");
        Command("membership.move",new{documentId=document,removeIds=new[]{"to"},addIds=new[]{"from"}});
        Check(Command("membership.move",move,"accepted-move").GetRawText()==accepted.GetRawText()&&Shelves().SequenceEqual(new[]{"from","keep"}),"Replaying a successful move receipt preserves later moves");
        fixture.Write("shelf-move-verification.json",new{checks});Console.WriteLine($"Verified {checks} shelf move checks. Evidence: {fixture.Root}");
    }
}
