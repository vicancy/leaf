using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record LibraryManifest(string LibraryId,int Schema,string Store,string MinimumWriter,string Profile);

// All schema changes run after a read-only preflight. R1 keeps the legacy v5
// tables; identity and writer floor fit in the existing settings representation.
public static class LegacyStore
{
    public const int Schema=5;
    public const string WriterVersion="0.3.8";
    public const string ManifestName="library.manifest.json";
    public static int Inspect(string file,int supportedSchema=Schema)
    {
        if(!File.Exists(file))return 0;
        using var db=Open(file,SqliteOpenMode.ReadOnly,pooling:true);
        int schema=Convert.ToInt32(Scalar(db,"PRAGMA user_version"));
        if(schema>supportedSchema||schema<0)throw new InvalidDataException("Upgrade required: this library uses an unsupported schema.");
        if(schema>0||Convert.ToInt32(Scalar(db,"SELECT count(*) FROM sqlite_master WHERE type='table' AND name='settings'"))>0)
        {
            string? minimum=Scalar(db,"SELECT value FROM settings WHERE key='minimumWriter'") as string;
            if(minimum is not null&&(!Version.TryParse(minimum,out var floor)||floor>Version.Parse(WriterVersion)))
                throw new InvalidDataException("Upgrade required: this library needs a newer writer.");
        }
        return schema;
    }
    static SqliteConnection Open(string file,SqliteOpenMode mode,bool pooling=false)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=mode,Pooling=pooling}.ToString());
        try{db.Open();return db;}catch{db.Dispose();throw;}
    }
    static object? Scalar(SqliteConnection db,string sql){using var cmd=db.CreateCommand();cmd.CommandText=sql;return cmd.ExecuteScalar();}
    public static string Backup(string file)
    {
        var directory=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!,"backups");Directory.CreateDirectory(directory);
        var target=Path.Combine(directory,$"{Path.GetFileNameWithoutExtension(file)}-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.db");
        using(var source=Open(file,SqliteOpenMode.ReadOnly))using(var copy=Open(target,SqliteOpenMode.ReadWriteCreate))
        {
            source.BackupDatabase(copy);
            if(!Equals(Scalar(copy,"PRAGMA integrity_check"),"ok"))throw new InvalidDataException("Backup integrity check failed.");
        }
        File.WriteAllText(target+".sha256",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))));return target;
    }
    public static LibraryManifest? Preflight(string directory)
    {
        var manifestPath=Path.Combine(directory,ManifestName);
        if(!File.Exists(manifestPath)){Inspect(Path.Combine(directory,"library.db"));return null;}
        var manifest=JsonSerializer.Deserialize<LibraryManifest>(File.ReadAllText(manifestPath))??throw new InvalidDataException("Invalid library manifest.");
        bool shared=manifest.Profile=="Bookmarks"&&manifest.Store=="library-shared.db"&&manifest.Schema==6;
        bool unified=manifest.Profile=="Library"&&manifest.Store==LibraryMigration.StoreName&&manifest.Schema==7;
        bool notes=manifest.Profile is "NotesExport" or "NotesWriteback"&&manifest.Store==NotesMigration.StoreName&&manifest.Schema==8;
        var file=Path.Combine(directory,notes?NotesMigration.StoreName:unified?LibraryMigration.StoreName:shared?"library-shared.db":"library.db");int schema=Inspect(file,notes?8:unified?7:shared?6:Schema);
        if((!shared&&!unified&&!notes&&(manifest.Store!="library.db"||manifest.Profile!="AppOnly"))||manifest.Schema!=schema||!Version.TryParse(manifest.MinimumWriter,out var floor)||floor>Version.Parse(WriterVersion))
            throw new InvalidDataException("Upgrade or recovery required: library manifest does not match this writer.");
        using var db=Open(file,SqliteOpenMode.ReadOnly);
        if(Scalar(db,"SELECT value FROM settings WHERE key='libraryId'") as string!=manifest.LibraryId||string.IsNullOrWhiteSpace(manifest.LibraryId))
            throw new InvalidDataException("Recovery required: library identity does not match its manifest.");
        return manifest;
    }
    public static LibraryManifest Adopt(Catalog catalog,LibraryManifest? existing)
    {
        if(existing is not null)return existing;
        Backup(Path.Combine(catalog.DataDirectory,"library.db"));
        var id=catalog.Setting("libraryId")??Guid.NewGuid().ToString("N");
        catalog.SetSetting("libraryId",id);catalog.SetSetting("minimumWriter",WriterVersion);
        var manifest=new LibraryManifest(id,Schema,"library.db",WriterVersion,"AppOnly");
        var path=Path.Combine(catalog.DataDirectory,ManifestName);var temporary=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary,JsonSerializer.Serialize(manifest));File.Move(temporary,path,true);return manifest;
    }
    public static void Restore(string directory,string backup)
    {
        Directory.CreateDirectory(directory);
        using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Inspect(backup,8);
        var digest=File.ReadAllText(backup+".sha256").Trim();
        if(digest!=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(backup))))throw new InvalidDataException("Backup checksum mismatch.");
        var active=Preflight(directory);int backupSchema=Inspect(backup,8);
        if(active is not null&&active.Schema!=backupSchema)throw new InvalidDataException("Restore must match the active schema; preserve new shared writes and use forward recovery.");
        using(var candidate=Open(backup,SqliteOpenMode.ReadOnly))if(active is not null&&Scalar(candidate,"SELECT value FROM settings WHERE key='libraryId'") as string!=active.LibraryId)throw new InvalidDataException("This backup belongs to a different library.");
        string current=Path.Combine(directory,backupSchema==8?NotesMigration.StoreName:backupSchema==7?LibraryMigration.StoreName:backupSchema==6?"library-shared.db":"library.db");
        // Explicit offline restore preserves the current accepted data as a new backup.
        if(File.Exists(current))Backup(current);
        using(var source=Open(backup,SqliteOpenMode.ReadOnly))using(var destination=Open(current,SqliteOpenMode.ReadWriteCreate))source.BackupDatabase(destination);
        var manifest=Path.Combine(directory,ManifestName);
        if(File.Exists(manifest))File.Move(manifest,manifest+".before-restore-"+Guid.NewGuid().ToString("N"));
        if(backupSchema>=6)
        {
            using var restored=Open(current,SqliteOpenMode.ReadOnly);
            var id=Scalar(restored,"SELECT value FROM settings WHERE key='libraryId'") as string??throw new InvalidDataException("Shared backup has no library identity.");
            string profile=backupSchema==8?(Scalar(restored,"SELECT value FROM settings WHERE key='notesAutoWriteback'") as string=="true"?"NotesWriteback":"NotesExport"):backupSchema==7?"Library":"Bookmarks";
            File.WriteAllText(manifest,JsonSerializer.Serialize(new LibraryManifest(id,backupSchema,Path.GetFileName(current),WriterVersion,profile)));
        }
    }
}
