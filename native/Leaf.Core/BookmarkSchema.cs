namespace Leaf.Core;

public sealed partial class Catalog
{
    internal void CreateBookmarkSchema()
    {
        lock(_gate)Execute("""
            BEGIN IMMEDIATE;
            CREATE TABLE IF NOT EXISTS document_revisions(id TEXT PRIMARY KEY,document_id TEXT NOT NULL REFERENCES books(id),sha256 TEXT NOT NULL,byte_length INTEGER NOT NULL CHECK(byte_length>0),page_count INTEGER NOT NULL CHECK(page_count>0),parent_revision_id TEXT,anchor_epoch_revision_id TEXT NOT NULL,created_at INTEGER NOT NULL,UNIQUE(document_id,id),FOREIGN KEY(document_id,parent_revision_id) REFERENCES document_revisions(document_id,id),FOREIGN KEY(document_id,anchor_epoch_revision_id) REFERENCES document_revisions(document_id,id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER IF NOT EXISTS revision_immutable BEFORE UPDATE ON document_revisions BEGIN SELECT RAISE(ABORT,'Revisions are immutable'); END;
            CREATE TABLE IF NOT EXISTS document_heads(document_id TEXT PRIMARY KEY REFERENCES books(id),revision_id TEXT NOT NULL,FOREIGN KEY(document_id,revision_id) REFERENCES document_revisions(document_id,id));
            CREATE TABLE IF NOT EXISTS bookmarks(id TEXT PRIMARY KEY,document_id TEXT NOT NULL REFERENCES books(id),anchor_revision_id TEXT NOT NULL,page_index INTEGER NOT NULL CHECK(page_index>=0),title TEXT NOT NULL,note TEXT NOT NULL,version INTEGER NOT NULL CHECK(version>0),created_at INTEGER NOT NULL,updated_at INTEGER NOT NULL,deleted_at INTEGER,FOREIGN KEY(document_id,anchor_revision_id) REFERENCES document_revisions(document_id,id));
            CREATE UNIQUE INDEX IF NOT EXISTS bookmarks_active_page ON bookmarks(document_id,page_index) WHERE deleted_at IS NULL;
            CREATE TRIGGER IF NOT EXISTS bookmark_page_insert BEFORE INSERT ON bookmarks WHEN NEW.page_index >= (SELECT page_count FROM document_revisions WHERE id=NEW.anchor_revision_id AND document_id=NEW.document_id) BEGIN SELECT RAISE(ABORT,'Invalid bookmark page'); END;
            CREATE TRIGGER IF NOT EXISTS bookmark_page_update BEFORE UPDATE OF anchor_revision_id,page_index ON bookmarks WHEN NEW.page_index >= (SELECT page_count FROM document_revisions WHERE id=NEW.anchor_revision_id AND document_id=NEW.document_id) BEGIN SELECT RAISE(ABORT,'Invalid bookmark page'); END;
            CREATE TABLE IF NOT EXISTS shared_clients(id TEXT PRIMARY KEY,token_hash TEXT NOT NULL UNIQUE,kind TEXT NOT NULL,created_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS client_epochs(id TEXT PRIMARY KEY,client_id TEXT NOT NULL REFERENCES shared_clients(id),expires_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS operation_receipts(client_id TEXT NOT NULL,writer_epoch TEXT NOT NULL,operation_id TEXT NOT NULL,request_hash TEXT NOT NULL,result_json TEXT NOT NULL,event_cursor INTEGER NOT NULL,committed_at INTEGER NOT NULL,PRIMARY KEY(client_id,writer_epoch,operation_id));
            CREATE TABLE IF NOT EXISTS change_log(sequence INTEGER PRIMARY KEY AUTOINCREMENT,document_id TEXT NOT NULL,entity_id TEXT NOT NULL,kind TEXT NOT NULL,version INTEGER NOT NULL,created_at INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS change_document ON change_log(document_id,sequence);
            CREATE TABLE IF NOT EXISTS migration_sources(namespace TEXT PRIMARY KEY,source_hash TEXT NOT NULL,raw_json TEXT NOT NULL,created_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS migration_items(namespace TEXT NOT NULL REFERENCES migration_sources(namespace),legacy_id TEXT NOT NULL,document_id TEXT,bookmark_id TEXT,status TEXT NOT NULL,reason TEXT,raw_json TEXT NOT NULL,PRIMARY KEY(namespace,legacy_id));
            CREATE TABLE IF NOT EXISTS document_associations(namespace TEXT NOT NULL,legacy_id TEXT NOT NULL,document_id TEXT NOT NULL REFERENCES books(id),sha256 TEXT NOT NULL,PRIMARY KEY(namespace,legacy_id));
            PRAGMA user_version=6;
            COMMIT;
            """);
    }
}
