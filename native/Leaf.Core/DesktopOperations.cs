using System.Text.Json;
namespace Leaf.Core;

public sealed class DesktopOperations
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=true};
    readonly LibraryHost _host;readonly string _executable;string? _indexError;
    Catalog _catalog=>_host.Catalog;IndexService _index=>_host.Index;WebPdfSession _pdf=>_host.Pdf;WebCleanupSession _cleanup=>_host.Cleanup;
    public event Action<object>? Event;
    void Post(object value)=>Event?.Invoke(value);
    public DesktopOperations(LibraryHost host,string executable)
    {
        _host=host;_executable=executable;
        _index.Changed+=()=>Post(new {@event="changed"});
        _index.Progress+=progress=>{_indexError=progress.Error;Post(new {@event="status",message=progress.Error??(progress.Running?"Updating file index…":progress.Cancelled?"Index paused":"Index up to date")});};
    }
    public async Task<object?> Handle(string method,JsonElement p,bool writesPaused=false)
    {
        string Text(string key)=>p.GetProperty(key).GetString()!;
        switch(method)
        {
            case "library.init":
                if(!writesPaused&&(p.TryGetProperty("pdfPath",out var initialPath)?initialPath.GetString():null) is { } path&&File.Exists(path))await Task.Run(()=>_catalog.Discover([new(path)]));
                return await Task.Run(()=>new {libraryId=_host.Manifest.LibraryId,library=_catalog.WebSearch(new()),development=p.TryGetProperty("development",out var development)&&development.GetBoolean(),capabilities=new {fileIndex=true,duplicateCleanup=true,recycleBook=true,automaticPdf=_host.Manifest.Profile=="NotesWriteback"},initialBook=p.TryGetProperty("pdfPath",out var pdfPath)&&pdfPath.GetString() is { } file&&_catalog.FindPath(file) is { } book?_catalog.WebGet(book.Id):null});
            case "library.search":return await Task.Run(()=>_catalog.WebSearch(p.Deserialize<WebQuery>(Json)!));
            case "library.cover":return await Task.Run(()=>_pdf.Cover(Text("id")) is { } image?image:null);
            case "library.recycle":
                if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
                await _pdf.RecycleBook(Text("id"),RecycleBin.Move);
                return true;
            case "file.open":
                var selected=Text("path");await Task.Run(()=>_catalog.Discover([new(selected)]));return _catalog.WebGet(_catalog.FindPath(selected)!.Id);
            case "pdf.open":return await Task.Run(()=>
            {
                string? password=p.TryGetProperty("password",out var secret)?secret.GetString():null;
                string id=Text("id");
                var captured=writesPaused?_catalog.FixedHead(id):_catalog.CaptureRevision(id,password);
                if(!File.Exists(_catalog.Get(id).Path))Post(new{@event="status",message="The main PDF is missing. Showing the saved shared version; annotations remain in Leaf."});
                var view=_catalog.NotesReadingView(captured);
                return _pdf.Open(id,password,view.Source.Bytes,captured.Revision.RevisionId,captured.SourceVersion,view.Pages,view.ReadOnlyReason);
            });
            case "pdf.text":return await Task.Run(()=>_pdf.Text(Text("session"),p.GetProperty("page").GetInt32()));
            case "settings.read":return SettingsState();
            case "settings.scope":
                var scope=Text("scope");if(scope is not("computer" or "folders"))throw new ArgumentException("Choose a library scope.");
                _catalog.SetSetting("discoveryScope",scope);return SettingsState();
            case "settings.add-folder":
                var folder=p.GetProperty("path").GetString();if(folder is not null)_catalog.AddRoot(folder,p.GetProperty("excluded").GetBoolean());return SettingsState();
            case "settings.remove-folder":_catalog.RemoveRoot(Text("path"));return SettingsState();
            case "index.enable":await _index.EnableAsync(_executable);return SettingsState();
            case "index.refresh":
                if(!_index.Connected)throw new InvalidOperationException("Enable fast indexing first.");
                await _index.ScanAsync();return SettingsState();
            case "cleanup.scan":return await _cleanup.ScanAsync(CleanupProgress());
            case "cleanup.folder":return _cleanup.SetFolder(Text("scanId"),Text("groupId"),p.GetProperty("folder").GetString());
            case "cleanup.review":return _cleanup.Review(Text("scanId"),p.GetProperty("choices").Deserialize<List<WebDuplicateChoice>>(Json)!);
            case "cleanup.recycle":
                var outcome=await _cleanup.RecycleAsync(Text("reviewId"),CleanupProgress());Post(new {@event="changed"});return outcome;
            case "cleanup.cancel":_cleanup.Cancel();return true;
            case "copies.scan":return await _host.Copies.Scan(p.TryGetProperty("includeAnnotated",out var annotated)&&annotated.GetBoolean(),CleanupProgress());
            case "copies.review":return await _host.Copies.Review(Text("scanId"),p.GetProperty("choices").Deserialize<List<SharedCopyChoice>>(Json)!);
            case "copies.apply":
                var shared=await _host.Copies.Apply(Text("reviewId"),p.GetProperty("conflicts").Deserialize<Dictionary<string,string>>(Json)!);
                Post(new{@event="changed"});foreach(var document in shared.Linked)Post(new{@event="shared-notes-changed",documentId=document});return shared;
            case "copies.history":return _catalog.SharedCopyHistory();
            case "copies.cancel":_host.Copies.Cancel();return true;
            case "pdf.render":return await Task.Run(()=>_pdf.Render(Text("session"),p.GetProperty("page").GetInt32(),p.GetProperty("width").GetInt32()));
            default:throw new ArgumentException("Unknown desktop operation.");
        }
    }
    object SettingsState()=>new {connected=_index.Connected,running=_index.Running,error=_indexError,scope=_catalog.Setting("discoveryScope")??"computer",roots=_catalog.Roots(),excluded=_catalog.Roots(true)};
    IProgress<CleanupProgress> CleanupProgress()
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        return new CleanupReporter(progress=>{if(watch.ElapsedMilliseconds<150&&progress.Completed!=progress.Total)return;watch.Restart();Post(new {@event="cleanup-progress",progress});});
    }
    sealed class CleanupReporter(Action<CleanupProgress> report):IProgress<CleanupProgress>{public void Report(CleanupProgress value)=>report(value);}
}
