-- Runtime R3 schema. Based on the reviewed target model; compatibility projections are added by the migration.
CREATE TABLE documents (
    id TEXT NOT NULL PRIMARY KEY,
    title TEXT NOT NULL CHECK (length(title) BETWEEN 1 AND 1000 AND instr(title, char(0)) = 0),
    status TEXT NOT NULL DEFAULT 'unread' CHECK (status IN ('unread','reading','finished')),
    favorite INTEGER NOT NULL DEFAULT 0 CHECK (favorite IN (0,1)),
    ignored INTEGER NOT NULL DEFAULT 0 CHECK (ignored IN (0,1)),
    metadata_version INTEGER NOT NULL DEFAULT 1 CHECK (metadata_version > 0),
    added_at INTEGER NOT NULL,
    deleted_at INTEGER,
    current_revision_id TEXT,
    preferred_location_id TEXT,
    FOREIGN KEY (id, current_revision_id) REFERENCES document_revisions(document_id, id),
    FOREIGN KEY (id, preferred_location_id) REFERENCES document_locations(document_id, id)
) STRICT;
CREATE INDEX documents_added ON documents(added_at DESC, id) WHERE deleted_at IS NULL;

CREATE TABLE document_revisions (
    id TEXT NOT NULL PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES documents(id),
    sha256 BLOB NOT NULL CHECK (length(sha256) = 32),
    byte_length INTEGER NOT NULL CHECK (byte_length > 0),
    page_count INTEGER NOT NULL CHECK (page_count > 0),
    parent_revision_id TEXT,
    anchor_epoch_revision_id TEXT NOT NULL,
    cause TEXT NOT NULL CHECK (cause IN ('import','external','leaf_annotations','recovery')),
    created_at INTEGER NOT NULL,
    UNIQUE(document_id, id),
    FOREIGN KEY (document_id, parent_revision_id) REFERENCES document_revisions(document_id, id),
    FOREIGN KEY (document_id, anchor_epoch_revision_id) REFERENCES document_revisions(document_id, id),
    CHECK (parent_revision_id IS NULL OR parent_revision_id <> id),
    CHECK (anchor_epoch_revision_id = id OR
        (cause IN ('leaf_annotations','recovery') AND parent_revision_id IS NOT NULL))
) STRICT;
CREATE INDEX revisions_hash_candidates ON document_revisions(sha256, byte_length);
CREATE INDEX revisions_document ON document_revisions(document_id, created_at, id);
CREATE TRIGGER revision_immutable BEFORE UPDATE ON document_revisions BEGIN
    SELECT RAISE(ABORT, 'Revision facts are immutable');
END;
CREATE TRIGGER revision_epoch_root BEFORE INSERT ON document_revisions
WHEN NEW.anchor_epoch_revision_id <> NEW.id BEGIN
    SELECT CASE WHEN NOT EXISTS (
        SELECT 1 FROM document_revisions root
        JOIN document_revisions parent ON parent.id = NEW.parent_revision_id
        WHERE root.id = NEW.anchor_epoch_revision_id AND root.document_id = NEW.document_id
          AND root.anchor_epoch_revision_id = root.id AND root.page_count = NEW.page_count
          AND parent.document_id = NEW.document_id
          AND parent.anchor_epoch_revision_id = root.id
    ) THEN RAISE(ABORT, 'Anchor epoch must reuse a compatible parent root') END;
END;

CREATE TABLE document_locations (
    file_name TEXT NOT NULL DEFAULT '',
    folder TEXT NOT NULL DEFAULT '',
    id TEXT NOT NULL PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES documents(id),
    kind TEXT NOT NULL CHECK (kind IN ('local_file','managed_copy')),
    local_path TEXT,
    path_key TEXT,
    volume_key TEXT,
    file_key TEXT,
    managed_content_key TEXT,
    source_uri TEXT,
    observed_revision_id TEXT,
    observed_size INTEGER CHECK (observed_size IS NULL OR observed_size >= 0),
    observed_mtime INTEGER,
    availability TEXT NOT NULL DEFAULT 'unverified'
        CHECK (availability IN ('unverified','available','missing','cloud_only','inaccessible')),
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
    checked_at INTEGER,
    retired_at INTEGER,
    UNIQUE(document_id, id),
    FOREIGN KEY (document_id, observed_revision_id) REFERENCES document_revisions(document_id, id),
    CHECK ((kind = 'local_file' AND local_path IS NOT NULL AND path_key IS NOT NULL AND managed_content_key IS NULL)
        OR (kind = 'managed_copy' AND managed_content_key IS NOT NULL AND local_path IS NULL AND path_key IS NULL)),
    CHECK ((volume_key IS NULL) = (file_key IS NULL))
) STRICT;
CREATE UNIQUE INDEX locations_active_path ON document_locations(path_key)
    WHERE path_key IS NOT NULL AND retired_at IS NULL;
