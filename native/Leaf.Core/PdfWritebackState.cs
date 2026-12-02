using Leaf.Shared;
using System.Text.Json;

namespace Leaf.Core;

public sealed partial class Catalog
{
    internal long WritebackNow=>_readingClock.GetUtcNow().ToUnixTimeMilliseconds();
    public bool WritebackEnabled=>NotesEnabled&&Setting("notesAutoWriteback")=="true";
    internal void CreateWritebackSchema()
    {
        lock(_gate)
        {
            if(Scalar("SELECT name FROM sqlite_master WHERE name='pdf_writeback_state'") is not null)return;
            using var tx=_db.BeginTransaction();using var resource=new StreamReader(typeof(Catalog).Assembly.GetManifestResourceStream("Leaf.Core.WritebackSchema.sql")!);Execute(resource.ReadToEnd());
            Execute("ALTER TABLE pdf_save_jobs ADD COLUMN target_path TEXT NOT NULL DEFAULT '';ALTER TABLE pdf_save_jobs ADD COLUMN backup_path TEXT NOT NULL DEFAULT '';");tx.Commit();
        }
    }
    void QueueWriteback(string document)
    {
        if(!WritebackEnabled)return;
        RebaseWriteback(document);
        long now=WritebackNow;
        var location=Rows("SELECT l.id,l.local_path,l.availability,d.current_revision_id FROM documents d LEFT JOIN document_locations l ON l.id=d.preferred_location_id AND l.retired_at IS NULL WHERE d.id='"+document.Replace("'","''")+"'").Single();
        bool writable=location[0] is string&&location[1] is string&&Equals(location[2],"available")&&location[3] is string;
        Execute("""
            INSERT INTO pdf_writeback_state(document_id,target_location_id,base_revision_id,requested_generation,completed_generation,pending_since,next_attempt_at,state,block_reason,retry_count,updated_at)
            VALUES($doc,$target,$base,1,0,$now,$due,$state,$reason,0,$now)
            ON CONFLICT(document_id) DO UPDATE SET requested_generation=requested_generation+1,
              pending_since=COALESCE(pending_since,$now),next_attempt_at=CASE WHEN state='blocked' THEN NULL ELSE MIN(COALESCE(pending_since,$now)+5000,$now+1000) END,updated_at=$now
            """,("$doc",document),("$target",location[0]),("$base",location[3]),("$now",now),("$due",writable?now+1000:null),("$state",writable?"ready":"blocked"),("$reason",writable?null:"NoWritableOriginal"));
    }
    void RebaseWriteback(string document)
    {
        // A newly verified head can receive new edits. Old anchors remain marked
        // NeedsReview; a prepared or uncertain publication keeps its exact job.
        Execute("""
            UPDATE pdf_writeback_state AS w
            SET target_location_id=d.preferred_location_id,base_revision_id=d.current_revision_id,
              state='ready',block_reason=NULL,retry_count=0,
              next_attempt_at=CASE WHEN requested_generation>completed_generation THEN $now ELSE NULL END,updated_at=$now
            FROM documents d JOIN document_locations l ON l.id=d.preferred_location_id
            WHERE w.document_id=$doc AND d.id=w.document_id AND d.deleted_at IS NULL
              AND l.retired_at IS NULL AND l.availability='available'
              AND (w.base_revision_id IS NOT d.current_revision_id OR w.target_location_id IS NOT d.preferred_location_id)
              AND EXISTS(SELECT 1 FROM note_revision_imports n WHERE n.revision_id=d.current_revision_id)
              AND NOT EXISTS(SELECT 1 FROM pdf_save_jobs j WHERE j.document_id=w.document_id AND j.state IN('prepared','staged','replaced','recovery_required'))
            """,("$doc",document),("$now",WritebackNow));
    }
    public object WritebackStatus(string document)
    {
        lock(_gate)
        {
            RequireDocument(document);
            if(!WritebackEnabled)return new{state="library_only",message="Saved in Leaf",requestedGeneration="0",completedGeneration="0"};
            bool unpublished=Convert.ToInt32(Scalar("SELECT EXISTS(SELECT 1 FROM annotations a JOIN documents d ON d.id=a.document_id LEFT JOIN pdf_annotation_bindings b ON b.revision_id=d.current_revision_id AND b.annotation_id=a.id WHERE a.document_id=$doc AND a.kind<>'unsupported' AND ((a.deleted_at IS NULL AND (b.published_version IS NULL OR b.published_version<a.version OR b.present=0)) OR (a.deleted_at IS NOT NULL AND b.present=1)))",("$doc",document)))!=0;
            using var q=Command("SELECT requested_generation,completed_generation,state,block_reason,retry_count FROM pdf_writeback_state WHERE document_id=$doc",("$doc",document));using var r=q.ExecuteReader();
            const string retained="Saved in Leaf · Imported or unconfirmed notes are not in the PDF. Review them or export a copy.";
            if(!r.Read())return new{state=unpublished?"library_only":"saved",message=unpublished?retained:"Saved",requestedGeneration="0",completedGeneration="0"};
            string state=r.GetString(2)=="blocked"?"blocked":r.GetInt64(0)==r.GetInt64(1)?unpublished?"library_only":"saved":"saving";
            string? reason=r.IsDBNull(3)?null:r.GetString(3);
            string explanation=reason switch{"SourceChanged"=>"The original PDF changed. Reopen it to review, or export a copy.","ReadOnly"=>"The original PDF is read-only. Export a copy.","MultipleHardLinks"=>"The original has linked file names. Export a separate copy.","FileBusy"=>"Another app is using this file. Close it and retry.","RecoveryRequired"=>"PDF recovery needs attention. Your notes are kept; export a copy.","NoWritableOriginal"=>"No writable original is available. Export a copy.",_=>"PDF saving needs attention. Your notes are kept; export a copy."};
            return new{state,message=state=="saved"?"Saved":state=="saving"?"Saving PDF…":state=="library_only"?retained:"Saved in Leaf · "+explanation,requestedGeneration=r.GetInt64(0).ToString(),completedGeneration=r.GetInt64(1).ToString(),reason,retries=r.GetInt32(4)};
        }
    }
    public bool HasWritebackWork
    {get{if(!WritebackEnabled)return false;lock(_gate)return Convert.ToInt32(Scalar("SELECT count(*) FROM pdf_writeback_state WHERE requested_generation>completed_generation AND state<>'blocked'"))>0;}}
    internal List<string> DueWritebacks()
    {lock(_gate)return Strings("SELECT document_id FROM pdf_writeback_state WHERE state<>'blocked' AND requested_generation>completed_generation AND next_attempt_at<="+WritebackNow+" ORDER BY next_attempt_at LIMIT 16");}
    public void WakeWriteback(string document)
    {if(!WritebackEnabled)return;lock(_gate)Execute("UPDATE pdf_writeback_state SET next_attempt_at=$now WHERE document_id=$doc AND state<>'blocked' AND requested_generation>completed_generation",("$now",WritebackNow),("$doc",document));}
    internal void BlockWriteback(string document,string reason)
    {lock(_gate)Execute("UPDATE pdf_writeback_state SET state='blocked',block_reason=$reason,next_attempt_at=NULL,updated_at=$now WHERE document_id=$doc",("$doc",document),("$reason",reason),("$now",WritebackNow));}
}
