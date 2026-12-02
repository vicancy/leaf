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
public sealed record BookQuery(string Search="",string Filter="all",string? Shelf=null,string? Tag=null,string Sort="recent",int Offset=0,int Limit=150,string? Folder=null,List<string>? Tags=null,List<string>? Shelves=null,List<string>? Statuses=null);
public sealed record BookResults(List<Book> Books,int Total);
public sealed record CatalogStats(int Total,int Reading,int Finished,int Favorites,int Missing,List<string> Shelves,List<string> Tags);

public sealed partial class Catalog:IDisposable
{
    public string DataDirectory {get;}
    readonly object _gate=new();
    readonly SqliteConnection _db;
    readonly TimeProvider _readingClock;
    public Catalog(string file,bool sharedBookmarks=false,TimeProvider? readingClock=null)
    {
        _readingClock=readingClock??TimeProvider.System;
        DataDirectory=System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!);
        var version=LegacyStore.Inspect(file,sharedBookmarks?8:LegacyStore.Schema);
        if(version<LegacyStore.Schema&&File.Exists(file))LegacyStore.Backup(file);
        _db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadWriteCreate}.ToString());_db.Open();Unified=version>=7;NotesEnabled=version>=8;
        try
        {
        _db.CreateFunction<string?,string>("leaf_search",LibrarySearch.Normalize,isDeterministic:true);
        Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
        if(version<LegacyStore.Schema)
        {
            Execute("BEGIN IMMEDIATE");
            try{MigrateLegacy();Execute("PRAGMA user_version=5; COMMIT;");}
            catch{Execute("ROLLBACK");throw;}
        }
        // Repair existing cache triggers before indexing can write through them.
        // Text preparation remains lazy, and libraries without a cache stay untouched.
        if(Setting("librarySearchProjection") is not null)
        {
            using var tx=_db.BeginTransaction(deferred:true);EnsureSearchProjection();tx.Commit();
        }
        if(NotesEnabled)CreateCopySchema();
        }
        catch{_db.Dispose();throw;}
    }
    void MigrateLegacy()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS books(id TEXT PRIMARY KEY,path TEXT NOT NULL UNIQUE COLLATE NOCASE,name TEXT NOT NULL,size INTEGER NOT NULL,modified INTEGER NOT NULL,identity TEXT,status TEXT NOT NULL DEFAULT 'unread',favorite INTEGER NOT NULL DEFAULT 0,missing INTEGER NOT NULL DEFAULT 0,online INTEGER NOT NULL DEFAULT 0,page INTEGER NOT NULL DEFAULT 1,pages INTEGER NOT NULL DEFAULT 0,last_opened INTEGER NOT NULL DEFAULT 0);
            CREATE INDEX IF NOT EXISTS books_identity ON books(identity);
            CREATE INDEX IF NOT EXISTS books_recent ON books(last_opened DESC);
            CREATE TABLE IF NOT EXISTS shelves(name TEXT PRIMARY KEY COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS book_shelves(book_id TEXT REFERENCES books(id) ON DELETE CASCADE,name TEXT REFERENCES shelves(name) ON DELETE CASCADE,PRIMARY KEY(book_id,name));
            CREATE TABLE IF NOT EXISTS tags(book_id TEXT REFERENCES books(id) ON DELETE CASCADE,name TEXT COLLATE NOCASE,PRIMARY KEY(book_id,name));
            CREATE TABLE IF NOT EXISTS roots(path TEXT PRIMARY KEY COLLATE NOCASE,excluded INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
            """);
        if(!Strings("SELECT name FROM pragma_table_info('books')").Contains("folder"))
        {
            Execute("ALTER TABLE books ADD COLUMN folder TEXT NOT NULL DEFAULT '' COLLATE NOCASE");
            foreach(var path in Strings("SELECT path FROM books"))
                Execute("UPDATE books SET folder=$folder WHERE path=$path",("$folder",System.IO.Path.GetDirectoryName(path)??""),("$path",path));
        }
        Execute("CREATE INDEX IF NOT EXISTS books_folder ON books(folder COLLATE NOCASE);");
        if(!Strings("SELECT name FROM pragma_table_info('books')").Contains("recycled"))
        {
            Execute("ALTER TABLE books ADD COLUMN recycled INTEGER NOT NULL DEFAULT 0");
            Execute("UPDATE books SET recycled=1,missing=1 WHERE path LIKE $pattern",("$pattern",@"%\$Recycle.Bin\%"));
        }
        InitializeDiscovery();
    }
    SqliteCommand Command(string sql,params (string,object?)[] args){var c=_db.CreateCommand();c.CommandText=sql;foreach(var(k,v)in args)c.Parameters.AddWithValue(k,v??DBNull.Value);return c;}
    void Execute(string sql,params (string,object?)[] args){using var c=Command(sql,args);c.ExecuteNonQuery();}
    object? Scalar(string sql,params (string,object?)[] args){using var c=Command(sql,args);return c.ExecuteScalar();}
    List<string> Strings(string sql,params (string,object?)[] args){using var c=Command(sql,args);using var r=c.ExecuteReader();var result=new List<string>();while(r.Read())result.Add(r.GetString(0));return result;}
    public string? Setting(string key){lock(_gate)return Scalar("SELECT value FROM settings WHERE key=$key",("$key",key)) as string;}
    public void SetSetting(string key,string value){lock(_gate)Execute("INSERT INTO settings VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value",("$key",key),("$value",value));}
    public List<string> Roots(bool excluded=false){lock(_gate)return Strings("SELECT path FROM roots WHERE excluded=$e ORDER BY path",("$e",excluded?1:0));}
    public void AddRoot(string path,bool excluded=false){if(Unified){lock(_gate)Execute("INSERT INTO scan_roots VALUES($id,$path,$key,$mode,1) ON CONFLICT(path_key) DO UPDATE SET mode=excluded.mode,version=version+1",("$id",NewId()),("$path",Path.GetFullPath(path)),("$key",LocationPathKey(path)),("$mode",excluded?"exclude":"include"));return;}lock(_gate)Execute("INSERT INTO roots VALUES($p,$e) ON CONFLICT(path) DO UPDATE SET excluded=excluded.excluded",("$p",System.IO.Path.GetFullPath(path)),("$e",excluded?1:0));}
    public void RemoveRoot(string path){if(Unified){lock(_gate)Execute("DELETE FROM scan_roots WHERE path_key=$key",("$key",LocationPathKey(path)));return;}lock(_gate)Execute("DELETE FROM roots WHERE path=$p",("$p",path));}
    public void AddShelf(string name){name=name.Trim();CheckName(name);lock(_gate)Execute("INSERT OR IGNORE INTO shelves VALUES($n)",("$n",name));}
    public void DeleteShelf(string name){lock(_gate)Execute("DELETE FROM shelves WHERE name=$n",("$n",name));}
    sealed record DiscoveredFile(string? Id,string Path,string Name,string Folder,long Size,long Modified,string? Identity,int Online);
    public void Discover(IEnumerable<FileInfo> files)
    {
        if(Unified){DiscoverUnified(files,restoreDeleted:true);return;}
        var prepared=new List<DiscoveredFile>();
        // File enumeration, cloud attributes and identity handles must never hold the UI's database lock.
        foreach(var file in files)
        {
            try
            {
                if(!file.Exists||LibraryCleanup.IsRecycleBinPath(file.FullName))continue;
                var path=file.FullName;long size=file.Length,modified=file.LastWriteTimeUtc.Ticks;int online=(file.Attributes&FileAttributes.Offline)!=0?1:0;
                string? id=null;bool unchanged=false;
                lock(_gate)
                {
                    using var c=Command("SELECT id,size,modified,online,missing FROM books WHERE path=$p",("$p",path));using var r=c.ExecuteReader();
                    if(r.Read()){id=r.GetString(0);unchanged=r.GetInt64(1)==size&&r.GetInt64(2)==modified&&r.GetInt32(3)==online&&r.GetInt32(4)==0;}
                }
                if(unchanged)continue;
                string? identity=FileIdentity(path);
                if(id is null&&identity is not null)
                {
                    var candidates=new List<(string Id,string Path)>();
                    lock(_gate)
                    {
                        using var c=Command("SELECT id,path FROM books WHERE identity=$identity",("$identity",identity));using var r=c.ExecuteReader();
                        while(r.Read())candidates.Add((r.GetString(0),r.GetString(1)));
                    }
                    foreach(var candidate in candidates)if(!File.Exists(candidate.Path)){id=candidate.Id;break;}
                }
                prepared.Add(new(id,path,file.Name,file.DirectoryName??"",size,modified,identity,online));
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){/* A file can disappear during discovery. */}
        }
        if(prepared.Count==0)return;
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            foreach(var file in prepared)
            {
                // A direct open may have discovered the same path while the scan was reading its attributes.
                var id=Scalar("SELECT id FROM books WHERE path=$p",("$p",file.Path)) as string??file.Id??Guid.NewGuid().ToString("N");
                Execute("""
                    INSERT INTO books(id,path,name,size,modified,identity,online,folder,discovered,is_new) VALUES($id,$p,$n,$s,$m,$i,$o,$folder,$discovered,1)
                    ON CONFLICT(id) DO UPDATE SET path=excluded.path,name=excluded.name,size=excluded.size,modified=excluded.modified,identity=excluded.identity,online=excluded.online,missing=0,folder=excluded.folder,recycled=0
                    """,("$id",id),("$p",file.Path),("$n",file.Name),("$s",file.Size),("$m",file.Modified),("$i",file.Identity),("$o",file.Online),("$folder",file.Folder),("$discovered",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            }
            tx.Commit();
        }
    }
    public Book Get(string id){lock(_gate){using var c=Command("SELECT * FROM books WHERE id=$id",("$id",id));using var r=c.ExecuteReader();if(!r.Read())throw new FileNotFoundException("This file is no longer in the library.");return Read(r);}}
    public Book? FindPath(string path){lock(_gate){using var c=Unified?Command("SELECT b.* FROM books b JOIN documents d ON d.id=b.id JOIN document_locations l ON l.document_id=d.id WHERE l.path_key=$key AND l.retired_at IS NULL AND d.deleted_at IS NULL",("$key",LocationPathKey(path))):Command("SELECT * FROM books WHERE path=$p",("$p",System.IO.Path.GetFullPath(path)));using var r=c.ExecuteReader();return r.Read()?Read(r):null;}}
    public Book? ContinueReading(){lock(_gate){using var c=Command("SELECT b.* FROM books b WHERE last_opened>0 AND missing=0 AND "+VisibleSql+" ORDER BY last_opened DESC LIMIT 1");using var r=c.ExecuteReader();return r.Read()?Read(r):null;}}
    public List<Book> CleanupBooks()
    {lock(_gate){using var c=Command("SELECT b.* FROM books b WHERE missing=0 AND "+VisibleSql);using var r=c.ExecuteReader();var books=new List<Book>();while(r.Read())books.Add(Read(r));return books;}}
    public void MarkRecycled(string id,string path)
    {if(Unified){RecycleUnified(id,path);return;}lock(_gate)Execute("UPDATE books SET recycled=1,missing=1 WHERE id=$id AND path=$path",("$id",id),("$path",path));}
    public void ApplyNtfsIndex(string volumeRoot,IReadOnlyList<IndexedPdf> entries,IReadOnlyList<string> scopes,IReadOnlyList<string> excluded,bool live=true)
    {
        bool Included(string path)=>Within(path,volumeRoot)&&scopes.Any(root=>Within(path,root))&&!excluded.Any(root=>Within(path,root));
        var books=entries.Where(entry=>Included(entry.Path)&&!LibraryCleanup.IsRecycleBinPath(entry.Path)).ToList();var paths=books.Select(book=>book.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baselineKey="discoveryBaseline:"+Path.GetFullPath(volumeRoot).ToUpperInvariant();
        bool markNew=live&&Setting(baselineKey)=="ready";
        if(Unified)
        {
            DiscoverUnified(books.Select(book=>new FileInfo(book.Path)),markNew);
            RefreshUnified(scopes,CancellationToken.None,paths);
            if(live)SetSetting(baselineKey,"ready");
            return;
        }
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            foreach(var book in books)
            {
                var id=Scalar("SELECT id FROM books WHERE identity=$identity ORDER BY last_opened DESC LIMIT 1",("$identity",book.Identity)) as string??Scalar("SELECT id FROM books WHERE path=$path",("$path",book.Path)) as string??Guid.NewGuid().ToString("N");
                // Keep a tombstone until a restored PDF is explicitly opened. Cached index snapshots
                // must not resurrect recycled books or move their metadata into $Recycle.Bin.
                if(Convert.ToInt32(Scalar("SELECT recycled FROM books WHERE id=$id",("$id",id))??0)!=0)continue;
                // An unrelated file can replace a path. Keep the old record recoverable instead of stealing its identity.
                var occupant=Scalar("SELECT id FROM books WHERE path=$path AND id<>$id",("$path",book.Path),("$id",id)) as string;
                if(occupant is not null)continue;
                Execute("""
                    INSERT INTO books(id,path,name,size,modified,identity,online,folder,discovered,is_new) VALUES($id,$path,$name,-1,0,$identity,$online,$folder,$discovered,$new)
                    ON CONFLICT(id) DO UPDATE SET path=excluded.path,name=excluded.name,identity=excluded.identity,online=excluded.online,folder=excluded.folder,missing=0
                    """,("$id",id),("$path",book.Path),("$name",System.IO.Path.GetFileName(book.Path)),("$identity",book.Identity),("$online",(book.Attributes&(0x1000|0x400000))!=0?1:0),("$folder",System.IO.Path.GetDirectoryName(book.Path)??volumeRoot),("$discovered",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),("$new",markNew?1:0));
            }
            foreach(var path in Strings("SELECT path FROM books WHERE recycled=0"))
            {
                if(LibraryCleanup.IsRecycleBinPath(path))Execute("UPDATE books SET recycled=1,missing=1 WHERE path=$path",("$path",path));
                else if(Included(path)&&!paths.Contains(path))Execute("UPDATE books SET missing=1 WHERE path=$path",("$path",path));
            }
            if(live)SetSetting(baselineKey,"ready");
            tx.Commit();
        }
    }
    public List<FolderCount> Folders()
    {lock(_gate){using var c=Command(Unified?"SELECT l.folder,COUNT(DISTINCT b.id) FROM books b JOIN document_locations l ON l.document_id=b.id WHERE l.retired_at IS NULL AND l.availability='available' AND "+VisibleSql+" GROUP BY l.folder":"SELECT folder,COUNT(*) FROM books b WHERE missing=0 AND "+VisibleSql+" GROUP BY folder");using var r=c.ExecuteReader();var result=new List<FolderCount>();while(r.Read())result.Add(new(r.GetString(0),r.GetInt32(1)));return result;}}
    Book Read(SqliteDataReader r)
    {
        string id=r.GetString(0);
        return new(id,r.GetString(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetString(6),r.GetInt32(7)!=0,r.GetInt32(8)!=0,r.GetInt32(9)!=0,r.GetInt32(10),r.GetInt32(11),r.GetInt64(12),Strings(Unified?"SELECT t.name FROM tags t JOIN document_tags m ON m.tag_id=t.id WHERE m.document_id=$id ORDER BY t.name":"SELECT name FROM tags WHERE book_id=$id ORDER BY name",("$id",id)),Strings(Unified?"SELECT s.name FROM shelves s JOIN document_shelves m ON m.shelf_id=s.id WHERE m.document_id=$id ORDER BY s.name":"SELECT name FROM book_shelves WHERE book_id=$id ORDER BY name",("$id",id)),r.GetInt64(r.GetOrdinal("discovered")),r.GetInt32(r.GetOrdinal("is_new"))!=0);
    }
    public BookResults Search(BookQuery query)
    {
        lock(_gate)
        {
            using var tx=_db.BeginTransaction(deferred:true);
            var terms=LibrarySearch.Terms(query.Search).ToArray();
            if(terms.Length>0)RefreshSearchProjection();
            var where=new List<string>{query.Filter=="ignored"?"b.recycled=0 AND "+IgnoredSql:VisibleSql};var args=new List<(string,object?)>();
            if(query.Filter=="new")where.Add("b.is_new=1 AND b.missing=0");
            foreach(var token in terms)
            {var key="$q"+args.Count;args.Add((key,LibrarySearch.Pattern(token)));where.Add($"search.text LIKE {key} ESCAPE '!'");}
            if(query.Filter is "reading" or "finished" or "unread"){where.Add("b.status=$status");args.Add(("$status",query.Filter));}
            if(query.Filter=="favorites")where.Add("b.favorite=1");if(query.Filter=="missing")where.Add("b.missing=1");if(query.Filter=="recent")where.Add("b.last_opened>0");
            if(query.Shelf is not null){where.Add("EXISTS(SELECT 1 FROM book_shelves s WHERE s.book_id=b.id AND s.name=$shelf)");args.Add(("$shelf",query.Shelf));}
            if(query.Tag is not null){where.Add("EXISTS(SELECT 1 FROM tags t WHERE t.book_id=b.id AND t.name=$tag)");args.Add(("$tag",query.Tag));}
            void Choices(List<string>? values,string table,string column,string prefix)
            {
                if(values is not {Count:>0})return;
                var parts=new List<string>();
                foreach(var value in values.Distinct())
                {
                    if(value.Length==0&&table.Length>0){parts.Add($"NOT EXISTS(SELECT 1 FROM {table} f WHERE f.book_id=b.id)");continue;}
                    var key="$"+prefix+args.Count;args.Add((key,value));
                    parts.Add(table.Length==0?$"b.{column}={key}":$"EXISTS(SELECT 1 FROM {table} f WHERE f.book_id=b.id AND f.{column}={key})");
                }
                where.Add("("+string.Join(" OR ",parts)+")");
            }
            Choices(query.Tags,"tags","name","tag");Choices(query.Shelves,"book_shelves","name","shelf");Choices(query.Statuses,"","status","state");
            if(query.Folder is not null){var folder=System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(query.Folder));var prefix=folder.TrimEnd('\\','/')+System.IO.Path.DirectorySeparatorChar;where.Add("(b.folder=$folder OR b.folder LIKE $prefix ESCAPE '!')");args.Add(("$folder",folder));args.Add(("$prefix",prefix.Replace("!","!!").Replace("%","!%").Replace("_","!_")+"%"));}
            string from=" FROM books b"+(terms.Length>0?" JOIN library_search_documents search ON search.document_id=b.id":"")+" WHERE "+string.Join(" AND ",where);int count=Convert.ToInt32(Scalar("SELECT COUNT(*)"+from,args.ToArray()));
            string sort=query.Sort switch{"name"=>"b.name COLLATE NOCASE ASC","modified"=>"b.modified DESC","added"=>"b.discovered DESC,b.name COLLATE NOCASE",_=>"b.last_opened DESC,b.modified DESC"};
            using var c=Command($"SELECT b.*{from} ORDER BY {sort} LIMIT $limit OFFSET $offset",args.Concat(new (string,object?)[]{("$limit",Math.Clamp(query.Limit,1,10000)),("$offset",Math.Max(0,query.Offset))}).ToArray());
            var books=new List<Book>();using(var r=c.ExecuteReader())while(r.Read())books.Add(Read(r));tx.Commit();return new(books,count);
        }
    }
    public CatalogStats Stats()
    {
        lock(_gate)
        {
            int Count(string filter="1=1")=>Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books b WHERE "+VisibleSql+" AND "+filter));
            return new(Count(),Count("status='reading'"),Count("status='finished'"),Count("favorite=1"),Count("missing=1"),Strings("SELECT name FROM shelves ORDER BY name"),Strings("SELECT DISTINCT t.name FROM tags t JOIN books b ON b.id=t.book_id WHERE "+VisibleSql+" ORDER BY t.name"));
        }
    }
    public void Metadata(string id,List<string> tags,List<string> shelves,string status,bool favorite)
    {
        if(Unified)throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.Forbidden,"Use individual metadata and membership commands.");
        lock(_gate){using var tx=_db.BeginTransaction();Execute("DELETE FROM tags WHERE book_id=$id",("$id",id));Execute("DELETE FROM book_shelves WHERE book_id=$id",("$id",id));
            foreach(var tag in tags.Select(t=>t.Trim()).Where(t=>t.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(50)){CheckName(tag);Execute("INSERT INTO tags VALUES($id,$tag)",("$id",id),("$tag",tag));}
            foreach(var shelf in shelves.Distinct(StringComparer.OrdinalIgnoreCase))Execute("INSERT INTO book_shelves SELECT $id,name FROM shelves WHERE name=$s",("$id",id),("$s",shelf));
            if(status is not("reading" or "finished" or "unread"))status="unread";
            Execute("UPDATE books SET status=$s,favorite=$f WHERE id=$id",("$id",id),("$s",status),("$f",favorite?1:0));tx.Commit();}
    }
    public void Progress(string id,int page,int pages,bool opened=false)
    {if(Unified)throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.Forbidden,"Use the active reader lease to save progress.");lock(_gate)Execute("UPDATE books SET page=$p,pages=$pages,is_new=CASE WHEN $opened=1 THEN 0 ELSE is_new END,last_opened=CASE WHEN $opened=1 THEN $now ELSE last_opened END,status=CASE WHEN $opened=1 AND status='unread' THEN 'reading' ELSE status END WHERE id=$id",("$p",Math.Clamp(page,1,Math.Max(1,pages))),("$pages",pages),("$opened",opened?1:0),("$now",DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),("$id",id));}
    public void Relink(string id,string path)
    {if(Unified){RelinkUnified(id,path);return;}var info=new FileInfo(path);if(!info.Exists||!info.Extension.Equals(".pdf",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Choose a PDF file.");lock(_gate)Execute("UPDATE books SET path=$p,name=$n,size=$s,modified=$m,identity=$i,missing=0,folder=$folder WHERE id=$id",("$id",id),("$p",info.FullName),("$n",info.Name),("$s",info.Length),("$m",info.LastWriteTimeUtc.Ticks),("$i",FileIdentity(path)),("$folder",info.DirectoryName??""));}
    public void RefreshKnown(IEnumerable<string> scopes,CancellationToken cancellation=default,IReadOnlySet<string>? seen=null)
    {
        if(Unified){RefreshUnified(scopes,cancellation,seen);return;}
        List<(string,string)> files=[];lock(_gate){using var c=Command("SELECT id,path FROM books WHERE recycled=0");using var r=c.ExecuteReader();while(r.Read())if(scopes.Any(root=>Within(r.GetString(1),root)))files.Add((r.GetString(0),r.GetString(1)));}
        foreach(var(id,path)in files){if(cancellation.IsCancellationRequested)break;if(seen?.Contains(path)==true)continue;var missing=!File.Exists(path);lock(_gate)Execute("UPDATE books SET missing=$m WHERE id=$id AND missing<>$m",("$id",id),("$m",missing?1:0));}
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