CREATE INDEX locations_document ON document_locations(document_id, retired_at, id);
CREATE INDEX locations_file_identity ON document_locations(volume_key, file_key)
    WHERE file_key IS NOT NULL AND retired_at IS NULL;

CREATE TABLE bookmarks (
    id TEXT NOT NULL PRIMARY KEY,
    document_id TEXT NOT NULL REFERENCES documents(id),
    anchor_revision_id TEXT NOT NULL,
    page_index INTEGER NOT NULL CHECK (page_index >= 0),
    title TEXT NOT NULL CHECK (length(title) BETWEEN 1 AND 200 AND instr(title, char(0)) = 0),
    note TEXT NOT NULL DEFAULT '' CHECK (length(note) <= 8000 AND instr(note, char(0)) = 0),
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at INTEGER NOT NULL,
    updated_at INTEGER NOT NULL,
    deleted_at INTEGER,
    FOREIGN KEY (document_id, anchor_revision_id) REFERENCES document_revisions(document_id, id)
) STRICT;
CREATE UNIQUE INDEX bookmarks_active_page ON bookmarks(document_id, page_index) WHERE deleted_at IS NULL;
CREATE INDEX bookmarks_owner ON bookmarks(document_id);
CREATE TRIGGER bookmark_page_insert BEFORE INSERT ON bookmarks BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid bookmark anchor') END;
END;
CREATE TRIGGER bookmark_page_update BEFORE UPDATE OF document_id, anchor_revision_id, page_index ON bookmarks BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid bookmark anchor') END;
END;

CREATE TABLE tags (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60 AND instr(name, char(0)) = 0),
    name_key TEXT NOT NULL UNIQUE,
    color_rgb INTEGER NOT NULL CHECK (color_rgb BETWEEN 0 AND 16777215),
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0)
) STRICT;
CREATE TABLE shelves (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 60 AND instr(name, char(0)) = 0),
    name_key TEXT NOT NULL UNIQUE,
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0)
) STRICT;
CREATE TABLE document_tags (
    document_id TEXT NOT NULL REFERENCES documents(id),
    tag_id TEXT NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
    PRIMARY KEY(document_id, tag_id)
) STRICT;
CREATE INDEX document_tags_reverse ON document_tags(tag_id, document_id);
CREATE TABLE document_shelves (
    document_id TEXT NOT NULL REFERENCES documents(id),
    shelf_id TEXT NOT NULL REFERENCES shelves(id) ON DELETE CASCADE,
    PRIMARY KEY(document_id, shelf_id)
) STRICT;
CREATE INDEX document_shelves_reverse ON document_shelves(shelf_id, document_id);

CREATE TABLE reading_state (
    document_id TEXT NOT NULL PRIMARY KEY REFERENCES documents(id),
    anchor_revision_id TEXT NOT NULL,
    page_index INTEGER NOT NULL CHECK (page_index >= 0),
    page_offset REAL NOT NULL DEFAULT 0.0 CHECK (page_offset BETWEEN 0.0 AND 1.0),
    accepted_lease_id TEXT NOT NULL,
    accepted_sequence INTEGER NOT NULL CHECK (accepted_sequence >= 0),
    first_opened_at INTEGER NOT NULL,
    last_opened_at INTEGER NOT NULL,
    position_updated_at INTEGER NOT NULL,
    FOREIGN KEY (document_id, anchor_revision_id) REFERENCES document_revisions(document_id, id)
) STRICT;
CREATE INDEX reading_recent ON reading_state(last_opened_at DESC, document_id);
CREATE TRIGGER reading_page_insert BEFORE INSERT ON reading_state BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid reading anchor') END;
END;
CREATE TRIGGER reading_page_update BEFORE UPDATE OF anchor_revision_id, page_index, document_id ON reading_state BEGIN
    SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM document_revisions
        WHERE id = NEW.anchor_revision_id AND document_id = NEW.document_id AND NEW.page_index < page_count)
        THEN RAISE(ABORT, 'Invalid reading anchor') END;
END;

CREATE TABLE scan_roots (
    id TEXT NOT NULL PRIMARY KEY,
    path TEXT NOT NULL,
    path_key TEXT NOT NULL UNIQUE,
    mode TEXT NOT NULL CHECK (mode IN ('include','exclude')),
    version INTEGER NOT NULL DEFAULT 1 CHECK (version > 0)
) STRICT;

CREATE TABLE discovery_seen(document_id TEXT PRIMARY KEY REFERENCES documents(id),seen_at INTEGER NOT NULL);
