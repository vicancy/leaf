using Leaf.Core;
using Leaf.Shared;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class ReviewRegressionTests
{
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("review-038");fixture.Create();int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        await using(var host=new LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}
        using(var legacy=new Catalog(fixture.CurrentDatabase))
        {
            var before=legacy.WebGet("legacy-reading");legacy.WebCommit(new(legacy.WebSearch(new()).Revision,[new(before.Id,before.Tags,before.Shelves,!before.Favorite,before.Finished)]));
            Check(legacy.WebGet("legacy-reading").CoverVersion==before.CoverVersion,"Legacy metadata edits preserve the PDF cover identity");
        }
        BookmarkMigration.Prepare(fixture.Root);BookmarkMigration.Activate(fixture.Root);
        LibraryMigration.Prepare(fixture.Root);LibraryMigration.Activate(fixture.Root);
        NotesMigration.Prepare(fixture.Root);NotesMigration.Activate(fixture.Root);
        using var catalog=new Catalog(Path.Combine(fixture.Root,NotesMigration.StoreName),true);
        const string document="legacy-reading";var source=catalog.CaptureRevision(document);catalog.EnsureAnnotations(source);
        var client=catalog.OpenSharedClient("app");
        var db=(SqliteConnection)typeof(Catalog).GetField("_db",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(catalog)!;
        using(var insert=db.CreateCommand())
        {
            insert.CommandText="WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM n WHERE i<9999) INSERT INTO annotations(id,document_id,anchor_revision_id,page_index,kind,comment,geometry_json,created_at,updated_at,deleted_at) SELECT printf('scale-%05d',i),$doc,$rev,0,'note','中文','{\"point\":[100,200]}',1,1,CASE WHEN i%3=0 THEN 1 ELSE NULL END FROM n";
            insert.Parameters.AddWithValue("$doc",document);insert.Parameters.AddWithValue("$rev",source.Revision.RevisionId);insert.ExecuteNonQuery();
        }
        long Cursor(){using var q=db.CreateCommand();q.CommandText="SELECT COALESCE(MAX(sequence),0) FROM change_log";return Convert.ToInt64(q.ExecuteScalar());}
        long work=0;
        SQLitePCL.raw.sqlite3_progress_handler(db.Handle,100,_=>{work+=100;return 0;},null);
        try
        {
            var first=Json(catalog.AnnotationList(document));work=0;
            var second=Json(catalog.AnnotationList(document,first.GetProperty("after").GetString(),first.GetProperty("snapshotToken").GetString()));
            Check(second.GetProperty("items").GetArrayLength()==32&&work<10000,"A page among 10,000 Notes reads bounded SQLite work");
            long pageWork=work;work=0;
            var read=Json(catalog.AnnotationRead(document,"scale-09999",1,0));
            Check(JsonDocument.Parse(read.GetProperty("data").GetString()!).RootElement.GetProperty("id").GetString()=="scale-09999"&&work<2000,"Single Note reads use its ID without scanning the document");
            var ids=new HashSet<string>();int deleted=0;string? after=null,snapshot=null;
            do
            {
                var page=Json(catalog.AnnotationList(document,after,snapshot));snapshot=page.GetProperty("snapshotToken").GetString();
                foreach(var note in page.GetProperty("items").EnumerateArray())
                {CheckUnique(note.GetProperty("id").GetString()!);if(note.GetProperty("deleted").GetBoolean())deleted++;}
                after=page.GetProperty("after").GetString();
            }while(after is not null);
            void CheckUnique(string id){if(!ids.Add(id))throw new Exception("Repeated Note in paginated result: "+id);}
            Check(ids.Count==catalog.Annotations(document).Count&&ids.Contains("scale-09999")&&deleted>=3334,"Pagination returns every Note and tombstone once, including the final page");
            fixture.Write("pagination.json",new{pageSqliteSteps=pageWork,notes=ids.Count,deleted});
        }
        finally{SQLitePCL.raw.sqlite3_progress_handler(db.Handle,0,null!,null);}

        JsonElement Update(string operation,long version,string comment)=>Json(new{operationId=operation,writerEpoch=client.WriterEpoch,documentId=document,id="scale-00001",expectedVersion=version,changes=new{comment}});
        var oldPage=Json(catalog.AnnotationList(document));var command=Update("accepted",1,"updated");
        var accepted=catalog.LibraryCommand(client,"annotation.update",command);
        Check(accepted.GetProperty("ok").GetBoolean()&&catalog.LibraryCommand(client,"annotation.update",command).GetRawText()==accepted.GetRawText(),"Notes retry returns the original accepted receipt");
        bool stale=false;try{catalog.AnnotationList(document,oldPage.GetProperty("after").GetString(),oldPage.GetProperty("snapshotToken").GetString());}catch(ProtocolException e){stale=e.Code==ErrorCode.ResyncRequired;}
        Check(stale,"A changed document rejects the previous pagination snapshot");
        bool reused=false;try{catalog.LibraryCommand(client,"annotation.update",Update("accepted",2,"other"));}catch(ProtocolException e){reused=e.Code==ErrorCode.InvalidRequest;}
        Check(reused,"A command identity cannot be reused for a different intent");
        long cursor=Cursor();
        var noOp=catalog.LibraryCommand(client,"annotation.update",Update("no-op",2,"updated"));
        Check(noOp.GetProperty("value").GetProperty("version").GetInt64()==2&&Cursor()==cursor&&catalog.SharedReceipt(client,client.WriterEpoch,"no-op") is not null,"No-op commands retain a receipt without advancing versions or events");
        void Sql(string sql){using var q=db.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
        Sql("CREATE TEMP TRIGGER fail_event BEFORE INSERT ON change_log BEGIN SELECT RAISE(ABORT,'Injected event failure');END");
        var rejectedCommand=Update("rejected",2,"must roll back");var rejected=catalog.LibraryCommand(client,"annotation.update",rejectedCommand);
        Sql("DROP TRIGGER fail_event");
        Check(!rejected.GetProperty("ok").GetBoolean()&&catalog.LibraryCommand(client,"annotation.update",rejectedCommand).GetRawText()==rejected.GetRawText()&&Cursor()==cursor,"Failed events roll back Notes and replay their rejected receipt");
        Sql("CREATE TEMP TRIGGER fail_receipt BEFORE INSERT ON operation_receipts BEGIN SELECT RAISE(ABORT,'Injected receipt failure');END");
        bool rolledBack=false;try{catalog.LibraryCommand(client,"annotation.update",Update("receipt-failed",2,"must also roll back"));}catch(SqliteException){rolledBack=true;}
        Sql("DROP TRIGGER fail_receipt");
        var retained=JsonDocument.Parse(Json(catalog.AnnotationRead(document,"scale-00001",2,0)).GetProperty("data").GetString()!).RootElement;
        Check(rolledBack&&retained.GetProperty("comment").GetString()=="updated"&&Cursor()==cursor&&catalog.SharedReceipt(client,client.WriterEpoch,"receipt-failed") is null,"Receipt failure rolls back the Note and event atomically");
        foreach(string value in new[]{new string('a',101),""})
        {
            foreach(string method in new[]{"bookmark.create","tag.create","annotation.create"})
            {
                bool invalid=false;try
                {
                    var args=Json(new{operationId="invalid",writerEpoch=value});
                    if(method.StartsWith("bookmark"))catalog.SharedBookmarkCommand(client,method,args);else catalog.LibraryCommand(client,method,args);
                }catch(ProtocolException e){invalid=e.Code==ErrorCode.InvalidRequest;}
                Check(invalid,method+" uses the same writer identity validation");
            }
        }
        foreach(string character in new[]{"😀","𠀀","中","a"})
        {
            string name=string.Concat(Enumerable.Repeat(character,60));
            var created=catalog.LibraryCommand(client,"tag.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,name,color="#315bdc"}));
            var tooLong=catalog.LibraryCommand(client,"tag.create",Json(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,name=name+character,color="#315bdc"}));
            Check(created.GetProperty("ok").GetBoolean()&&!tooLong.GetProperty("ok").GetBoolean(),"Tag commands accept exactly 60 code points: "+character);
        }
        var cover=catalog.WebGet(document).CoverVersion;
        var metadata=catalog.LibraryCommand(client,"document.patchMetadata",Json(new{operationId="favorite",writerEpoch=client.WriterEpoch,documentId=document,expectedVersion=catalog.WebGet(document).MetadataVersion,changes=new{favorite=false}}));
        Check(metadata.GetProperty("ok").GetBoolean()&&catalog.WebGet(document).CoverVersion==cover,"Shared metadata edits preserve cover identity");
        string path=Path.Combine(fixture.PdfRoot,"reading.pdf");File.AppendAllText(path,"\n% revised PDF\n");catalog.Discover([new FileInfo(path)]);
        Check(catalog.WebGet(document).CoverVersion!=cover&&catalog.WebSearch(new()).Books.Single(b=>b.Id==document).CoverVersion==catalog.WebGet(document).CoverVersion,"PDF file changes invalidate covers consistently in detail and search results");
        fixture.Write("results.json",new{checks});Console.WriteLine($"Verified {checks} review regression checks. Artifacts: {fixture.Root}");
        await ReviewFixTests.Run();
        await MaintainabilityTests.Run();
        await SearchProjectionTests.Run();
    }
}
