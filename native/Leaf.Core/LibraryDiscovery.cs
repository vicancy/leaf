namespace Leaf.Core;

public sealed partial class Catalog
{
    const string IgnoredSql="(b.ignored=1)";
    const string VisibleSql="b.recycled=0 AND NOT "+IgnoredSql;
    const string FolderMatchSql="(b.folder=$folder OR substr(b.folder,1,length($prefix))=$prefix COLLATE NOCASE)";
    static (string Folder,string Prefix) FolderScope(string folder)
    {
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return(path,path.TrimEnd('\\','/')+Path.DirectorySeparatorChar);
    }
    void InitializeDiscovery()
    {
        var columns=Strings("SELECT name FROM pragma_table_info('books')");
        foreach(var column in new[]{"discovered","is_new","ignored"})
            if(!columns.Contains(column))Execute($"ALTER TABLE books ADD COLUMN {column} INTEGER NOT NULL DEFAULT 0");
        if(Convert.ToInt32(Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='ignored_folders'"))>0)
        {
            // Convert 0.3.2 folder rules into a snapshot of the already-known PDFs.
            // Keep prior individual restores visible, then remove the lasting rule.
            Execute("UPDATE books AS b SET ignored=1,is_new=0 WHERE b.ignored=0 AND EXISTS(SELECT 1 FROM ignored_folders f WHERE b.folder=f.path OR substr(b.folder,1,length(f.prefix))=f.prefix COLLATE NOCASE)");
            Execute("UPDATE books SET ignored=0 WHERE ignored=-1;DROP TABLE ignored_folders;");
        }
    }
    public List<string> IgnoredFolders(){lock(_gate)return Strings("SELECT DISTINCT folder FROM books WHERE ignored=1 AND recycled=0 ORDER BY folder");}
    bool IsIgnored(string id)=>Convert.ToInt32(Scalar("SELECT COUNT(*) FROM books b WHERE b.id=$id AND "+IgnoredSql,("$id",id)))>0;
    public void IgnoreBook(string id,bool ignored)=>ChangeDiscovery(ignored?"ignore-book":"restore-book",id);
    public void IgnoreFolder(string folder,bool ignored)=>ChangeDiscovery(ignored?"ignore-folder":"restore-folder",folder:folder);
    public void MarkAllSeen()=>ChangeDiscovery("mark-seen");
    void ChangeDiscovery(string action,string? id=null,string? folder=null)
    {
        lock(_gate)
        {
            using var tx=_db.BeginTransaction();
            var mutation=ApplyDiscovery(action,id,folder);
            if(Unified)RecordSharedMutation("library.discovery",mutation);
            tx.Commit();
        }
    }
    // Select the affected documents once by the same rule for both storage formats.
    // Restoring a folder acknowledges only its ignored documents, never later arrivals.
    LibraryMutation ApplyDiscovery(string action,string? id,string? folder)
    {
        var args=new List<(string,object?)>();string selection;bool ignored=action.StartsWith("ignore-",StringComparison.Ordinal);
        switch(action)
        {
            case "ignore-book":case "restore-book":
                if(string.IsNullOrEmpty(id))throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.InvalidRequest,"Choose a document.");
                if(Unified)RequireDocument(id);else Get(id);selection="b.recycled=0 AND b.id=$id";args.Add(("$id",id));break;
            case "ignore-folder":case "restore-folder":
                if(string.IsNullOrEmpty(folder))throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.InvalidRequest,"Choose a folder.");
                var scope=FolderScope(folder);selection="b.recycled=0 AND "+FolderMatchSql+(ignored?" AND b.missing=0":" AND b.ignored=1");
                args.Add(("$folder",scope.Folder));args.Add(("$prefix",scope.Prefix));break;
            case "mark-seen":selection=VisibleSql;break;
            default:throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.InvalidRequest,"Unknown library action.");
        }
        long before=Convert.ToInt64(Scalar("SELECT total_changes()"));
        if(Unified)
        {
            Execute("INSERT OR IGNORE INTO discovery_seen SELECT b.id,$now FROM books b WHERE "+selection,args.Append(("$now",(object?)Now)).ToArray());
            if(action!="mark-seen")Execute("UPDATE documents SET ignored=$ignored,metadata_version=metadata_version+1 WHERE ignored<>$ignored AND id IN(SELECT b.id FROM books b WHERE "+selection+")",args.Append(("$ignored",(object?)(ignored?1:0))).ToArray());
        }
        else
        {
            if(action!="mark-seen")args.Add(("$ignored",ignored?1:0));
            Execute("UPDATE books AS b SET is_new=0"+(action=="mark-seen"?"":",ignored=$ignored")+" WHERE "+selection,args.ToArray());
        }
        bool changed=Convert.ToInt64(Scalar("SELECT total_changes()"))>before;
        return new(true,id??"",id??folder??"",0,changed);
    }
}
