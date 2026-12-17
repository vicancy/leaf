using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

// These are synthetic inputs, never a copy of the user's library.
internal sealed class SharedLibraryFixtures
{
    public string Root { get; }
    public string PdfRoot => Path.Combine(Root,"pdfs");
    public string CurrentDatabase => Path.Combine(Root,LibraryStore.StoreName);
    public static string Repository => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented=true };
    public SharedLibraryFixtures(string name)
    {
        Root=Path.Combine(Repository,".qa","shared-library",name+"-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(PdfRoot);
    }
    public void Create(bool automatic=false)
    {
        foreach(var name in new[]{"reading.pdf","mixed-pages.pdf","scanned.pdf","long-document.pdf","encrypted.pdf"})
            File.Copy(Path.Combine(Repository,"native","Leaf.Tests","Fixtures",name),Path.Combine(PdfRoot,name));
        // Same filename and identical bytes still represent independent documents.
        Directory.CreateDirectory(Path.Combine(PdfRoot,"copy"));
        File.Copy(Path.Combine(PdfRoot,"reading.pdf"),Path.Combine(PdfRoot,"copy","reading.pdf"));
        WriteGeometryPdf(Path.Combine(PdfRoot,"geometry.pdf"));
        using(var source=new PdfDocument(Path.Combine(PdfRoot,"mixed-pages.pdf")))
            File.WriteAllBytes(Path.Combine(PdfRoot,"existing-notes.pdf"),source.ExportCanonical([
                new("original-note",0,"note",new(Point:[100,260]),"原有批注：保留","","#315bdc"),
                new("original-region",1,"region",new(Quad:[[70,210],[120,210],[70,170],[120,170]]),"区域批注","","#edc74c")],[]));
        using(var catalog=new Catalog(CurrentDatabase))
        {
            catalog.SetSetting("discoveryScope","folders");
            catalog.SetSetting("notesAutoWriteback",automatic?"true":"false");
            catalog.AddRoot(PdfRoot);
            var files=new Dictionary<string,string> { ["reading"]="reading.pdf",["copy"]="copy/reading.pdf",["missing"]="missing.pdf",["scan"]="scanned.pdf",["mixed"]="mixed-pages.pdf" };
            using var db=Open(CurrentDatabase);
            foreach(var (id,relative) in files)
            {
                var f=new FileInfo(Path.Combine(PdfRoot,relative));
                Execute(db,"INSERT INTO documents(id,title,added_at) VALUES($id,$name,1)",("$id",id),("$name",Path.GetFileNameWithoutExtension(f.Name)));
                Execute(db,"INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,availability) VALUES($id,$id,'local_file',$path,$key,$name,$folder,$status)",("$id",id),("$path",f.FullName),("$key",Catalog.LocationPathKey(f.FullName)),("$name",f.Name),("$folder",f.DirectoryName!),("$status",f.Exists?"available":"missing"));
                Execute(db,"UPDATE documents SET preferred_location_id=$id WHERE id=$id",("$id",id));
                if(!f.Exists)continue;
                catalog.Discover([f]);
                catalog.EnsureAnnotations(catalog.CaptureRevision(id));
            }
            catalog.SetMetadata("reading",["中文"],["Research"],"reading",true);
            catalog.SetPage("reading",2);
            catalog.BookmarkPage("reading",1,"开篇","第一行\n第二行");
            catalog.BookmarkPage("reading",2,"Same name","kept");
        }
        LibraryStore.Publish(Root);
        AssertIsolated(CurrentDatabase);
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
