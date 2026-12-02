namespace Leaf.Core;

// Development serves UI files from the checkout; generated dependencies stay in the build output.
public sealed class DevelopmentInterface:IDisposable
{
    public string SourceDirectory {get;}
    readonly string _assets;
    readonly FileSystemWatcher _watcher;
    readonly Timer _timer;
    readonly object _gate=new();
    readonly HashSet<string> _changed=new(StringComparer.OrdinalIgnoreCase);
    bool _disposed;
    public event Action<string[]>? Changed;

    public DevelopmentInterface(string sourceDirectory,string builtWebDirectory)
    {
        SourceDirectory=Path.GetFullPath(sourceDirectory);_assets=Path.GetFullPath(Path.Combine(builtWebDirectory,"vendor"));
        if(!File.Exists(Path.Combine(SourceDirectory,"index.html"))||!File.Exists(Path.Combine(SourceDirectory,"main.js")))
            throw new DirectoryNotFoundException("Leaf's development UI was not found. Run the Debug app from its source checkout.");
        _timer=new Timer(_=>Flush(),null,Timeout.Infinite,Timeout.Infinite);
        _watcher=new FileSystemWatcher(SourceDirectory){IncludeSubdirectories=true,NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.FileName|NotifyFilters.DirectoryName};
        _watcher.Changed+=(_,e)=>Queue(e.FullPath);_watcher.Created+=(_,e)=>Queue(e.FullPath);_watcher.Deleted+=(_,e)=>Queue(e.FullPath);
        _watcher.Renamed+=(_,e)=>{Queue(e.OldFullPath);Queue(e.FullPath);};
        _watcher.Error+=(_,_)=>Queue(Path.Combine(SourceDirectory,"index.html"));
        _watcher.EnableRaisingEvents=true;
    }
    void Queue(string path)
    {
        var extension=Path.GetExtension(path).ToLowerInvariant();
        if(extension is not(".css" or ".js" or ".mjs" or ".html" or ".json" or ".svg" or ".png" or ".jpg" or ".ttf" or ".woff2"))return;
        lock(_gate){if(_disposed)return;_changed.Add(Path.GetRelativePath(SourceDirectory,path).Replace('\\','/'));_timer.Change(180,Timeout.Infinite);}
    }
    void Flush()
    {
        string[] paths;lock(_gate){if(_disposed||_changed.Count==0)return;paths=_changed.Order().ToArray();_changed.Clear();}
        Changed?.Invoke(paths);
    }
    public string? ResolveDependency(Uri uri)=>WebResourceFiles.Resolve(uri,_assets,"/vendor/");
    public void Dispose(){lock(_gate){_disposed=true;_changed.Clear();}_watcher.Dispose();_timer.Dispose();}
}
