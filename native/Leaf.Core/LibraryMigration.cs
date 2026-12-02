using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record LibraryMigrationPlan(string LibraryId,string SourceStore,string SourceHash,string Backup,bool Prepared,int Documents,int Unresolved);
public static class LibraryMigration
{
    public const string StoreName="library-unified.db";
    public static object SourceStatus(string directory)
    {
        string path=Path.Combine(directory,"library-migration.json");
        if(!File.Exists(path))return new{status="unavailable",message="The migration plan is unavailable; the current store remains authoritative."};
        var plan=JsonSerializer.Deserialize<LibraryMigrationPlan>(File.ReadAllText(path))!;
        return new{metadata=BookmarkMigration.CheckFrozenSource(directory,plan.SourceStore,plan.SourceHash),legacy=BookmarkMigration.SourceStatus(directory)};
    }
    public static LibraryMigrationPlan Prepare(string directory)
    {
        directory=Path.GetFullPath(directory);using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("Prepare shared Bookmarks first.");string planPath=Path.Combine(directory,"library-migration.json");
        if(manifest.Schema>=7)return JsonSerializer.Deserialize<LibraryMigrationPlan>(File.ReadAllText(planPath))!;
        if(manifest.Schema!=6)throw new InvalidDataException("Activate shared Bookmarks before preparing the unified library.");
        string backup=LegacyStore.Backup(Path.Combine(directory,manifest.Store)),hash=Hash(backup),target=Path.Combine(directory,StoreName);
        if(File.Exists(target)){var prior=JsonSerializer.Deserialize<LibraryMigrationPlan>(File.ReadAllText(planPath))!;if(prior.SourceHash!=hash||prior.LibraryId!=manifest.LibraryId)throw new InvalidDataException("The migration source changed; retain this work copy and prepare a fresh isolated copy.");}
        else File.Copy(backup,target);
        var plan=new LibraryMigrationPlan(manifest.LibraryId,manifest.Store,hash,backup,false,0,0);File.WriteAllText(planPath,JsonSerializer.Serialize(plan));
        using(var catalog=new Catalog(target,true)){catalog.PrepareReadingAnchors();catalog.CreateUnifiedSchema();plan=plan with{Prepared=true,Documents=catalog.DocumentCount(),Unresolved=catalog.MigrationCounts().Unresolved};catalog.SetSetting("libraryMigrationSource",hash);catalog.SetSetting("minimumWriter",LegacyStore.WriterVersion);}
        Verify(target);File.WriteAllText(planPath,JsonSerializer.Serialize(plan,new JsonSerializerOptions{WriteIndented=true}));return plan;
    }
    public static LibraryMigrationPlan Activate(string directory)
    {
        directory=Path.GetFullPath(directory);using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)!;var plan=JsonSerializer.Deserialize<LibraryMigrationPlan>(File.ReadAllText(Path.Combine(directory,"library-migration.json")))!;
        if(manifest.Schema>=7)return plan;
        if(!plan.Prepared||manifest.LibraryId!=plan.LibraryId||manifest.Store!=plan.SourceStore||Hash(LegacyStore.Backup(Path.Combine(directory,manifest.Store)))!=plan.SourceHash)throw new InvalidDataException("The prepared source no longer matches this library.");
        using(var catalog=new Catalog(Path.Combine(directory,StoreName),true))if(catalog.Setting("libraryMigrationSource")!=plan.SourceHash)throw new InvalidDataException("Migration identity mismatch.");
        Verify(Path.Combine(directory,StoreName));string path=Path.Combine(directory,LegacyStore.ManifestName),temporary=path+".switch-"+Guid.NewGuid().ToString("N");File.WriteAllText(temporary,JsonSerializer.Serialize(new LibraryManifest(plan.LibraryId,7,StoreName,LegacyStore.WriterVersion,"Library")));File.Move(temporary,path,true);return plan;
    }
    static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    static void Verify(string path){using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var q=db.CreateCommand();q.CommandText="PRAGMA integrity_check";if((string?)q.ExecuteScalar()!="ok")throw new InvalidDataException("Unified store integrity check failed.");q.CommandText="PRAGMA foreign_key_check";using var rows=q.ExecuteReader();if(rows.Read())throw new InvalidDataException("Unified store references are invalid.");}
}

