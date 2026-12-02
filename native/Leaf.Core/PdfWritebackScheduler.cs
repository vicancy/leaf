namespace Leaf.Core;

public sealed class PdfWritebackScheduler(Catalog catalog,Func<bool>? paused=null,Action<string>? changed=null)
{
    long lastCleanup;
    public async Task Run(CancellationToken cancellation)
    {
        try{while(!cancellation.IsCancellationRequested){await Task.Run(Tick);await Task.Delay(250,cancellation);}}
        catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
    }
    public void Tick()
    {
        if(!catalog.WritebackEnabled||paused?.Invoke()==true)return;
        if(Environment.TickCount64-lastCleanup>5000){catalog.PruneSaveHistory();lastCleanup=Environment.TickCount64;}
        foreach(var job in catalog.ActiveSaveJobs())Execute(job.DocumentId,job);
        foreach(string document in catalog.DueWritebacks())Execute(document,null);
    }
    public void Recover(){if(catalog.WritebackEnabled&&paused?.Invoke()!=true)foreach(var job in catalog.ActiveSaveJobs())Execute(job.DocumentId,job);}
    void Execute(string document,PdfSaveJob? job)
    {
        try{job??=catalog.PrepareSaveJob(document);if(job is not null)catalog.ExecuteSaveJob(job);}
        catch(PdfWritebackBlockedException error){catalog.FailSaveJob(document,job,error.Reason,false);}
        catch(UnauthorizedAccessException){catalog.FailSaveJob(document,job,"ReadOnly",false);}
        catch(IOException error){File.WriteAllText(Path.Combine(catalog.DataDirectory,"pdf-writeback-error.json"),System.Text.Json.JsonSerializer.Serialize(new{document,jobId=job?.Id,error=error.ToString()}));catalog.FailSaveJob(document,job,"FileBusy",true);}
        catch(Leaf.Shared.ProtocolException error){catalog.FailSaveJob(document,job,error.Code.ToString(),false);}
        catch(Exception error)when(error is InvalidDataException or InvalidOperationException or ArgumentException){catalog.FailSaveJob(document,job,"RecoveryRequired",false);}
        changed?.Invoke(document);
    }
}
public sealed partial class Catalog
{
    internal void FailSaveJob(string document,PdfSaveJob? job,string reason,bool transient)
    {
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            // A reserved source or completed file replacement must be recovered from
            // this exact job, never retried by appending a freshly captured snapshot.
            string? state=job is null?null:Scalar("SELECT state FROM pdf_save_jobs WHERE id=$id",("$id",job.Id)) as string;
            bool uncertain=job is not null&&(state=="replaced"||File.Exists(job.BackupPath));
            int retries=Convert.ToInt32(Scalar("SELECT retry_count FROM pdf_writeback_state WHERE document_id=$doc",("$doc",document)));
            bool retry=transient&&!uncertain&&retries<3;
            if(job is not null)Execute("UPDATE pdf_save_jobs SET state=$state,failure_code=$reason,updated_at=$now WHERE id=$id",("$state",uncertain?"recovery_required":transient?"failed":"conflict"),("$reason",reason),("$now",WritebackNow),("$id",job.Id));
            if(retry)Execute("UPDATE pdf_writeback_state SET state='retry_wait',block_reason=NULL,retry_count=retry_count+1,next_attempt_at=$next,updated_at=$now WHERE document_id=$doc",("$next",WritebackNow+(1000L<<retries)),("$now",WritebackNow),("$doc",document));
            else BlockWriteback(document,uncertain?"RecoveryRequired":reason);
            tx.Commit();
        }
    }
    public object RetryWriteback(string document)
    {
        if(!WritebackEnabled)throw new InvalidOperationException("Automatic PDF saving is not enabled.");
        lock(_revisionGate)lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            var job=Rows("SELECT id,target_path,backup_path,result_sha256 FROM pdf_save_jobs WHERE document_id='"+document.Replace("'","''")+"' AND state='recovery_required'").SingleOrDefault();
            if(job is not null)
            {
                string path=(string)job[1],backup=(string)job[2],hash=Convert.ToHexString((byte[])job[3]);
                if(File.Exists(path)&&SafePdfPublish.Hash(path)!=hash)throw new PdfWritebackBlockedException("SourceChanged");
                if(!File.Exists(path)&&!File.Exists(backup))throw new PdfWritebackBlockedException("RecoveryRequired");
                Execute("UPDATE pdf_save_jobs SET state='staged' WHERE id=$id",("$id",job[0]));
            }
            else
            {
                RebaseWriteback(document);
                using var q=Command("SELECT l.local_path,w.base_revision_id FROM pdf_writeback_state w JOIN document_locations l ON l.id=w.target_location_id WHERE w.document_id=$doc",("$doc",document));using var r=q.ExecuteReader();
                if(!r.Read())throw new PdfWritebackBlockedException("NoWritableOriginal");string path=r.GetString(0),revision=r.GetString(1);r.Close();
                string expected=Convert.ToHexString((byte[])Scalar("SELECT sha256 FROM document_revisions WHERE id=$id",("$id",revision))!);
                if(SafePdfPublish.Hash(path)!=expected)throw new PdfWritebackBlockedException("SourceChanged");
            }
            Execute("UPDATE pdf_writeback_state SET state='ready',block_reason=NULL,retry_count=0,next_attempt_at=CASE WHEN requested_generation>completed_generation THEN $now ELSE NULL END,updated_at=$now WHERE document_id=$doc",("$now",WritebackNow),("$doc",document));tx.Commit();return WritebackStatus(document);
        }
    }
}
