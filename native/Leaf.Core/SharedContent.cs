using Leaf.Shared;
using System.Security.Cryptography;
using System.Text.Json;

namespace Leaf.Core;

public sealed record CapturedRevision(RevisionRef Revision,byte[] Bytes,long SourceVersion);

public sealed partial class Catalog
{
    readonly object _revisionGate=new();
    public CapturedRevision SaveLegacyRevision(string document,string parent,Func<Task> save)
    {
        // Keep discovery from treating Leaf's own atomic replacement as a new
        // document while the legacy writer publishes its verified revision.
        lock(_revisionGate){VerifyLegacySaveSource(document,parent);save().GetAwaiter().GetResult();return CaptureRevision(document,parent);}
    }
    public string ContentDirectory=>Path.Combine(DataDirectory,"shared-content");
    public string ContentPath(RevisionRef revision)=>Path.Combine(ContentDirectory,revision.Sha256+".pdf");
    public CapturedRevision FixedHead(string document)
    {
        var head=HeadRevision(document)??throw new ProtocolException(ErrorCode.ReadOnly,"This document has no verified shared version yet.");
        using var source=File.OpenRead(ContentPath(head));if(source.Length!=head.ByteLength||source.Length>DaemonWire.ContentBytes)throw new InvalidDataException("The stored PDF snapshot has the wrong size.");byte[] bytes=new byte[(int)source.Length];source.ReadExactly(bytes);if(Convert.ToHexString(SHA256.HashData(bytes))!=head.Sha256)throw new InvalidDataException("The stored PDF snapshot failed verification.");
        string path=Get(document).Path;return new(head,bytes,File.Exists(path)?File.GetLastWriteTimeUtc(path).Ticks:0);
    }
    public void VerifyLegacySaveSource(string document,string revision)
    {
        string hash;lock(_gate)hash=Scalar("SELECT sha256 FROM document_revisions WHERE document_id=$doc AND id=$rev",("$doc",document),("$rev",revision)) is { } stored?stored is byte[] bytes?Convert.ToHexString(bytes):(string)stored:throw new ProtocolException(ErrorCode.SourceChanged,"The saved source revision is unavailable.");
        using var source=File.OpenRead(Get(document).Path);if(Convert.ToHexString(SHA256.HashData(source))!=hash)throw new ProtocolException(ErrorCode.SourceChanged,"The PDF changed after it was opened. Reopen it before saving annotations.");
    }
    public RevisionRef? HeadRevision(string document)
    {
        lock(_gate)
        {
            using var c=Command("SELECT r.document_id,r.id,r.sha256,r.byte_length,r.page_count,r.anchor_epoch_revision_id FROM document_revisions r JOIN document_heads h ON h.revision_id=r.id WHERE h.document_id=$doc",("$doc",document));using var r=c.ExecuteReader();return r.Read()?RevisionRow(r):null;
        }
    }
    static RevisionRef RevisionRow(Microsoft.Data.Sqlite.SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetValue(2) is byte[] hash?Convert.ToHexString(hash):r.GetString(2),r.GetInt64(3),r.GetInt32(4),r.GetString(5));
    public List<RevisionRef> CurrentRevisions()
    {
        lock(_gate){var rows=new List<RevisionRef>();using var c=Command("SELECT r.document_id,r.id,r.sha256,r.byte_length,r.page_count,r.anchor_epoch_revision_id FROM document_revisions r JOIN document_heads h ON h.revision_id=r.id");using var r=c.ExecuteReader();while(r.Read())rows.Add(RevisionRow(r));return rows;}
    }
    public CapturedRevision CaptureRevision(string document,string? compatibleParent=null,string? password=null)
    {
        lock(_revisionGate)
        {
            lock(_gate)RequireDocument(document);
            var book=Get(document);
            if(NotesEnabled&&!File.Exists(book.Path))
            {
                lock(_gate)if(Scalar("SELECT location_id FROM shared_copy_locations c JOIN document_locations l ON l.id=c.location_id WHERE l.document_id=$id AND l.retired_at IS NULL LIMIT 1",("$id",document)) is not null)return FixedHead(document);
            }
            using var source=new FileStream(book.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(source.Length is <1 or >DaemonWire.ContentBytes)throw new ProtocolException(ErrorCode.ResourceLimit,"This PDF exceeds the shared reader's 192 MiB limit.");
            byte[] bytes=new byte[(int)source.Length];source.ReadExactly(bytes);long sourceVersion=File.GetLastWriteTimeUtc(book.Path).Ticks;string hash=Convert.ToHexString(SHA256.HashData(bytes));var head=HeadRevision(document);
            if(Unified&&compatibleParent is null)
            {
                lock(_gate)
                {
                    var identity=Scalar("SELECT volume_key||':'||file_key FROM document_locations WHERE id=(SELECT preferred_location_id FROM documents WHERE id=$doc) AND retired_at IS NULL",("$doc",document)) as string;
                    if(book.Missing||identity is not null&&identity!=FileIdentity(book.Path))throw new ProtocolException(ErrorCode.SourceChanged,"This path now contains another file. Refresh the library or explicitly relink the document.");
                }
            }
            if(head?.Sha256==hash){StoreBytes(head,bytes);return new(head,bytes,sourceVersion);}
            using var pdf=new PdfDocument(bytes,book.Path,password);string id=NewId(),epoch=id;
            // Only our known annotation writer may propose compatibility. Verify
            // its saved page geometry, text and annotation-free rendering as well.
            if(head is not null&&compatibleParent==head.RevisionId&&File.Exists(ContentPath(head)))
            {
                using var previous=new PdfDocument(ContentPath(head),password);
                bool compatible=previous.PageCount==pdf.PageCount&&previous.PageSizes().SequenceEqual(pdf.PageSizes());
                for(int page=1;compatible&&page<=pdf.PageCount;page++)
                    compatible=previous.Text(page).SequenceEqual(pdf.Text(page))&&previous.Render(page,400,includeAnnotations:false).Pixels.AsSpan().SequenceEqual(pdf.Render(page,400,includeAnnotations:false).Pixels);
                if(compatible)epoch=head.AnchorEpochRevisionId;
            }
            var revision=new RevisionRef(document,id,hash,bytes.Length,pdf.PageCount,epoch);StoreBytes(revision,bytes);
            lock(_gate)
            {
                RequireDocument(document);using var tx=_db.BeginTransaction();
                Execute(Unified?"INSERT INTO document_revisions VALUES($id,$doc,$hash,$size,$pages,$parent,$epoch,$cause,$now)":"INSERT INTO document_revisions VALUES($id,$doc,$hash,$size,$pages,$parent,$epoch,$now)",("$id",id),("$doc",document),("$hash",Unified?Convert.FromHexString(hash):hash),("$cause",epoch==id?"external":"leaf_annotations"),("$size",bytes.Length),("$pages",pdf.PageCount),("$parent",head?.RevisionId),("$epoch",epoch),("$now",Now));
                Execute(Unified?"UPDATE documents SET current_revision_id=$id WHERE id=$doc":"INSERT INTO document_heads VALUES($doc,$id) ON CONFLICT(document_id) DO UPDATE SET revision_id=excluded.revision_id",("$doc",document),("$id",id));
                if(Unified){var physical=FileIdentity(book.Path)?.Split(':');Execute("UPDATE document_locations SET observed_revision_id=$rev,observed_size=$size,observed_mtime=$modified,volume_key=$volume,file_key=$file,version=version+1 WHERE id=(SELECT preferred_location_id FROM documents WHERE id=$doc)",("$rev",id),("$size",bytes.Length),("$modified",sourceVersion),("$volume",physical?.FirstOrDefault()),("$file",physical is {Length:>1}?physical[1]:null),("$doc",document));}
                Execute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,'document.revision',1,$now)",("$doc",document),("$id",id),("$now",Now));tx.Commit();
            }
            return new(revision,bytes,sourceVersion);
        }
    }
    internal void StoreBytes(RevisionRef revision,byte[] bytes)
    {
        Directory.CreateDirectory(ContentDirectory);string path=ContentPath(revision);
        if(File.Exists(path))return;
        if(new DirectoryInfo(ContentDirectory).EnumerateFiles().Sum(f=>f.Length)+bytes.Length>512L*1024*1024)throw new ProtocolException(ErrorCode.ResourceLimit,"Shared PDF snapshots reached this profile's 512 MiB limit. No stored version was removed.");
        string temporary=path+"."+NewId()+".tmp";
        try{File.WriteAllBytes(temporary,bytes);File.Move(temporary,path,false);}finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    public void CollectContent(IEnumerable<string> activeHashes)
    {
        lock(_revisionGate)
        {
            if(!Directory.Exists(ContentDirectory))return;
            var keep=CurrentRevisions().Select(r=>r.Sha256).Concat(activeHashes).ToHashSet(StringComparer.Ordinal);
            lock(_gate)if(NotesEnabled&&Scalar("SELECT name FROM sqlite_master WHERE name='pdf_save_jobs'") is not null)
            {
                foreach(string hash in Strings("SELECT hex(r.sha256) FROM document_revisions r WHERE r.id IN(SELECT base_revision_id FROM pdf_save_jobs WHERE state IN('prepared','staged','replaced','recovery_required') UNION SELECT base_revision_id FROM pdf_writeback_state WHERE requested_generation>completed_generation)"))keep.Add(hash);
            }
            foreach(var file in Directory.EnumerateFiles(ContentDirectory,"*.pdf"))if(!keep.Contains(Path.GetFileNameWithoutExtension(file)))File.Delete(file);
        }
    }
}

public sealed class SharedContent(Catalog catalog):IDisposable
{
    sealed record Session(string Client,RevisionRef Revision){public long LastRead=Environment.TickCount64;public HashSet<long> Unacknowledged=new();}
    readonly Dictionary<string,Session> _sessions=new();readonly object _gate=new();readonly SemaphoreSlim _open=new(1,1);int _queued;
    public void Collect(){lock(_gate)catalog.CollectContent(_sessions.Values.Select(s=>s.Revision.Sha256));}
    public async Task<object> Export(SharedClient client,string document,CancellationToken cancellation)
    {
        if(!catalog.NotesEnabled)throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable shared Notes before exporting.");
        if(Interlocked.Increment(ref _queued)>8){Interlocked.Decrement(ref _queued);throw new ProtocolException(ErrorCode.ResourceLimit,"Too many PDF operations are queued.");}
        bool acquired=false;
        try
        {
            await _open.WaitAsync(cancellation);acquired=true;
            lock(_gate){Sweep();if(_sessions.Count>=8||_sessions.Values.Count(s=>s.Client==client.ClientId)>=2)throw new ProtocolException(ErrorCode.ResourceLimit,"Close an existing PDF stream before exporting.");}
            var snapshot=await Task.Run(()=>catalog.CaptureAnnotationSnapshot(document),cancellation);
            var bytes=await Task.Run(()=>Catalog.GenerateAnnotationPdf(snapshot),cancellation);cancellation.ThrowIfCancellationRequested();
            var revision=snapshot.Source.Revision with{RevisionId="export-"+Guid.NewGuid().ToString("N"),Sha256=Convert.ToHexString(SHA256.HashData(bytes)),ByteLength=bytes.Length};catalog.StoreBytes(revision,bytes);
            lock(_gate){string token=Guid.NewGuid().ToString("N");_sessions[token]=new(client.ClientId,revision);return new{sessionId=token,revision};}
        }
        finally{Interlocked.Decrement(ref _queued);if(acquired)_open.Release();}
    }
    public async Task<object> Open(SharedClient client,string document,string? password,CancellationToken cancellation,bool writesPaused=false)
    {
        if(Interlocked.Increment(ref _queued)>8){Interlocked.Decrement(ref _queued);throw new ProtocolException(ErrorCode.ResourceLimit,"Too many document opens are queued.");}
        bool acquired=false;
        try
        {
            await _open.WaitAsync(cancellation);acquired=true;
            lock(_gate)
            {
                Sweep();string identity=client.ClientId.Split(':')[0];if(_sessions.Count>=8||_sessions.Values.Count(s=>s.Client.Split(':')[0]==identity)>=2)throw new ProtocolException(ErrorCode.ResourceLimit,"Close an existing reader before opening another document.");
            }
            var captured=await Task.Run(()=>writesPaused?catalog.FixedHead(document):catalog.CaptureRevision(document,password:password),cancellation);cancellation.ThrowIfCancellationRequested();
            string? notesReadOnlyReason=null;
            if(catalog.NotesEnabled){var view=await Task.Run(()=>catalog.NotesReadingView(captured),cancellation);captured=view.Source;notesReadOnlyReason=view.ReadOnlyReason;}
            lock(_gate){string token=Guid.NewGuid().ToString("N");_sessions[token]=new(client.ClientId,captured.Revision);return new{sessionId=token,revision=captured.Revision,notesReadOnlyReason};}
        }
        finally{Interlocked.Decrement(ref _queued);if(acquired)_open.Release();}
    }
    public object Read(SharedClient client,string token,string revision,long offset,int length)
    {
        lock(_gate)
        {
            Sweep();if(!_sessions.TryGetValue(token,out var session)||session.Client!=client.ClientId||session.Revision.RevisionId!=revision)throw new ProtocolException(ErrorCode.Forbidden,"This document session is not owned by this client or version.");
            if(offset<0||length is <1 or >184320||offset>=session.Revision.ByteLength)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid content range.");
            if(session.Unacknowledged.Count>=4)throw new ProtocolException(ErrorCode.ResourceLimit,"A reader must acknowledge content before requesting more than four chunks.");
            session.LastRead=Environment.TickCount64;int count=(int)Math.Min(length,session.Revision.ByteLength-offset);byte[] bytes=new byte[count];using var source=File.OpenRead(catalog.ContentPath(session.Revision));source.Position=offset;source.ReadExactly(bytes);
            if(!session.Unacknowledged.Add(offset+count))throw new ProtocolException(ErrorCode.InvalidRequest,"This chunk is still awaiting acknowledgement.");
            // The byte[] converter writes base64 directly. Serializing a base64
            // string HTML-escapes '+' and can inflate a valid chunk past control limits.
            return new{streamId=token,revisionId=revision,offset,length=count,sha256=Convert.ToHexString(SHA256.HashData(bytes)),data=bytes};
        }
    }
    public void Acknowledge(SharedClient client,string token,string revision,long nextOffset)
    {
        lock(_gate)
        {
            Sweep();
            if(!_sessions.TryGetValue(token,out var session)||session.Client!=client.ClientId||session.Revision.RevisionId!=revision)throw new ProtocolException(ErrorCode.Forbidden,"This content stream belongs to another reader.");
            if(!session.Unacknowledged.Remove(nextOffset))throw new ProtocolException(ErrorCode.InvalidRequest,"This content range was not awaiting acknowledgement.");session.LastRead=Environment.TickCount64;
        }
    }
    public void Close(SharedClient client,string token)
    {
        lock(_gate){if(_sessions.TryGetValue(token,out var session)&&session.Client!=client.ClientId)throw new ProtocolException(ErrorCode.Forbidden,"This reader belongs to another client.");_sessions.Remove(token);catalog.CollectContent(_sessions.Values.Select(s=>s.Revision.Sha256));}
    }
    public void Disconnect(string client)
    {lock(_gate){foreach(var token in _sessions.Where(s=>s.Value.Client==client).Select(s=>s.Key).ToArray())_sessions.Remove(token);catalog.CollectContent(_sessions.Values.Select(s=>s.Revision.Sha256));}}
    void Sweep(){var expired=_sessions.Where(s=>Environment.TickCount64-s.Value.LastRead>120000).Select(s=>s.Key).ToArray();foreach(var token in expired)_sessions.Remove(token);if(expired.Length>0)catalog.CollectContent(_sessions.Values.Select(s=>s.Revision.Sha256));}
    public void Dispose(){lock(_gate)_sessions.Clear();_open.Dispose();}
}
