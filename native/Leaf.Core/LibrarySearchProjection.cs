namespace Leaf.Core;

public sealed partial class Catalog
{
    // Refresh the search index lazily, including after reopening a library or restoring a backup.
    void EnsureSearchProjection()
    {
        const string profile="2:unified";
        if(Setting("librarySearchProjection")!=profile)
        {
            foreach(string trigger in Strings("SELECT name FROM sqlite_master WHERE type='trigger' AND name GLOB 'leaf_search_*'"))
                Execute("DROP TRIGGER \""+trigger.Replace("\"","\"\"")+"\"");
            Execute("DROP TABLE IF EXISTS library_search_documents;DROP TABLE IF EXISTS library_search_dirty;");
            Execute("CREATE TABLE library_search_documents(document_id TEXT PRIMARY KEY,text TEXT NOT NULL);CREATE TABLE library_search_dirty(document_id TEXT PRIMARY KEY);");
            // An outer UPSERT can override INSERT OR IGNORE in its triggers.
            // Give the dirty queue its own conflict target so repeated edits stay idempotent.
            void Dirty(string name,string table,string when,string ids,string? changed=null)=>Execute($"CREATE TRIGGER leaf_search_{name} {when} ON {table}"+(changed is null?"":" WHEN "+changed)+$" BEGIN INSERT INTO library_search_dirty(document_id) SELECT * FROM ({ids}) WHERE true ON CONFLICT(document_id) DO NOTHING; END;");
            Dirty("documents_insert","documents","AFTER INSERT","SELECT NEW.id");
            Dirty("documents_update","documents","AFTER UPDATE OF title,preferred_location_id","SELECT NEW.id","NEW.title IS NOT OLD.title OR NEW.preferred_location_id IS NOT OLD.preferred_location_id");
            Dirty("documents_delete","documents","AFTER DELETE","SELECT OLD.id");
            Dirty("locations_update","document_locations","AFTER UPDATE OF local_path","SELECT id FROM documents WHERE preferred_location_id=NEW.id","NEW.local_path IS NOT OLD.local_path");
            Dirty("locations_delete","document_locations","BEFORE DELETE","SELECT id FROM documents WHERE preferred_location_id=OLD.id");
            Dirty("tags_update","tags","AFTER UPDATE OF name","SELECT document_id FROM document_tags WHERE tag_id=NEW.id","NEW.name IS NOT OLD.name");
            Dirty("tags_delete","tags","BEFORE DELETE","SELECT document_id FROM document_tags WHERE tag_id=OLD.id");
            Dirty("members_insert","document_tags","AFTER INSERT","SELECT NEW.document_id");
            Dirty("members_update","document_tags","AFTER UPDATE","SELECT OLD.document_id UNION SELECT NEW.document_id","NEW.document_id IS NOT OLD.document_id OR NEW.tag_id IS NOT OLD.tag_id");
            Dirty("members_delete","document_tags","AFTER DELETE","SELECT OLD.document_id");
            Execute("INSERT INTO library_search_dirty SELECT id FROM documents");
            SetSetting("librarySearchProjection",profile);
        }
    }
    void RefreshSearchProjection()
    {
        EnsureSearchProjection();
        if(Convert.ToInt32(Scalar("SELECT EXISTS(SELECT 1 FROM library_search_dirty)"))==0)return;
        // Rebuild only invalidated documents, once each, instead of normalizing
        // every title/path/tag again for every token and result-count query.
        const string source="SELECT d.id,leaf_search(d.title||' '||COALESCE(l.local_path,'')||' '||COALESCE((SELECT group_concat(t.name,' ') FROM document_tags m JOIN tags t ON t.id=m.tag_id WHERE m.document_id=d.id),'')) FROM library_search_dirty dirty JOIN documents d ON d.id=dirty.document_id LEFT JOIN document_locations l ON l.id=d.preferred_location_id";
        Execute("DELETE FROM library_search_documents WHERE document_id IN(SELECT document_id FROM library_search_dirty);INSERT INTO library_search_documents "+source+";DELETE FROM library_search_dirty;");
    }
}
