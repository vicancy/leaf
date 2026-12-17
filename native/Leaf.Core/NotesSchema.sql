CREATE TABLE annotations (
    id TEXT NOT NULL PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES documents(id),
    anchor_revision_id TEXT NOT NULL,
    page_index INTEGER NOT NULL CHECK (page_index >= 0),
    kind TEXT NOT NULL CHECK (kind IN ('highlight','underline','region','note','ink','unsupported')),
    comment TEXT NOT NULL DEFAULT '' CHECK (length(comment) <= 8000 AND instr(comment, char(0)) = 0),
    excerpt TEXT NOT NULL DEFAULT '' CHECK (length(excerpt) <= 8000 AND instr(excerpt, char(0)) = 0),
    color_rgb INTEGER NOT NULL DEFAULT 14923090 CHECK (color_rgb BETWEEN 0 AND 16777215),
    opacity REAL NOT NULL DEFAULT 1.0 CHECK (opacity BETWEEN 0.0 AND 1.0),
    geometry_version INTEGER NOT NULL DEFAULT 1 CHECK (geometry_version = 1),
    geometry_json TEXT CHECK (geometry_json IS NULL OR length(CAST(geometry_json AS BLOB)) <= 131072),
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    deleted_at INTEGER,
    UNIQUE(document_id, id),
    FOREIGN KEY (document_id, anchor_revision_id) REFERENCES document_revisions(document_id, id),
    CHECK (CASE WHEN geometry_json IS NULL THEN kind = 'unsupported'
        WHEN json_valid(geometry_json) THEN json_type(geometry_json) = 'object' ELSE 0 END)
) STRICT;
CREATE INDEX annotations_page ON annotations(document_id, page_index, id) WHERE deleted_at IS NULL;
CREATE INDEX annotations_owner ON annotations(document_id);
CREATE TRIGGER annotation_page_insert BEFORE INSERT ON annotations BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid annotation anchor') END;
END;
CREATE TRIGGER annotation_page_update BEFORE UPDATE OF document_id, anchor_revision_id, page_index ON annotations BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid annotation anchor') END;
END;

CREATE TABLE pdf_annotation_bindings (
    document_id TEXT NOT NULL,
    revision_id TEXT NOT NULL,
    annotation_id TEXT NOT NULL,
    published_version INTEGER NOT NULL CHECK (published_version > 0),
    present INTEGER NOT NULL CHECK (present IN (0,1)),
    page_index INTEGER,
    pdf_nm TEXT,
    fingerprint BLOB CHECK (fingerprint IS NULL OR length(fingerprint) = 32),
    index_hint INTEGER CHECK (index_hint IS NULL OR index_hint >= 0),
    PRIMARY KEY(revision_id, annotation_id),
    FOREIGN KEY (document_id, revision_id) REFERENCES document_revisions(document_id, id),
    FOREIGN KEY (document_id, annotation_id) REFERENCES annotations(document_id, id),
    CHECK ((present = 1 AND page_index IS NOT NULL AND page_index >= 0)
        OR (present = 0 AND page_index IS NULL AND index_hint IS NULL AND pdf_nm IS NULL AND fingerprint IS NULL))
) STRICT;
CREATE INDEX bindings_annotation ON pdf_annotation_bindings(annotation_id, revision_id);
CREATE UNIQUE INDEX bindings_object ON pdf_annotation_bindings(revision_id, page_index, index_hint)
    WHERE present = 1 AND index_hint IS NOT NULL;
CREATE TRIGGER binding_valid BEFORE INSERT ON pdf_annotation_bindings BEGIN
    SELECT CASE WHEN NEW.present = 1 AND NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid PDF binding page') END;
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM annotations WHERE id = NEW.annotation_id
        AND document_id = NEW.document_id AND version >= NEW.published_version)
        THEN RAISE(ABORT, 'Cannot publish an unknown annotation version') END;
END;
CREATE TRIGGER binding_immutable BEFORE UPDATE ON pdf_annotation_bindings BEGIN
    SELECT RAISE(ABORT, 'A PDF revision binding is immutable');
END;


CREATE TABLE note_revision_imports(revision_id TEXT PRIMARY KEY REFERENCES document_revisions(id),manifest_json TEXT NOT NULL);
