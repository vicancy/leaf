using Leaf.Shared;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record CopyVariant(string Id,string Path,int Page,string Text,bool Deleted);
public sealed record CopyConflict(string Id,string Kind,List<CopyVariant> Versions);
public sealed record CopyMergePreview(string PrimaryId,string Title,List<string> Paths,int Notes,int Bookmarks,List<CopyConflict> Conflicts);
internal sealed record CopyState(Book Book,RevisionRef Revision,List<LibraryAnnotation> Notes,List<Bookmark> Bookmarks,Dictionary<string,string> Keys,JsonElement Metadata,JsonElement Reading);
internal sealed record CopyMergePlan(CopyMergePreview Preview,List<CopyState> States,string Stamp);

public sealed partial class Catalog
{
    internal void CreateCopySchema()
    {
        if(!NotesEnabled)return;
        lock(_gate)Execute("""
            CREATE TABLE IF NOT EXISTS shared_copy_history(id TEXT PRIMARY KEY,document_id TEXT NOT NULL REFERENCES documents(id),created_at INTEGER NOT NULL,snapshot_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS shared_copy_locations(location_id TEXT PRIMARY KEY REFERENCES document_locations(id),accepted_sha256 TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS shared_copy_origins(annotation_id TEXT NOT NULL REFERENCES annotations(id),source_document_id TEXT NOT NULL REFERENCES documents(id),source_annotation_id TEXT NOT NULL,source_path TEXT NOT NULL,PRIMARY KEY(annotation_id,source_document_id,source_annotation_id));
            CREATE TABLE IF NOT EXISTS shared_copy_note_keys(annotation_id TEXT PRIMARY KEY REFERENCES annotations(id),source_key TEXT NOT NULL);
            """);
    }
    CopyState CopyState(string id)
    {
        RequireDocument(id);
        if(Convert.ToInt32(Scalar("SELECT count(*) FROM pdf_save_jobs WHERE document_id=$doc AND state IN('prepared','staged','replaced','recovery_required')",("$doc",id)))>0)
            throw new InvalidOperationException("A PDF save is in progress. Wait for it to finish before sharing records.");
        if(Convert.ToInt32(Scalar("SELECT count(*) FROM migration_items WHERE document_id=$doc AND status IN('unresolved','conflict')",("$doc",id)))>0)
            throw new InvalidOperationException("Review this book's imported data before sharing its record.");
        var notes=Annotations(id).ToList();var bookmarks=new List<Bookmark>();
        using(var q=Command(BookmarkSelect+"WHERE b.document_id=$id ORDER BY b.page_index,b.id",("$id",id)))using(var r=q.ExecuteReader())while(r.Read())bookmarks.Add(BookmarkRow(r));
        if(notes.Any(n=>n.NeedsReview||n.Kind=="unsupported")||bookmarks.Any(b=>b.NeedsReview))
            throw new InvalidOperationException("This book has annotations or bookmarks that need review. Its record stays separate.");
        var keys=new Dictionary<string,string>();
        using(var q=Command("SELECT b.annotation_id,b.page_index,b.pdf_nm,b.index_hint,hex(b.fingerprint),hex(r.sha256) FROM pdf_annotation_bindings b JOIN document_revisions r ON r.id=b.revision_id WHERE b.document_id=$doc AND b.present=1 ORDER BY r.created_at,r.id",("$doc",id)))
        using(var r=q.ExecuteReader())while(r.Read())keys[r.GetString(0)]=r.GetString(2).Length>0?$"pdf:{r.GetInt32(1)}:{r.GetString(2)}":$"object:{r.GetString(5)}:{r.GetInt32(1)}:{r.GetInt32(3)}:{r.GetString(4)}";
        foreach(var row in Rows("SELECT k.annotation_id,k.source_key FROM shared_copy_note_keys k JOIN annotations a ON a.id=k.annotation_id WHERE a.document_id=$id",("$id",id)))keys[(string)row[0]]=(string)row[1];
        return new(Get(id),HeadRevision(id)!,notes,bookmarks,keys,MetadataValue(id),JsonSerializer.SerializeToElement(Rows("SELECT * FROM reading_state WHERE document_id=$id",("$id",id)),Wire.Json));
    }
    static string CopyStamp(IEnumerable<CopyState> states)=>Digest(JsonSerializer.Serialize(states,Wire.Json));
    static string NoteKey(CopyState state,LibraryAnnotation note)=>state.Keys.GetValueOrDefault(note.Id)??"note:"+note.Id;
    static string NoteValue(LibraryAnnotation note)=>JsonSerializer.Serialize(new{note.PageIndex,note.Kind,note.Comment,note.Excerpt,note.Color,note.Geometry,note.Deleted,note.Opacity},Wire.Json);
    static string BookmarkValue(Bookmark bookmark)=>JsonSerializer.Serialize(new{bookmark.Title,bookmark.Note,bookmark.Deleted},Wire.Json);
    static IEnumerable<IGrouping<string,(CopyState State,LibraryAnnotation Note)>> CopyNoteGroups(List<CopyState> states)=>states.SelectMany(state=>state.Notes.Select(note=>(State:state,Note:note))).GroupBy(item=>NoteKey(item.State,item.Note));
    static IEnumerable<IGrouping<int,(CopyState State,Bookmark Bookmark)>> CopyBookmarkGroups(List<CopyState> states)=>states.SelectMany(state=>state.Bookmarks.Select(bookmark=>(State:state,Bookmark:bookmark))).GroupBy(item=>item.Bookmark.PageIndex);

