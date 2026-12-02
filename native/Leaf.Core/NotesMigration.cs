using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record NotesMigrationPlan(string LibraryId,string SourceStore,string SourceHash,string Backup,bool Prepared,int Imported,int Unresolved);
public static class NotesMigration
{
    public const string StoreName="library-notes.db";
    internal static LibraryManifest InitializeEmpty(Catalog catalog)
    {
        string id=Guid.NewGuid().ToString("N");catalog.SetSetting("libraryId",id);catalog.SetSetting("minimumWriter",LegacyStore.WriterVersion);
        catalog.CreateBookmarkSchema();catalog.CreateUnifiedSchema();catalog.CreateNotesSchema();catalog.CreateWritebackSchema();catalog.SetSetting("notesAutoWriteback","true");
        var manifest=new LibraryManifest(id,8,StoreName,LegacyStore.WriterVersion,"NotesWriteback");
        string path=Path.Combine(catalog.DataDirectory,LegacyStore.ManifestName),temporary=path+".new-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(temporary,JsonSerializer.Serialize(manifest));File.Move(temporary,path,false);return manifest;
    }
    public static LibraryManifest Upgrade(string directory)
    {
        // Each phase retains its own backup, source proof, report and exclusive lock.
        // Existing libraries only reach this path through an explicit maintenance command.
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("Open and close the existing library before upgrading.");
        if(manifest.Schema==5){BookmarkMigration.Prepare(directory);BookmarkMigration.Activate(directory);}
        if(LegacyStore.Preflight(directory)!.Schema==6){LibraryMigration.Prepare(directory);LibraryMigration.Activate(directory);}
        if(LegacyStore.Preflight(directory)!.Schema==7){Prepare(directory);Activate(directory);}
        EnableWriteback(directory);return LegacyStore.Preflight(directory)!;
    }
    public static NotesMigrationPlan Prepare(string directory)
    {
        directory=Path.GetFullPath(directory);using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("Migrate the library before Notes.");string planPath=Path.Combine(directory,"notes-migration.json");
        if(manifest.Schema==8)return ReadPlan(directory);
        if(manifest.Schema!=7)throw new InvalidDataException("Activate the unified library before preparing Notes.");
        string backup=LegacyStore.Backup(Path.Combine(directory,manifest.Store)),hash=Hash(backup),target=Path.Combine(directory,StoreName);
        if(File.Exists(target)){var prior=ReadPlan(directory);if(prior.SourceHash!=hash||prior.LibraryId!=manifest.LibraryId)throw new InvalidDataException("The source changed. Preserve this Notes work copy and prepare a fresh isolated migration.");}
        else File.Copy(backup,target);
        var plan=new NotesMigrationPlan(manifest.LibraryId,manifest.Store,hash,backup,false,0,0);File.WriteAllText(planPath,JsonSerializer.Serialize(plan));
        using(var catalog=new Catalog(target,true))
        {
            catalog.CreateNotesSchema();catalog.CreateWritebackSchema();catalog.MigrateNotes();plan=plan with{Prepared=true,Imported=catalog.NoteCount(),Unresolved=catalog.MigrationCounts().Unresolved};
            catalog.SetSetting("notesMigrationSource",hash);catalog.SetSetting("minimumWriter",LegacyStore.WriterVersion);
        }
        Verify(target);File.WriteAllText(planPath,JsonSerializer.Serialize(plan,new JsonSerializerOptions{WriteIndented=true}));return plan;
    }
    public static NotesMigrationPlan Activate(string directory)
    {
        directory=Path.GetFullPath(directory);using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)!;var plan=ReadPlan(directory);if(manifest.Schema==8)return plan;
        if(!plan.Prepared||manifest.LibraryId!=plan.LibraryId||manifest.Store!=plan.SourceStore||Hash(LegacyStore.Backup(Path.Combine(directory,manifest.Store)))!=plan.SourceHash)throw new InvalidDataException("The prepared Notes source no longer matches this library.");
        using(var catalog=new Catalog(Path.Combine(directory,StoreName),true))
        {
            if(catalog.Setting("notesMigrationSource")!=plan.SourceHash)throw new InvalidDataException("Notes migration identity mismatch.");
            foreach(var revision in catalog.CurrentRevisions())catalog.VerifyLegacySaveSource(revision.DocumentId,revision.RevisionId);
        }
        Verify(Path.Combine(directory,StoreName));string path=Path.Combine(directory,LegacyStore.ManifestName),temp=path+".switch-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,JsonSerializer.Serialize(new LibraryManifest(plan.LibraryId,8,StoreName,LegacyStore.WriterVersion,"NotesExport")));File.Move(temp,path,true);return plan;
    }
    public static object SourceStatus(string directory)=>File.Exists(Path.Combine(directory,"notes-migration.json"))?new{notes=BookmarkMigration.CheckFrozenSource(directory,ReadPlan(directory).SourceStore,ReadPlan(directory).SourceHash),library=LibraryMigration.SourceStatus(directory)}:new{origin="Created as a shared Notes library; no legacy source."};
    public static void EnableWriteback(string directory)
    {
        directory=Path.GetFullPath(directory);using var ownership=new FileStream(Path.Combine(directory,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var manifest=LegacyStore.Preflight(directory)??throw new InvalidDataException("Prepare and activate shared Notes first.");if(manifest.Schema!=8)throw new InvalidDataException("Activate shared Notes first.");
        using(var catalog=new Catalog(Path.Combine(directory,StoreName),true)){catalog.CreateWritebackSchema();catalog.SetSetting("notesAutoWriteback","true");}
        string path=Path.Combine(directory,LegacyStore.ManifestName),temp=path+".enable-"+Guid.NewGuid().ToString("N");File.WriteAllText(temp,JsonSerializer.Serialize(manifest with{Profile="NotesWriteback"}));File.Move(temp,path,true);
    }
    static NotesMigrationPlan ReadPlan(string directory)=>JsonSerializer.Deserialize<NotesMigrationPlan>(File.ReadAllText(Path.Combine(directory,"notes-migration.json")))!;
    static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    static void Verify(string path)
    {
        using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();using var q=db.CreateCommand();q.CommandText="PRAGMA integrity_check";if((string?)q.ExecuteScalar()!="ok")throw new InvalidDataException("Notes store integrity check failed.");q.CommandText="PRAGMA foreign_key_check";using var rows=q.ExecuteReader();if(rows.Read())throw new InvalidDataException("Notes references are invalid.");
    }
}
public sealed partial class Catalog
{
    internal int NoteCount(){lock(_gate)return Convert.ToInt32(Scalar("SELECT count(*) FROM annotations"));}
    internal void MigrateNotes()
    {
        foreach(var revision in CurrentRevisions())
        {
            try{EnsureAnnotations(FixedHead(revision.DocumentId));}
            catch(Exception e)when(e is IOException or InvalidDataException or PdfPasswordRequiredException or Leaf.Shared.ProtocolException)
            {lock(_gate){RegisterMigrationSource("notes-native","{}");Execute("INSERT OR IGNORE INTO migration_items VALUES('notes-native',$id,$doc,NULL,'unresolved',$reason,$raw)",("$id","pdf:"+revision.RevisionId),("$doc",revision.DocumentId),("$reason",e.Message),("$raw",JsonSerializer.Serialize(revision)));}}
        }
        // Draft conversion is deliberately source-proven. Version/size alone do not
        // establish a source hash; every unproven payload remains recoverable.
        lock(_gate)
        {
            RegisterMigrationSource("notes-native","{}");
            foreach(var row in Rows("SELECT key,value FROM settings WHERE key LIKE 'webDraft:%' OR key LIKE 'draft:%'"))
            {
                string key=(string)row[0],raw=(string)row[1],document=key[(key.IndexOf(':')+1)..];if(EmptyNativeDraft(raw))continue;
                string? owner=Scalar("SELECT id FROM documents WHERE id=$id",("$id",document)) as string;
                if(MigrateVerifiedNativeDraft(key,raw,owner))continue;
                Execute("INSERT OR IGNORE INTO migration_items VALUES('notes-native',$id,$doc,NULL,'unresolved','Draft source revision requires verification before conversion.',$raw)",("$id",key),("$doc",owner),("$raw",raw));
            }
        }
    }
    static bool EmptyNativeDraft(string raw)
    {
        try
        {
            using var json=JsonDocument.Parse(raw);var value=json.RootElement;
            if(value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("marks",out var marks))value=marks;
            return value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==0;
        }
        catch(JsonException){return false;}
    }
}
