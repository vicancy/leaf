namespace Leaf.Core;

public sealed record FolderCount(string Path,int Count);
public sealed class FolderBranch(string path)
{
    public string Path {get;}=path;
    public string Name {get;}=System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is {Length:>0} name?name:path;
    public int Count {get;internal set;}
    public List<FolderBranch> Children {get;}=[];
    public override string ToString()=>$"{Name}  ·  {Count:N0}";
}

public static class LibraryNavigation
{
    public static List<FolderBranch> BuildFolders(IEnumerable<FolderCount> folders)
    {
        var nodes=new Dictionary<string,FolderBranch>(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in folders)
        {
            if(string.IsNullOrWhiteSpace(folder.Path)||folder.Count<=0)continue;
            var path=System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder.Path));
            while(path is not null)
            {
                if(!nodes.TryGetValue(path,out var node))nodes[path]=node=new(path);
                node.Count+=folder.Count;
                path=System.IO.Path.GetDirectoryName(path);
            }
        }
        var roots=new List<FolderBranch>();
        foreach(var node in nodes.Values.OrderBy(n=>n.Name,StringComparer.OrdinalIgnoreCase))
        {
            var parent=System.IO.Path.GetDirectoryName(node.Path);
            if(parent is not null&&nodes.TryGetValue(parent,out var owner))owner.Children.Add(node);else roots.Add(node);
        }
        return roots;
    }

    public static List<string> DiscoveryRoots(Catalog catalog,IEnumerable<string> drives,string? overrideRoot=null)
    {
        if(overrideRoot is not null)return [System.IO.Path.GetFullPath(overrideRoot)];
        var roots=catalog.Roots().AsEnumerable();
        if(catalog.Setting("discoveryScope")!="folders")roots=drives.Concat(roots);
        return NormalizeRoots(roots);
    }
    public static List<string> NormalizeRoots(IEnumerable<string> roots)=>roots.Select(System.IO.Path.GetFullPath)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p=>p.Length)
        .Aggregate(new List<string>(),(list,path)=>{if(!list.Any(root=>Catalog.Within(path,root)))list.Add(path);return list;});

    public static bool SidebarVisible(Catalog catalog)=>catalog.Setting("librarySidebar")!="hidden";
    public static void SaveSidebar(Catalog catalog,bool visible)=>catalog.SetSetting("librarySidebar",visible?"visible":"hidden");
    public static void Opened(Catalog catalog,string bookId){catalog.SetSetting("lastBook",bookId);catalog.SetSetting("lastView","reader");}
    public static void ShowLibrary(Catalog catalog)=>catalog.SetSetting("lastView","library");
    public static Book? RestoreBook(Catalog catalog)
    {
        if(catalog.Setting("lastView")!="reader"||catalog.Setting("lastBook") is not { } id)return null;
        try{var book=catalog.Get(id);return !book.Missing&&File.Exists(book.Path)?book:null;}catch(FileNotFoundException){return null;}
    }
}
