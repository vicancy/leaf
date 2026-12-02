using System.Text.Json;

namespace Leaf.Core;

public sealed record CleanupReadingData(int Notes,int Bookmarks,bool Draft,bool Metadata)
{
    public bool Protected=>Notes>0||Bookmarks>0||Draft||Metadata;
}

public sealed partial class Catalog
{
    public CleanupReadingData CleanupReading(string id)
    {
        lock(_gate)
        {
            var book=Get(id);
            int Count(string table)=>Convert.ToInt32(Scalar($"SELECT count(*) FROM {table} WHERE document_id=$id AND deleted_at IS NULL",("$id",id)));
            bool Table(string name)=>Scalar("SELECT name FROM sqlite_master WHERE type='table' AND name=$name",("$name",name)) is string;
            int notes=NotesEnabled?Count("annotations"):0,bookmarks=Table("bookmarks")?Count("bookmarks"):0;
            bool draft=false;
            foreach(string prefix in new[]{"webDraft:","draft:","bookmarks:"})
            {
                if(Setting(prefix+id) is not { } raw)continue;
                try
                {
                    using var json=JsonDocument.Parse(raw);var value=json.RootElement;
                    if(value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("marks",out var marks))value=marks;
                    bool nonempty=value.ValueKind!=JsonValueKind.Array||value.GetArrayLength()>0;
                    if(prefix=="bookmarks:"){if(nonempty)bookmarks+=value.ValueKind==JsonValueKind.Array?value.GetArrayLength():1;}
                    else draft|=nonempty;
                }
                catch(JsonException){draft=true;}
            }
            if(NotesEnabled&&Table("pdf_writeback_state"))
                draft|=Convert.ToInt32(Scalar("SELECT count(*) FROM pdf_writeback_state WHERE document_id=$id AND requested_generation>completed_generation",("$id",id)))>0;
            bool metadata=book.Favorite||book.Status!="unread"||book.Page>1||book.Tags.Count>0||book.Shelves.Count>0;
            if(Unified&&Scalar("SELECT title FROM documents WHERE id=$id",("$id",id)) is string title)
                metadata|=title!=Path.GetFileNameWithoutExtension(book.Name);
            return new(notes,bookmarks,draft,metadata);
        }
    }

    internal void RecycleDuplicate(CleanupFile file,Action<string> recycle)
    {
        // Hold the writer gate through the move: a note or bookmark cannot be
        // committed after the final check and then hidden by this cleanup.
        lock(_gate)
        {
            if(!Get(file.Book.Id).Path.Equals(file.Book.Path,StringComparison.OrdinalIgnoreCase))throw new IOException("This copy moved. Compare files again.");
            if(CleanupReading(file.Book.Id).Protected)throw new IOException("This copy has saved reading data. Keep it and review the group again.");
            recycle(file.Book.Path);MarkRecycled(file.Book.Id,file.Book.Path);
        }
    }

    internal void ValidateCleanupName(CleanupFile keep,string destination)
    {
        if(destination.Equals(keep.Book.Path,StringComparison.Ordinal))return;
        if(!destination.Equals(keep.Book.Path,StringComparison.OrdinalIgnoreCase)&&(File.Exists(destination)||Directory.Exists(destination)))throw new IOException("The final filename is already in use. Choose another name.");
        lock(_gate)
        {
            if(NotesEnabled&&Scalar("SELECT name FROM sqlite_master WHERE name='pdf_save_jobs'") is not null&&
                Convert.ToInt32(Scalar("SELECT count(*) FROM pdf_save_jobs WHERE document_id=$id AND state IN('prepared','staged','replaced','recovery_required')",("$id",keep.Book.Id)))>0)
                throw new IOException("This PDF has an unfinished save. Finish or resolve the save before renaming it.");
            object? owner=Unified?Scalar("SELECT document_id FROM document_locations WHERE path_key=$key AND retired_at IS NULL",("$key",LocationPathKey(destination))):Scalar("SELECT id FROM books WHERE path=$path",("$path",destination));
            if(owner is string id&&id!=keep.Book.Id)throw new IOException("That filename belongs to another library entry. Choose another name.");
        }
    }

    internal void RenameCleanupFile(CleanupFile keep,string destination,Action<string> rename)
    {
        lock(_revisionGate)lock(_gate)
        {
            if(Get(keep.Book.Id).Path!=keep.Book.Path)throw new IOException("The retained copy moved. Compare files again.");
            ValidateCleanupName(keep,destination);
            using var tx=_db.BeginTransaction();bool moved=false;
            try
            {
                if(Unified)
                {
                    Execute("UPDATE document_locations SET local_path=$path,path_key=$key,file_name=$name,folder=$folder,version=version+1 WHERE document_id=$id AND local_path=$old AND retired_at IS NULL",("$path",destination),("$key",LocationPathKey(destination)),("$name",Path.GetFileName(destination)),("$folder",Path.GetDirectoryName(destination)),("$id",keep.Book.Id),("$old",keep.Book.Path));
                    Execute("UPDATE documents SET title=CASE WHEN title=$old THEN $name ELSE title END,metadata_version=metadata_version+1 WHERE id=$id",("$old",Path.GetFileNameWithoutExtension(keep.Book.Name)),("$name",Path.GetFileNameWithoutExtension(destination)),("$id",keep.Book.Id));
                    RecordSharedMutation("document.rename",new(new{},keep.Book.Id,keep.Book.Id,Convert.ToInt64(Scalar("SELECT metadata_version FROM documents WHERE id=$id",("$id",keep.Book.Id)))));
                }
                else Execute("UPDATE books SET path=$path,name=$name,folder=$folder WHERE id=$id",("$path",destination),("$name",Path.GetFileName(destination)),("$folder",Path.GetDirectoryName(destination)),("$id",keep.Book.Id));
                rename(destination);moved=true;tx.Commit();
            }
            catch
            {
                if(moved)rename(keep.Book.Path);
                throw;
            }
        }
    }
}
