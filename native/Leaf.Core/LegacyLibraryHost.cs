namespace Leaf.Core;

// R1 composition root: owns the existing services and library lock, with no
// window dependency and no change to the legacy storage representation.
public sealed class LegacyLibraryHost : IAsyncDisposable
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
    public LegacyLibraryHost(LaunchOptions options,Action<string> recycle)
    {
        string data=options.DataDirectory??options.DefaultDataDirectory;Directory.CreateDirectory(data);
        _libraryLock=new FileStream(Path.Combine(data,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        Catalog? catalog=null;
        try
        {
            var manifest=LegacyStore.Preflight(data);
            bool fresh=manifest is null&&!File.Exists(Path.Combine(data,"library.db"));
            if(fresh&&File.Exists(Path.Combine(data,NotesMigration.StoreName)))throw new InvalidDataException("An unfinished library initialization is retained. Recover its manifest before opening.");
            catalog=new Catalog(Path.Combine(data,manifest?.Store??(fresh?NotesMigration.StoreName:"library.db")),manifest?.Schema>=6);catalog.InitializeWebCatalog();Catalog=catalog;
            Manifest=fresh?NotesMigration.InitializeEmpty(catalog):LegacyStore.Adopt(catalog,manifest);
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
