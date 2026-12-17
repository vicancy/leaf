using Microsoft.Data.Sqlite;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Leaf.Core;

public sealed record Book(string Id,string Path,string Name,long Size,long Modified,string Status,bool Favorite,bool Missing,bool Online,int Page,int Pages,long LastOpened,List<string> Tags,List<string> Shelves,long Discovered=0,bool IsNew=false)
{
    public string SizeLabel=>Size<0?"—":Size<1024*1024?$"{Size/1024d:N0} KB":$"{Size/1024d/1024d:N1} MB";
    public string StatusLabel=>Missing?"Missing":Status switch{"reading"=>"Reading","finished"=>"Finished",_=>"Unread"};
    public string Folder=>System.IO.Path.GetDirectoryName(Path)??Path;
    public override string ToString()=>Name;
}

public sealed partial class Catalog:IDisposable
{
    public string DataDirectory {get;}
    readonly object _gate=new();
    readonly SqliteConnection _db;
    readonly TimeProvider _readingClock;
    public Catalog(string file,TimeProvider? readingClock=null)
    {
        _readingClock=readingClock??TimeProvider.System;
        DataDirectory=Path.GetDirectoryName(Path.GetFullPath(file))!;
        Directory.CreateDirectory(DataDirectory);
        bool create=!File.Exists(file);
        if(!create)LibraryStore.Validate(file);
        _db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadWriteCreate}.ToString());
        try
        {
            _db.Open();
            _db.CreateFunction<string?,string>("leaf_search",LibrarySearch.Normalize,isDeterministic:true);
            Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
            if(create)
            {
                using var tx=_db.BeginTransaction();
                foreach(string schema in new[]{"LibrarySchema","NotesSchema","WritebackSchema"})
                {
                    using var resource=new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream($"Leaf.Core.{schema}.sql")!);
                    Execute(resource.ReadToEnd());
                }
                SetSetting("libraryId",NewId());
                SetSetting("minimumWriter",LibraryStore.WriterVersion);
                SetSetting("nameKeyVersion","Unicode-15.1-full-fold-NFC-v1");
                SetSetting("notesAutoWriteback","true");
                Execute($"PRAGMA user_version={LibraryStore.Schema}");
                tx.Commit();
            }
            CreateCopySchema();
            if(Setting("librarySearchProjection") is not null)
            {
                using var tx=_db.BeginTransaction(deferred:true);
                EnsureSearchProjection();
                tx.Commit();
            }
        }
        catch{_db.Dispose();throw;}
    }
    List<object[]> Rows(string sql,params (string,object?)[] args){using var c=Command(sql,args);using var r=c.ExecuteReader();var rows=new List<object[]>();while(r.Read()){var values=new object[r.FieldCount];r.GetValues(values);rows.Add(values);}return rows;}
    SqliteCommand Command(string sql,params (string,object?)[] args){var c=_db.CreateCommand();c.CommandText=sql;foreach(var(k,v)in args)c.Parameters.AddWithValue(k,v??DBNull.Value);return c;}
    void Execute(string sql,params (string,object?)[] args){using var c=Command(sql,args);c.ExecuteNonQuery();}
    object? Scalar(string sql,params (string,object?)[] args){using var c=Command(sql,args);return c.ExecuteScalar();}
    List<string> Strings(string sql,params (string,object?)[] args){using var c=Command(sql,args);using var r=c.ExecuteReader();var result=new List<string>();while(r.Read())result.Add(r.GetString(0));return result;}
    public string? Setting(string key){lock(_gate)return Scalar("SELECT value FROM settings WHERE key=$key",("$key",key)) as string;}
    public void SetSetting(string key,string value){lock(_gate)Execute("INSERT INTO settings VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",("$key",key),("$value",value));}
    public List<string> Roots(bool excluded=false){lock(_gate)return Strings("SELECT path FROM scan_roots WHERE mode=$mode ORDER BY path",("$mode",excluded?"exclude":"include"));}
    public void AddRoot(string path,bool excluded=false){lock(_gate)Execute("INSERT INTO scan_roots VALUES($id,$path,$key,$mode,1) ON CONFLICT(path_key) DO UPDATE SET mode=excluded.mode,version=version+1",("$id",NewId()),("$path",Path.GetFullPath(path)),("$key",LocationPathKey(path)),("$mode",excluded?"exclude":"include"));}
    public void RemoveRoot(string path){lock(_gate)Execute("DELETE FROM scan_roots WHERE path_key=$key",("$key",LocationPathKey(path)));}
    public void Discover(IEnumerable<FileInfo> files)=>DiscoverUnified(files,restoreDeleted:true);
    public Book Get(string id){lock(_gate){using var c=Command("SELECT * FROM books WHERE id=$id",("$id",id));using var r=c.ExecuteReader();if(!r.Read())throw new FileNotFoundException("This file is no longer in the library.");return Read(r);}}
    public Book? FindPath(string path){lock(_gate){using var c=Command("SELECT b.* FROM books b JOIN documents d ON d.id=b.id JOIN document_locations l ON l.document_id=d.id WHERE l.path_key=$key AND l.retired_at IS NULL AND d.deleted_at IS NULL",("$key",LocationPathKey(path)));using var r=c.ExecuteReader();return r.Read()?Read(r):null;}}
    public List<Book> CleanupBooks()
    {lock(_gate){using var c=Command("SELECT b.* FROM books b WHERE missing=0 AND "+VisibleSql);using var r=c.ExecuteReader();var books=new List<Book>();while(r.Read())books.Add(Read(r));return books;}}
    public void ApplyNtfsIndex(string volumeRoot,IReadOnlyList<IndexedPdf> entries,IReadOnlyList<string> scopes,IReadOnlyList<string> excluded,bool live=true)
    {
        bool Included(string path)=>Within(path,volumeRoot)&&scopes.Any(root=>Within(path,root))&&!excluded.Any(root=>Within(path,root));
        var books=entries.Where(entry=>Included(entry.Path)&&!LibraryCleanup.IsRecycleBinPath(entry.Path)).ToList();var paths=books.Select(book=>book.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baselineKey="discoveryBaseline:"+Path.GetFullPath(volumeRoot).ToUpperInvariant();
        bool markNew=live&&Setting(baselineKey)=="ready";
        DiscoverUnified(books.Select(book=>new FileInfo(book.Path)),markNew);
        RefreshKnown(scopes,CancellationToken.None,paths);
        if(live)SetSetting(baselineKey,"ready");
    }
    public List<FolderCount> Folders()
    {lock(_gate){using var c=Command("SELECT l.folder,COUNT(DISTINCT b.id) FROM books b JOIN document_locations l ON l.document_id=b.id WHERE l.retired_at IS NULL AND l.availability='available' AND "+VisibleSql+" GROUP BY l.folder");using var r=c.ExecuteReader();var result=new List<FolderCount>();while(r.Read())result.Add(new(r.GetString(0),r.GetInt32(1)));return result;}}
    Book Read(SqliteDataReader r)
    {
        string id=r.GetString(0);
        return new(id,r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetString(6),r.GetInt32(7)!=0,r.GetInt32(8)!=0,r.GetInt32(9)!=0,r.GetInt32(10),r.GetInt32(11),r.GetInt64(12),Strings("SELECT t.name FROM tags t JOIN document_tags m ON m.tag_id=t.id WHERE m.document_id=$id ORDER BY t.name",("$id",id)),Strings("SELECT s.name FROM shelves s JOIN document_shelves m ON m.shelf_id=s.id WHERE m.document_id=$id ORDER BY s.name",("$id",id)),r.GetInt64(r.GetOrdinal("discovered")),r.GetInt32(r.GetOrdinal("is_new"))!=0);
    }
    public bool HasFilesWithin(string path)
    {
        var full=System.IO.Path.GetFullPath(path);var prefix=full.TrimEnd('\\','/')+System.IO.Path.DirectorySeparatorChar;
        lock(_gate)return Convert.ToInt32(Scalar("SELECT EXISTS(SELECT 1 FROM books WHERE path=$path OR path LIKE $prefix ESCAPE '!')",("$path",full),("$prefix",prefix.Replace("!","!!").Replace("%","!%").Replace("_","!_")+"%")))!=0;
    }
    public static bool Within(string path,string root)
    {var full=System.IO.Path.GetFullPath(root);return path.Equals(full,StringComparison.OrdinalIgnoreCase)||path.StartsWith(full.TrimEnd('\\','/')+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
    [StructLayout(LayoutKind.Sequential)] struct FileId {public ulong Volume;public ulong Low;public ulong High;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileId info,uint size);
    internal static string? FileIdentity(string path)
    {
        if(!OperatingSystem.IsWindows())return null;
        using var handle=CreateFileW(path,0x80,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        return !handle.IsInvalid&&GetFileInformationByHandleEx(handle,18,out var info,24)?$"{info.Volume:x16}:{info.Low:x16}{info.High:x16}":null;
    }
    public void Dispose(){lock(_gate){foreach(var command in _bookmarkSql.Values)command.Dispose();_bookmarkSql.Clear();_db.Dispose();}}
}
