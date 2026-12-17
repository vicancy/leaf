CREATE TABLE pdf_writeback_state (
    document_id TEXT NOT NULL PRIMARY KEY REFERENCES documents(id),
    target_location_id TEXT,
    base_revision_id TEXT,
    requested_generation INTEGER NOT NULL DEFAULT 0 CHECK (requested_generation >= 0),
    completed_generation INTEGER NOT NULL DEFAULT 0 CHECK (completed_generation >= 0),
    pending_since INTEGER,
    next_attempt_at INTEGER,
    state TEXT NOT NULL DEFAULT 'ready' CHECK (state IN ('ready','retry_wait','blocked')),
    block_reason TEXT,
    retry_count INTEGER NOT NULL DEFAULT 0 CHECK (retry_count >= 0),
    updated_at INTEGER NOT NULL,
    FOREIGN KEY (document_id, target_location_id) REFERENCES document_locations(document_id, id),
    FOREIGN KEY (document_id, base_revision_id) REFERENCES document_revisions(document_id, id),
    CHECK (completed_generation <= requested_generation),
    CHECK ((requested_generation = completed_generation AND pending_since IS NULL AND next_attempt_at IS NULL)
        OR (requested_generation > completed_generation AND pending_since IS NOT NULL)),
    CHECK ((state = 'blocked' AND block_reason IS NOT NULL AND next_attempt_at IS NULL)
        OR (state <> 'blocked' AND block_reason IS NULL AND target_location_id IS NOT NULL AND base_revision_id IS NOT NULL
            AND (requested_generation = completed_generation OR next_attempt_at IS NOT NULL)))
) STRICT;
CREATE INDEX writeback_due ON pdf_writeback_state(next_attempt_at, document_id)
    WHERE requested_generation > completed_generation AND state <> 'blocked';

CREATE TABLE pdf_save_jobs (
    id TEXT NOT NULL PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES documents(id),
    target_location_id TEXT NOT NULL,
    target_lock_key TEXT NOT NULL,
    target_path TEXT NOT NULL DEFAULT '',
    backup_path TEXT NOT NULL DEFAULT '',
    expected_location_version INTEGER NOT NULL CHECK (expected_location_version > 0),
    base_revision_id TEXT NOT NULL,
    base_content_key TEXT NOT NULL,
    writeback_generation INTEGER NOT NULL CHECK (writeback_generation > 0),
    result_revision_id TEXT,
    state TEXT NOT NULL CHECK (state IN ('prepared','staged','replaced','committed','conflict','failed','recovery_required')),
    result_sha256 BLOB CHECK (result_sha256 IS NULL OR length(result_sha256) = 32),
    staging_content_key TEXT,
    failure_code TEXT,
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    UNIQUE(document_id, id),
    FOREIGN KEY (document_id) REFERENCES pdf_writeback_state(document_id),
    FOREIGN KEY (document_id, target_location_id) REFERENCES document_locations(document_id, id),
    FOREIGN KEY (document_id, base_revision_id) REFERENCES document_revisions(document_id, id),
    FOREIGN KEY (document_id, result_revision_id) REFERENCES document_revisions(document_id, id),
    CHECK (state NOT IN ('staged','replaced','committed','recovery_required')
        OR (result_sha256 IS NOT NULL AND staging_content_key IS NOT NULL)),
    CHECK (state <> 'committed' OR result_revision_id IS NOT NULL)
) STRICT;
CREATE UNIQUE INDEX save_jobs_active_target ON pdf_save_jobs(target_location_id)
    WHERE state IN ('prepared','staged','replaced','recovery_required');
CREATE UNIQUE INDEX save_jobs_active_file ON pdf_save_jobs(target_lock_key)
    WHERE state IN ('prepared','staged','replaced','recovery_required');
CREATE UNIQUE INDEX save_jobs_active_document ON pdf_save_jobs(document_id)
    WHERE state IN ('prepared','staged','replaced','recovery_required');
CREATE TRIGGER save_job_generation BEFORE INSERT ON pdf_save_jobs BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM pdf_writeback_state w
        WHERE w.document_id = NEW.document_id AND w.target_location_id = NEW.target_location_id
          AND w.base_revision_id = NEW.base_revision_id AND w.state <> 'blocked'
          AND NEW.writeback_generation > w.completed_generation
          AND NEW.writeback_generation <= w.requested_generation)
        THEN RAISE(ABORT, 'Save job must capture outstanding work for its target') END;
END;
CREATE TABLE pdf_save_job_items (
    job_id TEXT NOT NULL,
    document_id TEXT NOT NULL,
    annotation_id TEXT NOT NULL,
    annotation_version INTEGER NOT NULL CHECK (annotation_version > 0),
    action TEXT NOT NULL CHECK (action IN ('upsert','delete')),
    snapshot_json TEXT NOT NULL CHECK (CASE WHEN json_valid(snapshot_json)
        THEN json_type(snapshot_json) = 'object' AND length(CAST(snapshot_json AS BLOB)) <= 262144 ELSE 0 END),
    PRIMARY KEY(job_id, annotation_id),
    FOREIGN KEY (document_id, job_id) REFERENCES pdf_save_jobs(document_id, id) ON DELETE CASCADE,
    FOREIGN KEY (document_id, annotation_id) REFERENCES annotations(document_id, id)
) STRICT;
CREATE INDEX save_items_annotation ON pdf_save_job_items(annotation_id);
CREATE TRIGGER save_item_immutable BEFORE UPDATE ON pdf_save_job_items BEGIN
    SELECT RAISE(ABORT, 'Save snapshot items are immutable');
END;
