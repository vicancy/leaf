namespace Leaf.Core;

public sealed class LibraryHost : IAsyncDisposable
{
    readonly FileStream _libraryLock;
    readonly object _shutdownGate=new();
    Task? _shutdown;
    public Catalog Catalog { get; }
    public IndexService Index { get; }
    public WebPdfSession Pdf { get; }
    public WebCleanupSession Cleanup { get; }
    public WebSharedCopiesSession Copies { get; }
    public LibraryManifest Manifest { get; }
    public LibraryHost(LaunchOptions options,Action<string> recycle)
    {
        string data=options.DataDirectory??options.DefaultDataDirectory;Directory.CreateDirectory(data);
        _libraryLock=new FileStream(Path.Combine(data,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Catalog? catalog=null;
        try
        {
            var manifest=LibraryStore.Preflight(data);
            catalog=new Catalog(Path.Combine(data,LibraryStore.StoreName));
            Catalog=catalog;
            Manifest=manifest??LibraryStore.Publish(data);
            Index=new(catalog,options.ScanRoot);Pdf=new(catalog);Cleanup=new(catalog,recycle);Copies=new(catalog);
        }
        catch{catalog?.Dispose();_libraryLock.Dispose();throw;}
    }
    public ValueTask DisposeAsync()
    {
        lock(_shutdownGate)return new(_shutdown??=Stop());
    }
    async Task Stop()
    {
        Cleanup.Dispose();Copies.Dispose();Index.Dispose();
        try{await Task.WhenAll(Index.CurrentTask,Cleanup.CurrentTask,Copies.CurrentTask).ConfigureAwait(false);}
        finally{Pdf.Dispose();Catalog.Dispose();_libraryLock.Dispose();}
    }
}
