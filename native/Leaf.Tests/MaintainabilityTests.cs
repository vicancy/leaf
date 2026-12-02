using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class MaintainabilityTests
{
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("maintainability");int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        using var contract=JsonDocument.Parse(File.ReadAllText(Path.Combine(SharedLibraryFixtures.Repository,"tests","fixtures","library-search.json")));
        using(var legacy=new Catalog(Path.Combine(fixture.Root,"legacy","library.db")))VerifySearch(legacy);
        await using var host=new LegacyLibraryHost(new(Path.Combine(fixture.Root,"shared"),null,null),_=>{});
        var catalog=host.Catalog;VerifySearch(catalog);
        var client=catalog.OpenSharedClient("app");var document=catalog.WebSearch(new()).Books.First().Id;
        JsonElement Command(string method,object payload,string? operation=null)=>Send(catalog,client,method,payload,operation);
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;
        void Sql(string sql){using var q=db.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
        long Cursor(){using var q=db.CreateCommand();q.CommandText="SELECT COALESCE(MAX(sequence),0) FROM change_log";return Convert.ToInt64(q.ExecuteScalar());}
        MethodAccess.Require(FeatureProfile.Library,new("browser",ClientKind.Extension,false),"library.edit");
        Check(MethodAccess.IsShared(FeatureProfile.Library,"library.edit"),"Compound edits use the shared metadata access rules");
        foreach(string kind in new[]{"tag","shelf"})
        {
            string id="created-"+kind,relation=kind=="tag"?"document_tags":"document_shelves";
            Command("shelf.create",new{id="old-"+kind,name="Old "+kind});
            Command("membership.add",new{documentId=document,kind="shelf",targetId="old-"+kind});
            object[] edits=[new{method=kind+".create",payload=new{id,name="New "+kind,color="#123456"}},
                kind=="tag"?(object)new{method="membership.add",payload=new{documentId=document,kind,targetId=id}}:
                new{method="membership.move",payload=new{documentId=document,removeIds=new[]{"old-"+kind},addIds=new[]{id}}}];
            long cursor=Cursor();
            Sql($"CREATE TRIGGER reject_assignment BEFORE INSERT ON {relation} WHEN NEW.{kind}_id='{id}' BEGIN SELECT RAISE(ABORT,'Injected assignment failure');END");
            var failure=Command("library.edit",new{edits},"failed-"+kind);
            bool Exists()=>kind=="tag"?catalog.WebSearch(new()).Tags.Any(t=>t.Id==id):catalog.WebSearch(new()).Shelves.Any(s=>s.Id==id);
            Check(!failure.GetProperty("ok").GetBoolean()&&!Exists()&&catalog.WebGet(document).Shelves.Contains("old-"+kind)&&Cursor()==cursor,"Failed "+kind+" assignment rolls back creation, prior membership changes and events");
            Sql("DROP TRIGGER reject_assignment");
            Check(Command("library.edit",new{edits},"failed-"+kind).GetRawText()==failure.GetRawText()&&!Exists(),"Rejected "+kind+" receipt replays without applying a later edit");
            var success=Command("library.edit",new{edits},"accepted-"+kind);
            var memberships=kind=="tag"?catalog.WebGet(document).Tags:catalog.WebGet(document).Shelves;
            Check(success.GetProperty("ok").GetBoolean()&&Exists()&&memberships.Contains(id)&&Cursor()==cursor+2,"Retry with a new intent commits "+kind+" creation and assignment together");
            Command(kind+".rename",new{id,expectedVersion=1,name="Later "+kind,color="#123456"});
            Check(Command("library.edit",new{edits},"accepted-"+kind).GetRawText()==success.GetRawText()&&(kind=="tag"?catalog.WebSearch(new()).Tags.Single(t=>t.Id==id).Name:catalog.WebSearch(new()).Shelves.Single(s=>s.Id==id).Name)=="Later "+kind,"Accepted "+kind+" receipt replays without undoing later changes");
        }
        var invalid=Command("library.edit",new{edits=new object[]{new{method="tag.create",payload=new{id="rollback",name="Must roll back"}},new{method="annotation.delete",payload=new{}}}});
        Check(!invalid.GetProperty("ok").GetBoolean()&&catalog.WebSearch(new()).Tags.All(t=>t.Id!="rollback"),"Compound metadata edits cannot bypass Notes access or leave earlier edits behind");
        fixture.Write("verification.json",new{checks});Console.WriteLine($"Verified {checks} maintainability checks. Artifacts: {fixture.Root}");

        void VerifySearch(Catalog store)
        {
            var writer=store.Unified?store.OpenSharedClient("app"):null;
            string folder=Path.Combine(store.DataDirectory,"pdfs");Directory.CreateDirectory(folder);
            foreach(var item in contract.RootElement.GetProperty("documents").EnumerateArray())
            {
                string path=Path.Combine(folder,item.GetProperty("filename").GetString()!);
                File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","reading.pdf"),path);
                store.Discover([new FileInfo(path)]);string id=store.FindPath(path)!.Id;
                var tags=item.GetProperty("tags").EnumerateArray().Select(t=>t.GetString()!).ToList();
                if(writer is null)store.Metadata(id,tags,[],"unread",false);
                else foreach(string tag in tags)
                {
                    var created=Send(store,writer,"tag.create",new{name=tag,color="#123456"});
                    Send(store,writer,"membership.add",new{documentId=id,kind="tag",targetId=created.GetProperty("value").GetProperty("id").GetString()});
                }
            }
            store.InitializeWebCatalog();
            foreach(var item in contract.RootElement.GetProperty("cases").EnumerateArray())
            {
                string query=item.GetProperty("query").GetString()!;
                var expected=item.GetProperty("expected").EnumerateArray().Select(x=>x.GetString()!).Order();
                Check(store.WebSearch(new(Query:query)).Books.Select(b=>b.Filename).Order().SequenceEqual(expected),(store.Unified?"Shared":"Legacy")+" search contract: "+JsonSerializer.Serialize(query));
            }
            string mode=store.Unified?"Shared":"Legacy";
            using var names=JsonDocument.Parse(File.ReadAllText(Path.Combine(SharedLibraryFixtures.Repository,"tests","fixtures","library-names.json")));
            foreach(string kind in new[]{"tag","shelf"})
            foreach(var item in names.RootElement.EnumerateArray())
            {
                string name=string.Concat(Enumerable.Repeat(item.GetProperty("character").GetString(),item.GetProperty("count").GetInt32())),id=Guid.NewGuid().ToString("N");
                bool accepted;
                if(writer is not null)accepted=Send(store,writer,kind+".create",new{id,name,color="#123456"}).GetProperty("ok").GetBoolean();
                else
                {
                    var snapshot=store.WebSearch(new());
                    try{store.WebCommit(new(snapshot.Revision,[],kind=="tag"?[..snapshot.Tags,new(id,name,"#123456")]:null,kind=="shelf"?[..snapshot.Shelves,new(id,name)]:null));accepted=true;}
                    catch(ProtocolException){accepted=false;}
                }
                var saved=store.WebSearch(new());bool present=kind=="tag"?saved.Tags.Any(tag=>tag.Id==id):saved.Shelves.Any(shelf=>shelf.Id==id);
                Check(accepted==item.GetProperty("valid").GetBoolean()&&present==accepted,$"{mode} {kind} name contract: {item.GetProperty("count")} × {item.GetProperty("character")}");
            }
            // Distinct times deliberately disagree with alphabetical order.
            var books=store.WebSearch(new()).Books.OrderBy(b=>b.Title,StringComparer.Ordinal).ToArray();
            using(var setup=SharedLibraryFixtures.Open(Path.Combine(store.DataDirectory,store.Unified?NotesMigration.StoreName:"library.db")))
            {
                for(int i=0;i<books.Length;i++)
                {
                    using var update=setup.CreateCommand();
                    update.CommandText=store.Unified?"UPDATE documents SET added_at=$added WHERE id=$id; UPDATE document_locations SET observed_mtime=$modified WHERE document_id=$id":"UPDATE books SET discovered=$added,modified=$modified WHERE id=$id";
                    update.Parameters.AddWithValue("$id",books[i].Id);update.Parameters.AddWithValue("$added",100+i);update.Parameters.AddWithValue("$modified",100+books.Length-i);update.ExecuteNonQuery();
                }
            }
            foreach(string sort in new[]{"title","added","recent"})
            {
                var expected=(sort=="added"?books.Reverse():books).Select(b=>b.Id);
                Check(store.WebSearch(new(Scope:"new",Sort:sort)).Books.Select(b=>b.Id).SequenceEqual(expected),mode+" New scope respects "+sort+" sorting");
            }
            if(writer is null)
            {
                string name=string.Concat(Enumerable.Repeat("𠀀",60));store.Metadata(books[0].Id,[name],[],"unread",false);
                Check(store.Get(books[0].Id).Tags.SequenceEqual(new[]{name}),"Legacy metadata writes retain supplementary Unicode tags");
            }
        }
    }
    static JsonElement Send(Catalog catalog,SharedClient client,string method,object payload,string? operation=null)
    {
        var fields=JsonSerializer.SerializeToElement(payload,Wire.Json).EnumerateObject().ToDictionary(p=>p.Name,p=>(object)p.Value);
        fields["operationId"]=operation??Guid.NewGuid().ToString("N");fields["writerEpoch"]=client.WriterEpoch;
        return catalog.LibraryCommand(client,method,JsonSerializer.SerializeToElement(fields,Wire.Json));
    }
}