    internal CopyMergePlan PrepareCopyMerge(IReadOnlyList<string> ids,string primary,CancellationToken cancellation=default)
    {
        if(!NotesEnabled)throw new InvalidOperationException("Upgrade this library to shared Notes before sharing records.");
        if(ids.Count<2||ids.Count>200||ids.Distinct().Count()!=ids.Count||!ids.Contains(primary))throw new ArgumentException("Choose a main copy and at least one other book.");
        lock(_revisionGate)
        {
            var captures=ids.OrderByDescending(id=>id==primary).Select(id=>{cancellation.ThrowIfCancellationRequested();return CaptureRevision(id);}).ToList();
            string? signature=null;
            foreach(var capture in captures){cancellation.ThrowIfCancellationRequested();if(capture.Revision.Sha256!=captures[0].Revision.Sha256&&(signature??=PageSignature(captures[0].Bytes,cancellation))!=PageSignature(capture.Bytes,cancellation))throw new InvalidOperationException("These PDFs have different pages. Their records must stay separate.");EnsureAnnotations(capture);}
            lock(_gate)
            {
                var states=captures.Select(c=>CopyState(c.Revision.DocumentId)).ToList();var conflicts=new List<CopyConflict>();
                foreach(var group in CopyNoteGroups(states))if(group.Select(item=>NoteValue(item.Note)).Distinct().Count()>1)
                    conflicts.Add(new(primary+":note:"+Digest(group.Key),"annotation",group.Select(item=>new CopyVariant(item.Note.Id,item.State.Book.Path,item.Note.PageIndex+1,item.Note.Kind+" · "+(item.Note.Comment.Length>0?item.Note.Comment:item.Note.Excerpt),item.Note.Deleted)).ToList()));
                foreach(var group in CopyBookmarkGroups(states))if(group.Select(item=>BookmarkValue(item.Bookmark)).Distinct().Count()>1)
                    conflicts.Add(new(primary+":bookmark:"+group.Key,"bookmark",group.Select(item=>new CopyVariant(item.Bookmark.BookmarkId,item.State.Book.Path,group.Key+1,item.Bookmark.Title+"\n"+item.Bookmark.Note,item.Bookmark.Deleted)).ToList()));
                return new(new(primary,states[0].Metadata.GetProperty("title").GetString()!,states.Select(s=>s.Book.Path).ToList(),CopyNoteGroups(states).Count(),CopyBookmarkGroups(states).Count(),conflicts),states,CopyStamp(states));
            }
        }
    }

