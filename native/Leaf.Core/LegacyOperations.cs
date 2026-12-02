using System.Text.Json;
namespace Leaf.Core;

// The same legacy operations used by the WebView bridge now execute in the owner.
public sealed class LegacyOperations
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){PropertyNameCaseInsensitive=true};
    readonly LegacyLibraryHost _host;readonly string _executable;readonly SemaphoreSlim _mutations=new(1,1);string? _indexError;
    Catalog _catalog=>_host.Catalog;IndexService _index=>_host.Index;WebPdfSession _pdf=>_host.Pdf;WebCleanupSession _cleanup=>_host.Cleanup;
    public event Action<object>? Event;
    string? _sharedDocument,_sharedRevision;
    void Post(object value)=>Event?.Invoke(value);
    public LegacyOperations(LegacyLibraryHost host,string executable)
    {
        _host=host;_executable=executable;
        _index.Changed+=()=>Post(new {@event="changed"});
        _index.Progress+=progress=>{_indexError=progress.Error;Post(new {@event="status",message=progress.Error??(progress.Running?"Updating file index…":progress.Cancelled?"Index paused":"Index up to date")});};
    }
    public async Task<object?> Handle(string method,JsonElement p,bool writesPaused=false)
    {
        if(_catalog.NotesEnabled&&method is "draft.write" or "pdf.save" or "pdf.save-copy" or "pdf.export")throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.Forbidden,"Shared Notes have one writer. Use annotation commands and canonical export.");
        string Text(string key)=>p.GetProperty(key).GetString()!;
        switch(method)
        {
            case "library.init":
                if(!writesPaused&&(p.TryGetProperty("pdfPath",out var initialPath)?initialPath.GetString():null) is { } path&&File.Exists(path))await Task.Run(()=>_catalog.Discover([new(path)]));
                return await Task.Run(()=>new {libraryId=_host.Manifest.LibraryId,library=_catalog.WebSearch(new()),development=p.TryGetProperty("development",out var development)&&development.GetBoolean(),capabilities=new {fileIndex=true,duplicateCleanup=true,recycleBook=true,sharedBookmarks=_host.Manifest.Schema>=6,sharedLibrary=_host.Catalog.Unified,sharedNotes=_catalog.NotesEnabled,automaticPdf=_host.Manifest.Profile=="NotesWriteback"},initialBook=p.TryGetProperty("pdfPath",out var pdfPath)&&pdfPath.GetString() is { } file&&_catalog.FindPath(file) is { } book?_catalog.WebGet(book.Id):null});
            case "library.search":return await Task.Run(()=>_catalog.WebSearch(p.Deserialize<WebQuery>(Json)!));
            case "library.cover":return await Task.Run(()=>_pdf.Cover(Text("id")) is { } image?image:null);
            case "library.discovery":
                await Task.Run(()=>
                {
                    switch(Text("action"))
                    {
                        case "ignore-book":_catalog.IgnoreBook(Text("id"),true);break;
                        case "restore-book":_catalog.IgnoreBook(Text("id"),false);break;
                        case "ignore-folder":_catalog.IgnoreFolder(Text("folder"),true);break;
                        case "restore-folder":_catalog.IgnoreFolder(Text("folder"),false);break;
                        case "mark-seen":_catalog.MarkAllSeen();break;
                        default:throw new ArgumentException("Unknown library action.");
                    }
                });return true;
            case "library.recycle":
                await _mutations.WaitAsync();
                try{await Task.Run(()=>{if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();return _pdf.RecycleBook(Text("id"),RecycleBin.Move);});return true;}
                finally{_mutations.Release();}
            case "library.commit":
                await _mutations.WaitAsync();try{await Task.Run(()=>_catalog.WebCommit(p.Deserialize<WebPatch>(Json)!));return true;}finally{_mutations.Release();}
            case "library.progress":await Task.Run(()=>_catalog.Progress(Text("id"),p.GetProperty("page").GetInt32(),p.GetProperty("pages").GetInt32(),p.GetProperty("opened").GetBoolean()));return true;
            case "file.open":
                var selected=Text("path");await Task.Run(()=>_catalog.Discover([new(selected)]));return _catalog.WebGet(_catalog.FindPath(selected)!.Id);
            case "draft.read":
                var draft=JsonSerializer.Deserialize<JsonElement>(_catalog.Setting("webDraft:"+Text("id"))??"[]");
                if(draft.ValueKind==JsonValueKind.Array)return draft;
                var info=new FileInfo(_catalog.Get(Text("id")).Path);
                if(info.Exists&&draft.GetProperty("version").GetString()==info.LastWriteTimeUtc.Ticks.ToString()&&draft.GetProperty("size").GetInt64()==info.Length)return draft.GetProperty("marks");
                Post(new {@event="status",message="The PDF changed outside Leaf. Its previous draft is retained but has not been reapplied."});return Array.Empty<object>();
            case "draft.write":await Task.Run(()=>_catalog.SetSetting("webDraft:"+Text("id"),p.GetRawText()));return true;
            case "bookmarks.read":return await Task.Run(()=>_catalog.ReadBookmarks(Text("id")));
            case "bookmarks.write":await Task.Run(()=>_catalog.SaveBookmarks(Text("id"),p.GetProperty("bookmarks").Deserialize<List<PageBookmark>>(Json)??throw new ArgumentException("The bookmark list is invalid.")));return true;
            case "pdf.open":return await Task.Run(()=>
            {
                string? password=p.TryGetProperty("password",out var secret)?secret.GetString():null;
                if(_host.Manifest.Schema<6)return _pdf.Open(Text("id"),password);
                var captured=writesPaused?_catalog.FixedHead(Text("id")):_catalog.CaptureRevision(Text("id"),password:password);_sharedDocument=captured.Revision.DocumentId;_sharedRevision=captured.Revision.RevisionId;
                if(!File.Exists(_catalog.Get(_sharedDocument).Path))Post(new{@event="status",message="The main PDF is missing. Showing the saved shared version; annotations remain in Leaf."});
                if(_catalog.NotesEnabled){var view=_catalog.NotesReadingView(captured);return _pdf.Open(_sharedDocument,password,view.Source.Bytes,_sharedRevision,captured.SourceVersion,view.Pages,view.ReadOnlyReason);}
                return _pdf.Open(_sharedDocument,password,captured.Bytes,_sharedRevision,captured.SourceVersion);
            });
            case "pdf.text":return await Task.Run(()=>_pdf.Text(Text("session"),p.GetProperty("page").GetInt32()));
            case "pdf.notes":return await Task.Run(()=>_pdf.Notes(Text("session")));
            case "pdf.export":return await Task.Run(()=>_pdf.Export(Text("session"),p.GetProperty("marks").Deserialize<List<WebMark>>(Json)!));
            case "pdf.save":await SaveOriginal(Text("session"),p.GetProperty("marks").Deserialize<List<WebMark>>(Json)!);return true;
            case "pdf.save-copy":
                if(_sharedDocument is not null&&Path.GetFullPath(Text("target")).Equals(_catalog.Get(_sharedDocument).Path,StringComparison.OrdinalIgnoreCase)){await SaveOriginal(Text("session"),p.GetProperty("marks").Deserialize<List<WebMark>>(Json)!);return new{original=true};}var original=await _pdf.Save(Text("session"),p.GetProperty("marks").Deserialize<List<WebMark>>(Json)!,Text("target"));return new {original};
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
    async Task SaveOriginal(string session,List<WebMark> marks)
    {
        if(_sharedDocument is null){await _pdf.Save(session,marks);return;}
        var captured=await Task.Run(()=>_catalog.SaveLegacyRevision(_sharedDocument,_sharedRevision!,()=>_pdf.Save(session,marks)));_sharedRevision=captured.Revision.RevisionId;Post(new{@event="shared-changed",documentId=_sharedDocument});
    }
    object SettingsState()=>new {connected=_index.Connected,running=_index.Running,error=_indexError,scope=_catalog.Setting("discoveryScope")??"computer",roots=_catalog.Roots(),excluded=_catalog.Roots(true)};
    IProgress<CleanupProgress> CleanupProgress()
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        return new CleanupReporter(progress=>{if(watch.ElapsedMilliseconds<150&&progress.Completed!=progress.Total)return;watch.Restart();Post(new {@event="cleanup-progress",progress});});
    }
    sealed class CleanupReporter(Action<CleanupProgress> report):IProgress<CleanupProgress>{public void Report(CleanupProgress value)=>report(value);}
}
