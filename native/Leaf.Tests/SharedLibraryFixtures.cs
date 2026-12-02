using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

// These are synthetic legacy inputs, never a copy of the user's library.
internal sealed class SharedLibraryFixtures
{
    public string Root { get; }
    public string PdfRoot => Path.Combine(Root,"pdfs");
    public string LegacyDatabase => Path.Combine(Root,"legacy-v1.db");
    public string CurrentDatabase => Path.Combine(Root,"library.db");
    public static string Repository => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented=true };
    public SharedLibraryFixtures(string name)
    {
        Root=Path.Combine(Repository,".qa","shared-library",name+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(PdfRoot);
    }
    public void Create()
    {
        foreach(var name in new[]{"reading.pdf","mixed-pages.pdf","scanned.pdf","long-document.pdf","encrypted.pdf"})
            File.Copy(Path.Combine(Repository,"native","Leaf.Tests","Fixtures",name),Path.Combine(PdfRoot,name));
        // Same filename and identical bytes still represent independent documents.
        Directory.CreateDirectory(Path.Combine(PdfRoot,"copy"));
        File.Copy(Path.Combine(PdfRoot,"reading.pdf"),Path.Combine(PdfRoot,"copy","reading.pdf"));
        WriteGeometryPdf(Path.Combine(PdfRoot,"geometry.pdf"));
        using(var source=new PdfDocument(Path.Combine(PdfRoot,"mixed-pages.pdf")))
            File.WriteAllBytes(Path.Combine(PdfRoot,"existing-notes.pdf"),source.Export([
                new("original-note",1,1,"#315bdc",2,[new(.2,.3,.025,.025)],[],"原有批注：保留"),
                new("original-region",2,9,"#edc74c",2,[new(.15,.2,.3,.15)],[],"区域批注",Region:true)],[]));
        using(var db=Open(LegacyDatabase))
        {
            // Frozen v1-shaped schema predating folder/discovery/recycle fields.
            // This is a regression fixture, not proof of a released v1 binary's schema.
            Execute(db,"""
                PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;
                CREATE TABLE books(id TEXT PRIMARY KEY,path TEXT NOT NULL UNIQUE COLLATE NOCASE,name TEXT NOT NULL,size INTEGER NOT NULL,modified INTEGER NOT NULL,identity TEXT,status TEXT NOT NULL DEFAULT 'unread',favorite INTEGER NOT NULL DEFAULT 0,missing INTEGER NOT NULL DEFAULT 0,online INTEGER NOT NULL DEFAULT 0,page INTEGER NOT NULL DEFAULT 1,pages INTEGER NOT NULL DEFAULT 0,last_opened INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE shelves(name TEXT PRIMARY KEY COLLATE NOCASE);
                CREATE TABLE book_shelves(book_id TEXT REFERENCES books(id) ON DELETE CASCADE,name TEXT REFERENCES shelves(name) ON DELETE CASCADE,PRIMARY KEY(book_id,name));
                CREATE TABLE tags(book_id TEXT REFERENCES books(id) ON DELETE CASCADE,name TEXT COLLATE NOCASE,PRIMARY KEY(book_id,name));
                CREATE TABLE roots(path TEXT PRIMARY KEY COLLATE NOCASE,excluded INTEGER NOT NULL DEFAULT 0);
                CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
                PRAGMA user_version=1;
                """);
            var files=new Dictionary<string,string> { ["legacy-reading"]="reading.pdf",["legacy-copy"]="copy/reading.pdf",["legacy-missing"]="missing.pdf",["legacy-corrupt"]="scanned.pdf",["legacy-duplicate-page"]="mixed-pages.pdf" };
            foreach(var (id,relative) in files)
            {
                var file=new FileInfo(Path.Combine(PdfRoot,relative));
                Execute(db,"INSERT INTO books(id,path,name,size,modified,missing,page,pages,last_opened,favorite,status) VALUES($id,$path,$name,$size,0,$missing,2,4,1730000000000,1,'reading')",
                    ("$id",id),("$path",file.FullName),("$name",file.Name),("$size",file.Exists?file.Length:0),("$missing",file.Exists?0:1));
            }
            Execute(db,"INSERT INTO roots VALUES($path,0)",("$path",PdfRoot));
            Execute(db,"INSERT INTO shelves VALUES('Research'); INSERT INTO tags VALUES('legacy-reading','中文'); INSERT INTO book_shelves VALUES('legacy-reading','Research');");
            Set(db,"discoveryScope","folders");
            Set(db,"bookmarks:legacy-reading","[{\"Page\":1,\"Title\":\"开篇\",\"Note\":\"第一行\\n第二行\"},{\"Page\":2,\"Title\":\"Same name\",\"Note\":\"kept\"}]");
            Set(db,"bookmarks:legacy-missing","[{\"Page\":9,\"Title\":\"Missing source\",\"Note\":\"Do not discard\"}]");
            Set(db,"bookmarks:legacy-corrupt","[{broken JSON");
            Set(db,"bookmarks:legacy-duplicate-page","[{\"Page\":1,\"Title\":\"First\",\"Note\":\"A\"},{\"Page\":1,\"Title\":\"Second\",\"Note\":\"B\"}]");
            Set(db,"webDraft:legacy-reading","{\"id\":\"legacy-reading\",\"marks\":[{\"id\":\"note-1\",\"page\":1,\"type\":\"note\",\"point\":[0.2,0.3],\"comment\":\"未写入 PDF\"}],\"version\":\"0\",\"size\":0}");
            Set(db,"webDraft:legacy-corrupt","{broken draft");
            Set(db,"draft:legacy-reading","[{\"Id\":\"old-native\",\"Page\":1,\"Kind\":1,\"Text\":\"旧资产保留\"}]");
            using var target=Open(CurrentDatabase);db.BackupDatabase(target);
        }
        using(var catalog=new Catalog(CurrentDatabase)){catalog.InitializeWebCatalog();}
        var browserId="url-https://example.invalid/paper.pdf";
        var browser=new Dictionary<string,string>
        {
            ["leaf-library-v1"]=JsonSerializer.Serialize(new {version=1,revision=7,
                books=new[]{new {id=browserId,title="reading",filename="reading.pdf",sourceUrl="https://example.invalid/paper.pdf",page=2,pages=4,tags=new[]{"Research"},shelves=new[]{"s1"}}},
                tags=new[]{new{id="t1",name="Research",color="#e9e1ce"},new{id="t2",name="research",color="#315bdc"}},
                shelves=new[]{new{id="s1",name="Research"},new{id="s2",name="research"}}}),
            ["leaf-bookmarks-"+browserId]="[{\"page\":1,\"title\":\"Browser same-page\",\"note\":\"conflicts with native page 1\"}]",
            ["leaf-bookmarks-missing"]="[{\"page\":3,\"title\":\"No stored file\",\"note\":\"keep\"}]",
            ["leaf-bookmarks-corrupt"]="[{broken JSON",
            ["leaf-bookmarks-duplicate"]="[{\"page\":1,\"title\":\"A\",\"note\":\"\"},{\"page\":1,\"title\":\"B\",\"note\":\"\"}]",
            ["leaf-draft-"+browserId]="[{\"id\":\"browser-note\",\"page\":1,\"type\":\"note\",\"point\":[120,450],\"comment\":\"PDF user-space coordinates\"}]",
            ["leaf-draft-corrupt"]="{broken draft"
        };
        Write("browser-storage.json",browser);
        Write("expected.json",new {
            fixtureVersion=1,legacySchemaVersion=1,currentSchemaVersion=5,
            sourceNamespace="synthetic-native-v1",documentId="legacy-reading",pageIndex=0,title="开篇",note="第一行\n第二行",
            browserNamespace="synthetic-browser-profile-1",browserId,
            associationCandidate="legacy-reading",automaticAssociation=false,
            unresolved=new[]{"legacy-missing: unavailable source and page 9","legacy-corrupt: invalid bookmarks and draft JSON","legacy-duplicate-page: both entries retained for resolution","browser: Research/research name collisions","browser: page 1 collision requires a decision"},
            independentCopy="legacy-copy",scanRoot=PdfRoot,
            files=Directory.GetFiles(PdfRoot,"*.pdf",SearchOption.AllDirectories).Select(path=>new {path=Path.GetRelativePath(Root,path),sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))})
        });
        AssertIsolated(LegacyDatabase);AssertIsolated(CurrentDatabase);
    }
    public void AssertIsolated(string database)
    {
        using var db=Open(database);using var query=db.CreateCommand();
        query.CommandText="SELECT path FROM books UNION ALL SELECT path FROM roots";
        using var rows=query.ExecuteReader();
        while(rows.Read())
        {
            var path=Path.GetFullPath(rows.GetString(0));
            if(!Catalog.Within(path,PdfRoot))throw new InvalidDataException("Fixture path escapes isolated PDF root: "+path);
            for(var dir=new DirectoryInfo(Path.GetDirectoryName(path)!);dir is not null&&Catalog.Within(dir.FullName,Root);dir=dir.Parent)
                if(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Fixture cannot use a reparse point.");
            if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Fixture PDF cannot be a link.");
        }
    }
    public void Write(string file,object value)=>File.WriteAllText(Path.Combine(Root,file),JsonSerializer.Serialize(value,Json));
    public string CreateLargePdf(bool incompressible=false)
    {
        string path=Path.Combine(PdfRoot,"image-heavy.pdf");const int pages=32;
        using var output=File.Create(path);var offsets=new List<long>{0};
        void Text(string value)=>output.Write(System.Text.Encoding.ASCII.GetBytes(value));
        void Object(int id,string value){offsets.Add(output.Position);Text($"{id} 0 obj\n{value}\nendobj\n");}
        Text("%PDF-1.7\n");Object(1,"<< /Type /Catalog /Pages 2 0 R >>");
        Object(2,$"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ',Enumerable.Range(0,pages).Select(i=>$"{3+i*3} 0 R"))}] >>");
        for(int i=0;i<pages;i++)
        {
            int page=3+i*3;Object(page,$"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /XObject << /Im {page+2} 0 R >> >> /Contents {page+1} 0 R >>");
            const string content="q 500 0 0 700 50 50 cm /Im Do Q\n";Object(page+1,$"<< /Length {content.Length} >>\nstream\n{content}endstream");
            var pixels=new byte[512*512*3];
            if(incompressible)new Random(1729+i).NextBytes(pixels);
            else for(int n=0;n<pixels.Length;n++)pixels[n]=(byte)((n*31+i*17)%251);
            offsets.Add(output.Position);Text($"{page+2} 0 obj\n<< /Type /XObject /Subtype /Image /Width 512 /Height 512 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {pixels.Length} >>\nstream\n");output.Write(pixels);Text("\nendstream\nendobj\n");
        }
        long xref=output.Position;Text($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");foreach(long offset in offsets.Skip(1))Text($"{offset:0000000000} 00000 n \n");
        Text($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");return path;
    }
    public static SqliteConnection Open(string path){var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();return db;}
    public static void Execute(SqliteConnection db,string sql,params (string,object)[] args){using var cmd=db.CreateCommand();cmd.CommandText=sql;foreach(var(key,value)in args)cmd.Parameters.AddWithValue(key,value);cmd.ExecuteNonQuery();}
    static void Set(SqliteConnection db,string key,string value)=>Execute(db,"INSERT INTO settings VALUES($key,$value)",("$key",key),("$value",value));
    internal static void WriteGeometryPdf(string path,bool inherited=false)
    {
        var objects=new List<string> {"<< /Type /Catalog /Pages 2 0 R >>",inherited?"<< /Type /Pages /Kids [4 0 R 6 0 R 8 0 R 10 0 R] /Count 4 /MediaBox [-200 -100 600 800] /CropBox [-120 -60 500 740] /Rotate 270 /UserUnit 99 >>":"<< /Type /Pages /Kids [4 0 R 6 0 R 8 0 R 10 0 R] /Count 4 >>","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"};
        for(int i=0;i<4;i++)
        {
            int page=objects.Count+1;
            string attributes=inherited?(i==0?"/UserUnit 13 0 R":$"/Rotate {i*90} /UserUnit 13 0 R"):$"/MediaBox [-20 -10 600 800] /CropBox [30 40 570 740] /Rotate {i*90} /UserUnit 2";
            objects.Add($"<< /Type /Page /Parent 2 0 R {attributes} /Resources << /Font << /F1 3 0 R >> >> /Contents {page+1} 0 R /Annots [12 0 R] >>");
            const string stream="BT /F1 18 Tf 70 650 Td (CropBox and UserUnit fixture) Tj ET\n0.2 0.3 0.7 RG 70 100 350 500 re S\n";
            objects.Add($"<< /Length {stream.Length} >>\nstream\n{stream}endstream");
        }
        objects.Add("<< /Type /Annot /Subtype /Stamp /Rect [90 400 190 440] /Name /Draft /Contents (Unknown stamp must survive) /NM (third-party-stamp) >>");
        if(inherited)objects.Add("1.5");
        using var output=File.Create(path);using var writer=new StreamWriter(output,System.Text.Encoding.ASCII,1024,leaveOpen:true){NewLine="\n"};
        writer.Write("%PDF-1.7\n");writer.Flush();var offsets=new List<long>{0};
        for(int i=0;i<objects.Count;i++){offsets.Add(output.Position);writer.Write($"{i+1} 0 obj\n{objects[i]}\nendobj\n");writer.Flush();}
        long xref=output.Position;writer.Write($"xref\n0 {objects.Count+1}\n0000000000 65535 f \n");
        foreach(long offset in offsets.Skip(1))writer.Write($"{offset:0000000000} 00000 n \n");
        writer.Write($"trailer\n<< /Size {objects.Count+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
}