    // This establishes matching page appearance/coordinates, not file identity.
    // Such matches can share records only after review; they are never recycled.
    internal static string PageSignature(byte[] bytes,CancellationToken cancellation=default)
    {
        using var pdf=new PdfDocument(bytes);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(pdf.PageManifest(),Wire.Json));
        for(int page=1;page<=pdf.PageCount;page++)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(pdf.Text(page),Wire.Json));
            hash.AppendData(pdf.Render(page,1200,includeAnnotations:false).Pixels);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal void ApplyCopyMerge(CopyMergePlan plan,IReadOnlyDictionary<string,string> choices)
    {
        lock(_revisionGate)
        lock(_gate)
        {
            var streams=new List<FileStream>();
            try
            {
                foreach(var state in plan.States)
                {
                    var file=LibraryCleanup.Inspect(state.Book);
                    var stream=new FileStream(file.Book.Path,FileMode.Open,FileAccess.Read,FileShare.Read);streams.Add(stream);
                    if(Convert.ToHexString(SHA256.HashData(stream))!=state.Revision.Sha256)throw new InvalidOperationException("A PDF changed after review. Compare the copies again.");
                }
                var states=plan.States.Select(s=>CopyState(s.Book.Id)).ToList();
                if(CopyStamp(states)!=plan.Stamp)throw new InvalidOperationException("Reading data changed after review. Review these copies again.");
                foreach(var conflict in plan.Preview.Conflicts)
                    if(!choices.TryGetValue(conflict.Id,out var choice)||!(conflict.Kind=="annotation"&&choice=="all")&&!conflict.Versions.Any(v=>v.Id==choice))throw new ArgumentException("Resolve each conflicting version before sharing records.");
                string primary=states[0].Book.Id,revision=states[0].Revision.RevisionId;
                using var tx=_db.BeginTransaction();
                Execute("INSERT INTO shared_copy_history VALUES($id,$doc,$now,$snapshot)",("$id",NewId()),("$doc",primary),("$now",Now),("$snapshot",JsonSerializer.Serialize(new{plan.Preview,States=states,Choices=choices},Wire.Json)));
                foreach(var group in CopyNoteGroups(states))
                {
                    string conflict=primary+":note:"+Digest(group.Key);
                    var versions=group.ToList();bool different=versions.Select(item=>NoteValue(item.Note)).Distinct().Count()>1;
                    var selected=!different?versions.Take(1).ToList():choices[conflict]=="all"?versions.GroupBy(item=>NoteValue(item.Note)).Select(g=>g.First()).ToList():versions.Where(item=>item.Note.Id==choices[conflict]).ToList();
                    foreach(var existing in versions.Where(item=>item.State.Book.Id==primary&&!selected.Any(s=>s.Note.Id==item.Note.Id)))
                        Execute("UPDATE annotations SET deleted_at=$now,updated_at=$now,version=version+1 WHERE id=$id AND deleted_at IS NULL",("$now",Now),("$id",existing.Note.Id));
                    foreach(var item in selected)
                    {
                        string target=item.Note.Id;
                        if(item.State.Book.Id!=primary)
                        {
                            target=NewId();var n=item.Note;InsertAnnotation(target,primary,revision,n.PageIndex,n.Kind,n.Comment,n.Excerpt,n.Color,n.Geometry!);
                            Execute("UPDATE annotations SET opacity=$opacity,created_at=$created,updated_at=$updated,deleted_at=$deleted WHERE id=$id",("$opacity",n.Opacity),("$created",n.Created),("$updated",n.Updated),("$deleted",n.Deleted?Now:null),("$id",target));
                        }
                        foreach(var origin in versions.Where(v=>NoteValue(v.Note)==NoteValue(item.Note)))
                            Execute("INSERT OR IGNORE INTO shared_copy_origins VALUES($target,$doc,$source,$path)",("$target",target),("$doc",origin.State.Book.Id),("$source",origin.Note.Id),("$path",origin.State.Book.Path));
                        Execute("INSERT OR IGNORE INTO shared_copy_note_keys VALUES($id,$key)",("$id",target),("$key",group.Key));
                    }
                }
                foreach(var group in CopyBookmarkGroups(states))
                {
                    bool different=group.Select(item=>BookmarkValue(item.Bookmark)).Distinct().Count()>1;
                    var item=different?group.Single(item=>item.Bookmark.BookmarkId==choices[primary+":bookmark:"+group.Key]):group.First();
                    if(item.State.Book.Id==primary)continue;
                    Execute("UPDATE bookmarks SET deleted_at=$now,updated_at=$now,version=version+1 WHERE document_id=$doc AND page_index=$page AND deleted_at IS NULL",("$now",Now),("$doc",primary),("$page",group.Key));
                    var b=item.Bookmark;
                    Execute("INSERT INTO bookmarks VALUES($id,$doc,$rev,$page,$title,$note,1,$now,$now,$deleted)",("$id",NewId()),("$doc",primary),("$rev",revision),("$page",b.PageIndex),("$title",b.Title),("$note",b.Note),("$now",Now),("$deleted",b.Deleted?Now:null));
                }
                foreach(var state in states.Skip(1))
                {
                    string source=state.Book.Id;
                    Execute("INSERT OR IGNORE INTO document_tags SELECT $target,tag_id FROM document_tags WHERE document_id=$source;INSERT OR IGNORE INTO document_shelves SELECT $target,shelf_id FROM document_shelves WHERE document_id=$source",("$target",primary),("$source",source));
                    // Retire old locations, preserving historical save-job references.
                    var locations=Rows("SELECT id,local_path,path_key,file_name,folder,volume_key,file_key,observed_size,observed_mtime,availability FROM document_locations WHERE document_id=$doc AND retired_at IS NULL",("$doc",source));
                    Execute("UPDATE document_locations SET retired_at=$now WHERE document_id=$doc AND retired_at IS NULL",("$now",Now),("$doc",source));
                    foreach(var l in locations)
                    {
                        string location=NewId();
                        Execute("INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,volume_key,file_key,observed_size,observed_mtime,availability) VALUES($id,$doc,'local_file',$path,$key,$name,$folder,$volume,$file,$size,$mtime,$availability)",("$id",location),("$doc",primary),("$path",l[1]),("$key",l[2]),("$name",l[3]),("$folder",l[4]),("$volume",l[5]),("$file",l[6]),("$size",l[7]),("$mtime",l[8]),("$availability",l[9]));
                        string accepted=Scalar("SELECT accepted_sha256 FROM shared_copy_locations WHERE location_id=$id",("$id",l[0])) as string??state.Revision.Sha256;
                        Execute("INSERT INTO shared_copy_locations VALUES($id,$hash)",("$id",location),("$hash",accepted));
                    }
                    Execute("UPDATE documents SET deleted_at=$now,metadata_version=metadata_version+1 WHERE id=$doc",("$now",Now),("$doc",source));
                    Execute("UPDATE pdf_writeback_state SET requested_generation=completed_generation,pending_since=NULL,next_attempt_at=NULL WHERE document_id=$doc",("$doc",source));
                    RecordSharedMutation("document.linked",new(new{},source,source,1));
                }
                var recent=states.OrderByDescending(s=>s.Book.LastOpened).First();
                if(recent.Book.Id!=primary)
                    Execute("INSERT OR REPLACE INTO reading_state SELECT $doc,$revision,page_index,page_offset,'copy-merge',0,first_opened_at,last_opened_at,position_updated_at FROM reading_state WHERE document_id=$source",("$doc",primary),("$revision",revision),("$source",recent.Book.Id));
                Execute("UPDATE documents SET favorite=$favorite,status=$status,metadata_version=metadata_version+1 WHERE id=$doc",("$favorite",states.Any(s=>s.Book.Favorite)?1:0),("$status",states.Any(s=>s.Book.Status=="finished")?"finished":recent.Book.Status),("$doc",primary));
                foreach(var state in states)_readingLeases.Remove(state.Book.Id);
                QueueWriteback(primary);RecordSharedMutation("document.shared-copies",new(new{},primary,primary,1));tx.Commit();
            }
            finally{foreach(var stream in streams)stream.Dispose();}
        }
    }
    public object SharedCopyHistory()
    {
        lock(_gate)return Rows("SELECT snapshot_json FROM shared_copy_history ORDER BY created_at DESC LIMIT 100").Select(row=>JsonSerializer.Deserialize<JsonElement>((string)row[0])).ToArray();
    }
}
