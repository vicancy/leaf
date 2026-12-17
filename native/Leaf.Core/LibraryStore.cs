using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record LibraryManifest(string LibraryId,int Schema,string Store,string MinimumWriter,string Profile);

public static class LibraryStore
{
    public const int Schema=Leaf.Shared.DaemonWire.Schema;
    public const string WriterVersion=Leaf.Shared.DaemonWire.Version;
    public const string StoreName="library-notes.db";
    public const string ManifestName="library.manifest.json";

    internal static void Validate(string file)
    {
        if(!File.Exists(file))throw new InvalidDataException("The library database is missing.");
        using var db=Open(file,SqliteOpenMode.ReadOnly);
        if(Convert.ToInt32(Scalar(db,"PRAGMA user_version"))!=Schema)
            throw new InvalidDataException("Unsupported library format. Choose an empty directory for a new library.");
        if(Scalar(db,"SELECT value FROM settings WHERE key='minimumWriter'") is not string minimum||
           !Version.TryParse(minimum,out var floor)||floor>Version.Parse(WriterVersion))
            throw new InvalidDataException("The library needs a newer writer.");
    }
    static SqliteConnection Open(string file,SqliteOpenMode mode)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=mode,Pooling=false}.ToString());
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
        string path=Path.Combine(directory,ManifestName);
        if(!File.Exists(path))
        {
            if(new[]{"library.db","library-shared.db","library-unified.db",StoreName}.Any(name=>File.Exists(Path.Combine(directory,name))))
                throw new InvalidDataException("No current library manifest. Choose an empty directory or restore a current backup.");
            return null;
        }
        var manifest=JsonSerializer.Deserialize<LibraryManifest>(File.ReadAllText(path))??throw new InvalidDataException("Invalid library manifest.");
        if(manifest.Store!=StoreName||manifest.Schema!=Schema||manifest.Profile is not ("NotesExport" or "NotesWriteback")
            ||!Version.TryParse(manifest.MinimumWriter,out var floor)||floor>Version.Parse(WriterVersion))
            throw new InvalidDataException("Unsupported library format. Choose an empty directory for a new library.");
        string file=Path.Combine(directory,StoreName);
        Validate(file);
        using var db=Open(file,SqliteOpenMode.ReadOnly);
        var current=Describe(db);
        if(manifest.LibraryId!=current.LibraryId||manifest.Profile!=current.Profile)
            throw new InvalidDataException("Library identity or PDF save settings do not match the manifest.");
        return manifest;
    }

    static LibraryManifest Describe(SqliteConnection db)
    {
        var id=Scalar(db,"SELECT value FROM settings WHERE key='libraryId'") as string;
        if(string.IsNullOrWhiteSpace(id))throw new InvalidDataException("Missing library identity.");
        var automatic=Scalar(db,"SELECT value FROM settings WHERE key='notesAutoWriteback'") as string=="true";
        return new(id,Schema,StoreName,WriterVersion,automatic?"NotesWriteback":"NotesExport");
    }

    internal static LibraryManifest Publish(string directory,bool replace=false)
    {
        using var db=Open(Path.Combine(directory,StoreName),SqliteOpenMode.ReadOnly);
        var manifest=Describe(db);
        string path=Path.Combine(directory,ManifestName),temp=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,JsonSerializer.Serialize(manifest));
        File.Move(temp,path,replace);
        return manifest;
    }

    public static void Restore(string directory,string backup)
    {
        Directory.CreateDirectory(directory);
        using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Validate(backup);
        if(File.ReadAllText(backup+".sha256").Trim()!=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(backup))))
            throw new InvalidDataException("Backup checksum mismatch.");
        using var source=Open(backup,SqliteOpenMode.ReadOnly);
        var saved=Describe(source);
        var active=Preflight(directory);
        if(active is not null&&active.LibraryId!=saved.LibraryId)throw new InvalidDataException("This backup belongs to a different library.");
        string current=Path.Combine(directory,StoreName);
        if(File.Exists(current))Backup(current);
        using(var destination=Open(current,SqliteOpenMode.ReadWriteCreate))source.BackupDatabase(destination);
        Publish(directory,replace:true);
    }
}
