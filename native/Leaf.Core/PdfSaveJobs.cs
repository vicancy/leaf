using Leaf.Shared;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace Leaf.Core;

internal sealed record PdfSaveJob(string Id,string DocumentId,string TargetId,string LockKey,long LocationVersion,string BaseRevision,string BasePath,long Generation,string State,string? ResultHash,string? StagePath,string TargetPath,string BackupPath);
public sealed partial class Catalog
{
    static readonly JsonSerializerOptions SnapshotJson=new(Wire.Json){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    internal Action<string>? WritebackCheckpoint {get;set;}
    internal IReadOnlyList<PdfSaveJob> ActiveSaveJobs()
    {
        lock(_gate)
        {
            using var q=Command("SELECT id,document_id,target_location_id,target_lock_key,expected_location_version,base_revision_id,base_content_key,writeback_generation,state,result_sha256,staging_content_key,target_path,backup_path FROM pdf_save_jobs WHERE state IN('prepared','staged','replaced') ORDER BY created_at");using var r=q.ExecuteReader();var jobs=new List<PdfSaveJob>();
            while(r.Read())jobs.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4),r.GetString(5),r.GetString(6),r.GetInt64(7),r.GetString(8),r.IsDBNull(9)?null:Convert.ToHexString((byte[])r.GetValue(9)),r.IsDBNull(10)?null:r.GetString(10),r.GetString(11),r.GetString(12)));return jobs;
        }
    }
    internal PdfSaveJob? PrepareSaveJob(string document)
    {
        lock(_revisionGate)
        {
            var snapshot=CaptureAnnotationSnapshot(document);
            lock(_gate)
            {
                using var tx=_db.BeginTransaction();
                if(Scalar("SELECT id FROM pdf_save_jobs WHERE document_id=$doc AND state IN('prepared','staged','replaced','recovery_required')",("$doc",document)) is not null)return null;
                using var q=Command("SELECT w.target_location_id,w.base_revision_id,w.requested_generation,l.local_path,l.volume_key||':'||l.file_key,l.version FROM pdf_writeback_state w JOIN document_locations l ON l.id=w.target_location_id WHERE w.document_id=$doc AND w.state<>'blocked' AND w.requested_generation>w.completed_generation AND l.retired_at IS NULL",("$doc",document));
                string target,baseRevision,path,key;long generation,version;
                using(var r=q.ExecuteReader()){if(!r.Read())throw new PdfWritebackBlockedException("NoWritableOriginal");target=r.GetString(0);baseRevision=r.GetString(1);generation=r.GetInt64(2);path=r.GetString(3);if(r.IsDBNull(4))throw new PdfWritebackBlockedException("NoStableFileIdentity");key=r.GetString(4);version=r.GetInt64(5);}
                if(baseRevision!=snapshot.Source.Revision.RevisionId)throw new PdfWritebackBlockedException("SourceChanged");
                string id=NewId(),backup=Path.Combine(Path.GetDirectoryName(path)!,".leaf-source-"+id+".pdf");
                Execute("INSERT INTO pdf_save_jobs(id,document_id,target_location_id,target_lock_key,expected_location_version,base_revision_id,base_content_key,writeback_generation,state,created_at,updated_at,target_path,backup_path) VALUES($id,$doc,$target,$key,$version,$base,$source,$generation,'prepared',$now,$now,$path,$backup)",("$id",id),("$doc",document),("$target",target),("$key",key),("$version",version),("$base",baseRevision),("$source",ContentPath(snapshot.Source.Revision)),("$generation",generation),("$now",WritebackNow),("$path",path),("$backup",backup));
                foreach(var note in snapshot.Notes.Where(n=>!n.NeedsReview&&n.Kind!="unsupported"))Execute("INSERT INTO pdf_save_job_items VALUES($job,$doc,$id,$version,$action,$snapshot)",("$job",id),("$doc",document),("$id",note.Id),("$version",note.Version),("$action",note.Deleted?"delete":"upsert"),("$snapshot",JsonSerializer.Serialize(note,SnapshotJson)));
                tx.Commit();return new(id,document,target,key,version,baseRevision,ContentPath(snapshot.Source.Revision),generation,"prepared",null,null,path,backup);
            }
        }
    }
    AnnotationSnapshot SaveJobSnapshot(PdfSaveJob job)
    {
        RevisionRef revision;LibraryAnnotation[] notes;var bindings=new List<PdfAnnotation>();
        lock(_gate)
        {
            using var q=Command("SELECT document_id,id,sha256,byte_length,page_count,anchor_epoch_revision_id FROM document_revisions WHERE id=$id",("$id",job.BaseRevision));using var r=q.ExecuteReader();if(!r.Read())throw new PdfWritebackBlockedException("RecoveryRequired");revision=RevisionRow(r);r.Close();
            notes=Strings("SELECT snapshot_json FROM pdf_save_job_items WHERE job_id='"+job.Id+"' ORDER BY annotation_id").Select(raw=>JsonSerializer.Deserialize<LibraryAnnotation>(raw,Wire.Json)!).ToArray();
            using var b=Command("SELECT page_index,index_hint,pdf_nm,fingerprint FROM pdf_annotation_bindings WHERE revision_id=$rev AND present=1",("$rev",job.BaseRevision));using var br=b.ExecuteReader();while(br.Read())bindings.Add(new(br.GetInt32(0),br.GetInt32(1),br.GetString(2),"bound",null,"","","",Convert.ToHexString((byte[])br.GetValue(3))));
        }
        var bytes=File.ReadAllBytes(job.BasePath);if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=revision.Sha256)throw new PdfWritebackBlockedException("RecoveryRequired");
        return new(new(revision,bytes,0),notes,bindings);
    }
    internal void ExecuteSaveJob(PdfSaveJob original)
    {
        lock(_revisionGate)
        {
            var job=original;var snapshot=SaveJobSnapshot(job);
            WritebackCheckpoint?.Invoke("prepared");
            if(job.State=="prepared")
            {
                using(var source=new PdfDocument(snapshot.Source.Bytes))if(source.ReadOnly)throw new PdfWritebackBlockedException("ReadOnly");
                string stage=Path.Combine(Path.GetDirectoryName(job.TargetPath)!,".leaf-stage-"+job.Id+".pdf");
                var bytes=File.Exists(stage)?File.ReadAllBytes(stage):GenerateAnnotationPdf(snapshot);ValidateSavedPdf(snapshot,bytes);
                string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                if(!File.Exists(stage))using(var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bytes);output.Flush(true);}
                WritebackCheckpoint?.Invoke("staging-written");
                lock(_gate)Execute("UPDATE pdf_save_jobs SET state='staged',result_sha256=$hash,staging_content_key=$stage,updated_at=$now WHERE id=$id",("$hash",Convert.FromHexString(hash)),("$stage",stage),("$now",WritebackNow),("$id",job.Id));
                job=job with{State="staged",ResultHash=hash,StagePath=stage};WritebackCheckpoint?.Invoke("staged");
            }
            bool exists=File.Exists(job.TargetPath);string? actual=exists?SafePdfPublish.Hash(job.TargetPath):null;
            if(actual!=job.ResultHash)
            {
                if(job.StagePath is null||!File.Exists(job.StagePath)||SafePdfPublish.Hash(job.StagePath)!=job.ResultHash)throw new PdfWritebackBlockedException("RecoveryRequired");
                lock(_gate)
                {
                    if(HeadRevision(job.DocumentId)?.RevisionId!=job.BaseRevision||Convert.ToInt64(Scalar("SELECT version FROM document_locations WHERE id=$id AND retired_at IS NULL",("$id",job.TargetId)))!=job.LocationVersion)throw new PdfWritebackBlockedException("SourceChanged");
                }
                if(!exists)
                {
                    if(!File.Exists(job.BackupPath)||SafePdfPublish.Hash(job.BackupPath)!=snapshot.Source.Revision.Sha256)throw new PdfWritebackBlockedException("RecoveryRequired");
                    File.Move(job.StagePath,job.TargetPath,false);WritebackCheckpoint?.Invoke("published");
                }
                else
                {
                    if(actual!=snapshot.Source.Revision.Sha256)throw new PdfWritebackBlockedException("SourceChanged");
                    SafePdfPublish.Publish(job.TargetPath,job.StagePath,job.BackupPath,job.LockKey,snapshot.Source.Revision.Sha256,WritebackCheckpoint);
                }
            }
            lock(_gate)Execute("UPDATE pdf_save_jobs SET state='replaced',updated_at=$now WHERE id=$id",("$now",WritebackNow),("$id",job.Id));
            WritebackCheckpoint?.Invoke("replaced");PublishSaveJob(job,snapshot);WritebackCheckpoint?.Invoke("committed");
            if(Path.GetFileName(job.BackupPath)==".leaf-source-"+job.Id+".pdf")SafePdfPublish.RemoveGenerated(job.BackupPath,snapshot.Source.Revision.Sha256);
            PruneSaveHistory();
        }
    }
    internal void PruneSaveHistory()
    {
        List<object[]> terminal;lock(_gate)terminal=Rows("SELECT j.id,j.state,j.staging_content_key,j.result_sha256,j.backup_path,r.sha256 FROM pdf_save_jobs j JOIN document_revisions r ON r.id=j.base_revision_id WHERE j.state IN('committed','failed','conflict')");
        foreach(var row in terminal)
        {
            if(row[2] is string stage&&row[3] is byte[] hash&&Path.GetFileName(stage)==".leaf-stage-"+(string)row[0]+".pdf")SafePdfPublish.RemoveGenerated(stage,Convert.ToHexString(hash));
            if((string)row[1]=="committed"&&row[4] is string backup&&Path.GetFileName(backup)==".leaf-source-"+(string)row[0]+".pdf")SafePdfPublish.RemoveGenerated(backup,Convert.ToHexString((byte[])row[5]));
            // Keep durable ownership and expected hashes until cleanup actually succeeds.
            if(row[2] is string retainedStage&&File.Exists(retainedStage)||row[4] is string retainedSource&&File.Exists(retainedSource))continue;
            lock(_gate)Execute("DELETE FROM pdf_save_jobs WHERE id=$id AND id NOT IN(SELECT id FROM pdf_save_jobs ORDER BY created_at DESC,id DESC LIMIT 32)",("$id",row[0]));
        }
        lock(_gate)
        {
            Execute("DELETE FROM pdf_annotation_bindings WHERE revision_id NOT IN(SELECT current_revision_id FROM documents WHERE current_revision_id IS NOT NULL UNION SELECT base_revision_id FROM pdf_save_jobs UNION SELECT result_revision_id FROM pdf_save_jobs WHERE result_revision_id IS NOT NULL UNION SELECT anchor_revision_id FROM annotations)");
        }
    }
    static void ValidateSavedPdf(AnnotationSnapshot snapshot,byte[] bytes)
    {
        using var before=new PdfDocument(snapshot.Source.Bytes);using var after=new PdfDocument(bytes);
        if(JsonSerializer.Serialize(before.PageManifest())!=JsonSerializer.Serialize(after.PageManifest()))throw new PdfWritebackBlockedException("PageGeometryChanged");
        var actual=after.ReadCanonicalAnnotations();
        var unknownBefore=before.ReadCanonicalAnnotations().Where(n=>n.Kind=="unsupported").Select(n=>$"{n.PageIndex}:{n.Fingerprint}").Order(StringComparer.Ordinal);
        var unknownAfter=actual.Where(n=>n.Kind=="unsupported").Select(n=>$"{n.PageIndex}:{n.Fingerprint}").Order(StringComparer.Ordinal);
        if(!unknownBefore.SequenceEqual(unknownAfter))throw new PdfWritebackBlockedException("UnknownAnnotationChanged");
        foreach(var note in snapshot.Notes.Where(n=>!n.Deleted&&!n.NeedsReview&&n.Kind!="unsupported"))
        {
            var found=actual.Where(a=>a.Nm==note.Id).ToArray();if(found.Length!=1||found[0].Comment!=note.Comment||found[0].Excerpt!=note.Excerpt||found[0].Color!=note.Color)throw new PdfWritebackBlockedException("AnnotationVerificationFailed");
            var a=found[0].Geometry!.Coordinates().SelectMany(p=>p).ToArray();var b=note.Geometry!.Coordinates().SelectMany(p=>p).ToArray();if(a.Length!=b.Length||a.Zip(b).Any(p=>Math.Abs(p.First-p.Second)>.001))throw new PdfWritebackBlockedException("AnnotationVerificationFailed");
        }
        for(int page=1;page<=before.PageCount;page++)if(!before.Text(page).SequenceEqual(after.Text(page))||!before.Render(page,200,includeAnnotations:false).Pixels.AsSpan().SequenceEqual(after.Render(page,200,includeAnnotations:false).Pixels))throw new PdfWritebackBlockedException("PageContentChanged");
    }
    void PublishSaveJob(PdfSaveJob job,AnnotationSnapshot snapshot)
    {
        var bytes=File.ReadAllBytes(job.TargetPath);if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))!=job.ResultHash)throw new PdfWritebackBlockedException("RecoveryRequired");
        using var pdf=new PdfDocument(bytes);var annotations=pdf.ReadCanonicalAnnotations();string manifest=JsonSerializer.Serialize(pdf.PageManifest(),Wire.Json);string revisionId=NewId();var revision=snapshot.Source.Revision with{RevisionId=revisionId,Sha256=job.ResultHash!,ByteLength=bytes.Length};StoreBytes(revision,bytes);
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();if(HeadRevision(job.DocumentId)?.RevisionId!=job.BaseRevision)throw new PdfWritebackBlockedException("RecoveryRequired");
            Execute("INSERT INTO document_revisions VALUES($id,$doc,$hash,$length,$pages,$parent,$epoch,'leaf_annotations',$now)",("$id",revisionId),("$doc",job.DocumentId),("$hash",Convert.FromHexString(job.ResultHash!)),("$length",bytes.Length),("$pages",pdf.PageCount),("$parent",job.BaseRevision),("$epoch",revision.AnchorEpochRevisionId),("$now",WritebackNow));
            Execute("UPDATE documents SET current_revision_id=$rev WHERE id=$doc",("$rev",revisionId),("$doc",job.DocumentId));
            var identity=FileIdentity(job.TargetPath)?.Split(':');var info=new FileInfo(job.TargetPath);
            Execute("UPDATE document_locations SET observed_revision_id=$rev,observed_size=$size,observed_mtime=$mtime,volume_key=$volume,file_key=$file,version=version+1 WHERE id=$id",("$rev",revisionId),("$size",bytes.Length),("$mtime",info.LastWriteTimeUtc.Ticks),("$volume",identity?[0]),("$file",identity?[1]),("$id",job.TargetId));
            foreach(var note in snapshot.Notes)BindAnnotation(job.DocumentId,revisionId,note.Id,note.Version,note.Deleted?null:annotations.Single(n=>n.Nm==note.Id));
            Execute("INSERT INTO note_revision_imports VALUES($id,$manifest)",("$id",revisionId),("$manifest",manifest));
            Execute("UPDATE pdf_save_jobs SET state='committed',result_revision_id=$rev,updated_at=$now WHERE id=$id",("$rev",revisionId),("$now",WritebackNow),("$id",job.Id));
            Execute("UPDATE pdf_writeback_state SET completed_generation=$generation,base_revision_id=$rev,state='ready',block_reason=NULL,retry_count=0,pending_since=CASE WHEN requested_generation=$generation THEN NULL ELSE $now END,next_attempt_at=CASE WHEN requested_generation=$generation THEN NULL ELSE $now+1000 END,updated_at=$now WHERE document_id=$doc",("$generation",job.Generation),("$rev",revisionId),("$doc",job.DocumentId),("$now",WritebackNow));
            Execute("INSERT INTO change_log(document_id,entity_id,kind,version,created_at) VALUES($doc,$id,'pdf.saved',$version,$now)",("$doc",job.DocumentId),("$id",job.Id),("$version",job.Generation),("$now",WritebackNow));tx.Commit();
        }
    }
}