public sealed partial class Catalog
{
    public bool Unified {get;private set;}
    internal void PrepareReadingAnchors()
    {
        if(Unified)return;
        foreach(string id in Strings("SELECT id FROM books WHERE last_opened>0 AND recycled=0 AND missing=0 AND id NOT IN(SELECT document_id FROM document_heads)"))
        {
            var book=Get(id);var file=new FileInfo(book.Path);
            if(!file.Exists||file.Length!=book.Size||file.LastWriteTimeUtc.Ticks!=book.Modified)continue;
            try{CaptureRevision(id);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or PdfPasswordRequiredException or Leaf.Shared.ProtocolException){}
        }
    }
    public int DocumentCount(){lock(_gate)return Convert.ToInt32(Scalar("SELECT count(*) FROM documents"));}
    internal void CreateUnifiedSchema()
    {
        lock(_gate)
        {
            if(Unified)return;
            foreach(var command in _bookmarkSql.Values)command.Dispose();_bookmarkSql.Clear();
            Execute("PRAGMA foreign_keys=OFF");
            using var tx=_db.BeginTransaction();
            try
            {
                string[] tables=["books","document_revisions","bookmarks","document_heads","document_associations","tags","shelves","book_shelves","ui_tags","ui_shelves","roots"];
                foreach(string table in tables)
                {
                    foreach(string name in Strings("SELECT name FROM sqlite_master WHERE type='trigger' AND tbl_name=$table",("$table",table)))Execute("DROP TRIGGER \""+name+"\"");
                    foreach(string name in Strings("SELECT name FROM sqlite_master WHERE type='index' AND sql IS NOT NULL AND tbl_name=$table",("$table",table)))Execute("DROP INDEX \""+name+"\"");
                    Execute("ALTER TABLE "+table+" RENAME TO previous_"+table);
                }
                using(var resource=new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream("Leaf.Core.LibrarySchema.sql")!))Execute(resource.ReadToEnd());
                RegisterMigrationSource("library-metadata","{\"schema\":7,\"source\":\"verified R2 backup\"}");
                var books=Rows("SELECT id,path,name,size,modified,identity,status,favorite,missing,online,page,pages,last_opened,discovered,is_new,ignored,recycled FROM previous_books");
                foreach(var b in books)
                {
                    string id=(string)b[0],path=(string)b[1],location="location-"+id;string? identity=b[5] as string??FileIdentity(path);string[]? parts=identity?.Split(':');
                    Execute("INSERT INTO documents(id,title,status,favorite,ignored,added_at,deleted_at) VALUES($id,$title,$status,$favorite,$ignored,$added,$deleted)",("$id",id),("$title",Path.GetFileNameWithoutExtension((string)b[2])),("$status",b[6]),("$favorite",b[7]),("$ignored",Convert.ToInt64(b[15])==1?1:0),("$added",b[13]),("$deleted",Convert.ToInt64(b[16])==1?Now:null));
                    Execute("INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,volume_key,file_key,observed_size,observed_mtime,availability) VALUES($id,$doc,'local_file',$path,$key,$name,$folder,$volume,$file,$size,$modified,$availability)",("$id",location),("$doc",id),("$path",path),("$key",LocationPathKey(path)),("$name",b[2]),("$folder",Path.GetDirectoryName(path)??""),("$volume",parts?.FirstOrDefault()),("$file",parts is {Length:>1}?parts[1]:null),("$size",Convert.ToInt64(b[3])<0?null:b[3]),("$modified",b[4]),("$availability",Convert.ToInt64(b[8])!=0?"missing":Convert.ToInt64(b[9])!=0?"cloud_only":"available"));
                    Execute("UPDATE documents SET preferred_location_id=$loc WHERE id=$id",("$loc",location),("$id",id));
                    if(Convert.ToInt64(b[14])==0)Execute("INSERT INTO discovery_seen VALUES($id,$now)",("$id",id),("$now",Now));
                }
                // Root revisions precede compatible descendants; their identity/order is retained.
                var revisions=Rows("SELECT id,document_id,sha256,byte_length,page_count,parent_revision_id,anchor_epoch_revision_id,created_at FROM previous_document_revisions ORDER BY created_at,id");
                foreach(var r in revisions)Execute("INSERT INTO document_revisions VALUES($id,$doc,$hash,$size,$pages,$parent,$epoch,$cause,$now)",("$id",r[0]),("$doc",r[1]),("$hash",Convert.FromHexString((string)r[2])),("$size",r[3]),("$pages",r[4]),("$parent",r[5]),("$epoch",r[6]),("$cause",Equals(r[0],r[6])?"external":"leaf_annotations"),("$now",r[7]));
                Execute("INSERT INTO bookmarks SELECT * FROM previous_bookmarks;UPDATE documents SET current_revision_id=(SELECT revision_id FROM previous_document_heads WHERE document_id=documents.id);UPDATE document_locations SET observed_revision_id=(SELECT current_revision_id FROM documents WHERE id=document_id);");
                foreach(var b in books)
                {
                    string id=(string)b[0];string? revision=Scalar("SELECT current_revision_id FROM documents WHERE id=$id",("$id",id)) as string;
                    int page=Convert.ToInt32(b[10])-1;
                    if(revision is not null&&page>=0&&page<Convert.ToInt32(Scalar("SELECT page_count FROM document_revisions WHERE id=$rev",("$rev",revision))))Execute("INSERT INTO reading_state VALUES($id,$rev,$page,0,'migration',0,$first,$last,$now)",("$id",id),("$rev",revision),("$page",page),("$first",b[12]),("$last",b[12]),("$now",Now));
                    else if(Convert.ToInt64(b[12])>0)MigrationIssue("progress:"+id,id,"The prior reading position has no verified source page.",new{page=page+1,lastOpened=b[12]});
                }
                MigrateTaxonomy("tag");MigrateTaxonomy("shelf");
                foreach(var root in Rows("SELECT path,excluded FROM previous_roots"))Execute("INSERT INTO scan_roots VALUES($id,$path,$key,$mode,1)",("$id",NewId()),("$path",root[0]),("$key",LocationPathKey((string)root[0])),("$mode",Convert.ToInt64(root[1])==1?"exclude":"include"));
                Execute("CREATE TABLE document_associations(namespace TEXT NOT NULL,legacy_id TEXT NOT NULL,document_id TEXT NOT NULL REFERENCES documents(id),sha256 TEXT NOT NULL,PRIMARY KEY(namespace,legacy_id));INSERT INTO document_associations SELECT * FROM previous_document_associations;");
                foreach(string table in tables)Execute("DROP TABLE previous_"+table);
                Execute(CompatibilityViews);SetSetting("nameKeyVersion","Unicode-15.1-full-fold-NFC-v1");Execute("PRAGMA user_version=7");tx.Commit();Unified=true;
            }
            finally{if(!Unified)tx.Rollback();Execute("PRAGMA foreign_keys=ON");}
        }
    }
    List<object[]> Rows(string sql,params (string,object?)[] args){using var c=Command(sql,args);using var r=c.ExecuteReader();var rows=new List<object[]>();while(r.Read()){var values=new object[r.FieldCount];r.GetValues(values);rows.Add(values);}return rows;}
    void MigrationIssue(string id,string? document,string reason,object raw)=>Execute("INSERT OR IGNORE INTO migration_items VALUES('library-metadata',$id,$doc,NULL,'unresolved',$reason,$raw)",("$id",id),("$doc",document),("$reason",reason),("$raw",JsonSerializer.Serialize(raw)));
    void MigrateTaxonomy(string kind)
    {
        string table=kind=="tag"?"tags":"shelves",previous=kind=="tag"?"previous_ui_tags":"previous_ui_shelves",relations=kind=="tag"?"previous_tags":"previous_book_shelves",target=kind=="tag"?"document_tags":"document_shelves",key=kind+"_id";
        foreach(var row in Rows("SELECT * FROM "+previous))
        {
            string id=(string)row[0],name=(string)row[1],nameKey=NameKey.Create(name);
            var members=Rows("SELECT book_id FROM "+relations+" WHERE name='"+name.Replace("'","''")+"'").Select(r=>(string)r[0]).ToArray();
            if(Scalar("SELECT id FROM "+table+" WHERE name_key=$key",("$key",nameKey)) is string){MigrationIssue(kind+":"+id,null,"Names collide under the library's Unicode rule. Choose a distinct name before restoring these relations.",new{kind,id,name,members,color=kind=="tag"?row[2]:null});continue;}
            Execute("INSERT INTO "+table+(kind=="tag"?"(id,name,name_key,color_rgb) VALUES($id,$name,$key,$color)":"(id,name,name_key) VALUES($id,$name,$key)"),("$id",id),("$name",name),("$key",nameKey),("$color",kind=="tag"?Convert.ToInt32(((string)row[2]).TrimStart('#'),16):0));
            foreach(string document in members)Execute("INSERT INTO "+target+" VALUES($doc,$id)",("$doc",document),("$id",id));
        }
    }
    const string CompatibilityViews="""
        CREATE VIEW document_heads AS SELECT id AS document_id,current_revision_id AS revision_id FROM documents WHERE current_revision_id IS NOT NULL;
        CREATE VIEW roots AS SELECT path,mode='exclude' AS excluded FROM scan_roots;
        CREATE VIEW books AS SELECT d.id,COALESCE(l.local_path,'') AS path,l.file_name AS name,COALESCE(l.observed_size,-1) AS size,COALESCE(l.observed_mtime,0) AS modified,
          CASE WHEN l.file_key IS NULL THEN NULL ELSE l.volume_key||':'||l.file_key END AS identity,d.status,d.favorite,l.availability IN('missing','inaccessible') AS missing,l.availability='cloud_only' AS online,
          COALESCE(r.page_index+1,1) AS page,COALESCE(v.page_count,0) AS pages,COALESCE(r.last_opened_at,0) AS last_opened,l.folder,d.deleted_at IS NOT NULL AS recycled,d.added_at AS discovered,
          s.document_id IS NULL AND COALESCE(r.first_opened_at,0)=0 AS is_new,d.ignored
          FROM documents d LEFT JOIN document_locations l ON l.id=d.preferred_location_id LEFT JOIN reading_state r ON r.document_id=d.id LEFT JOIN document_revisions v ON v.id=d.current_revision_id LEFT JOIN discovery_seen s ON s.document_id=d.id;
        """;
}
