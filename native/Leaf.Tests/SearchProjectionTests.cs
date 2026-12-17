using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Diagnostics;
using System.Reflection;

internal static class SearchProjectionTests
{
    static SqliteConnection Connection(Catalog catalog)=>(SqliteConnection)typeof(Catalog).GetField("_db",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(catalog)!;
    static void Sql(SqliteConnection db,string sql,params (string,object)[] values){using var q=db.CreateCommand();q.CommandText=sql;foreach(var (key,value) in values)q.Parameters.AddWithValue(key,value);q.ExecuteNonQuery();}
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("search-projection");int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
        string sharedRoot=Path.Combine(fixture.Root,"shared");
        await using(var host=new LibraryHost(new(sharedRoot,null,null),_=>{}))VerifyChanges(host.Catalog,Path.Combine(sharedRoot,LibraryStore.StoreName));
        string database=Path.Combine(sharedRoot,LibraryStore.StoreName);
        {
            using var reopened=new Catalog(database);
            Connection(reopened).CreateFunction<string?,string>("leaf_search",_=>throw new Exception("An unchanged reopened projection should not rebuild text"));
            Check(reopened.WebSearch(new(Query:"Retained")).Total==1,"Reopening reuses the saved projection for existing documents");
        }

        await using(var host=new LibraryHost(new(Path.Combine(fixture.Root,"scale"),null,null),_=>{}))
        {
            var catalog=host.Catalog;var db=Connection(catalog);int normalized=0;
            db.CreateFunction<string?,string>("leaf_search",value=>{normalized++;return LibrarySearch.Normalize(value);});
            Sql(db,"""
                BEGIN;
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<20000)
                INSERT INTO documents(id,title,added_at) SELECT printf('d%05d',i),printf('Research notes and project documentation volume %05d',i),1 FROM n;
                INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,availability)
                SELECT id,id,'local_file','C:\Books\Research\Collected papers and reference documents\'||title||'.pdf',id,title||'.pdf','C:\Books\Research\Collected papers and reference documents','available' FROM documents;
                UPDATE documents SET preferred_location_id=id;
                COMMIT;
                """);
            var warm=Stopwatch.StartNew();catalog.WebSearch(new(Query:"notfound"));double prepareMs=warm.Elapsed.TotalMilliseconds;
            Check(normalized==20000,"Initial preparation normalizes each document once");normalized=0;
            var samples=new List<double>();
            foreach(string query in new[]{"notfound","project notfound","research volume"})
            {var watch=Stopwatch.StartNew();var result=catalog.WebSearch(new(Query:query));samples.Add(watch.Elapsed.TotalMilliseconds);Check(result.Total==(query=="research volume"?20000:0),"Large-library keyword search returns the correct total: "+query);}
            Check(normalized==0,"Repeated keyword searches do not normalize the document collection again");
            Check(samples.Max()<1500,"Keyword searches over 20,000 documents stay below the regression limit");
            Sql(db,"UPDATE documents SET title=title;UPDATE document_locations SET local_path=local_path");
            catalog.WebSearch(new(Query:"notfound"));Check(normalized==0,"Index refreshes that retain the same text do not invalidate the projection");
            Sql(db,"UPDATE documents SET title='更新后的中文标题' WHERE id='d00001'");
            Check(catalog.WebSearch(new(Query:"更新后")).Total==1&&normalized==1,"One title edit rebuilds only its document among 20,000 records");
            fixture.Write("performance.json",new{documents=20000,initialPreparationMs=prepareMs,keywordQueryMs=samples});
            Console.WriteLine($"Search preparation: {prepareMs:F0} ms; keyword searches: {string.Join(", ",samples.Select(ms=>ms.ToString("F0")))} ms");
        }

        fixture.Write("verification.json",new{checks});Console.WriteLine($"Verified {checks} search projection checks. Artifacts: {fixture.Root}");


        void VerifyChanges(Catalog catalog,string file)
        {
            string pdf=Path.Combine(catalog.DataDirectory,"Original.pdf");File.Copy(Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Tests","Fixtures","reading.pdf"),pdf);
            catalog.Discover([new FileInfo(pdf)]);string id=catalog.FindPath(pdf)!.Id;
            Check(catalog.WebSearch(new(Query:"Original")).Total==1,"Initial search finds the source document");
            using var external=SharedLibraryFixtures.Open(file); // No leaf_search function is registered on this writer.
                Sql(external,@"UPDATE documents SET title='新标题' WHERE id=$id;UPDATE document_locations SET local_path='C:\新目录\新文件.pdf' WHERE document_id=$id",("$id",id));
                Sql(external,"INSERT INTO tags(id,name,name_key,color_rgb) VALUES('t','旧标签','旧标签',123);INSERT INTO document_tags VALUES($id,'t')",("$id",id));
            Check(catalog.WebSearch(new(Query:"新目录 旧标签")).Total==1&&catalog.WebSearch(new(Query:"Original")).Total==0,"External title/path and tag changes invalidate the saved text atomically");
            Sql(external,"BEGIN;UPDATE tags SET name='已回滚';ROLLBACK;");
            Check(catalog.WebSearch(new(Query:"旧标签")).Total==1&&catalog.WebSearch(new(Query:"已回滚")).Total==0,"A rolled-back rename preserves the original search result");
            Sql(external,"UPDATE tags SET name='新标签',name_key='新标签' WHERE id='t'",("$id",id));
            Check(catalog.WebSearch(new(Query:"新标签")).Total==1&&catalog.WebSearch(new(Query:"旧标签")).Total==0,"Tag renames replace the old searchable name");
            Sql(external,"DELETE FROM document_tags WHERE document_id=$id",("$id",id));
            Check(catalog.WebSearch(new(Query:"新标签")).Total==0,"Removing a tag membership removes its searchable name");
                Sql(external,"INSERT INTO document_tags VALUES($id,'t')",("$id",id));catalog.WebSearch(new(Query:"新标签"));
                Sql(external,"DELETE FROM tags WHERE id='t'");
                Check(catalog.WebSearch(new(Query:"新标签")).Total==0,"Deleting a tag invalidates every affected document");
                Sql(external,@"INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,availability) VALUES('other',$id,'local_file','C:\替代目录\Other.pdf','other','Other.pdf','C:\替代目录','available');UPDATE documents SET preferred_location_id='other' WHERE id=$id",("$id",id));
                Check(catalog.WebSearch(new(Query:"替代目录")).Total==1&&catalog.WebSearch(new(Query:"新目录")).Total==0,"Changing the preferred file location updates the searchable path");
                Sql(external,"UPDATE documents SET current_revision_id=NULL,preferred_location_id=NULL WHERE id=$id;DELETE FROM document_locations WHERE document_id=$id;DELETE FROM documents WHERE id=$id",("$id",id));
            Check(catalog.WebSearch(new(Query:"新")).Total==0,"Deleted documents cannot remain in search results");
            string retained=Path.Combine(catalog.DataDirectory,"Retained.pdf");File.Copy(pdf,retained);
            catalog.Discover([new FileInfo(retained)]);catalog.WebSearch(new(Query:"Retained"));
        }
    }
}
