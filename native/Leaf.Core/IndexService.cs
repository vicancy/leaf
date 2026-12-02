namespace Leaf.Core;

public record IndexProgress(int Found,int Folders,int Skipped,string Current,bool Running,bool Cancelled,string? Error=null,string Source="NTFS");

public sealed class IndexService(Catalog catalog,string? overrideRoot=null):IDisposable
{
    readonly NtfsIndexClient _client=new();
    readonly NtfsCache _cache=new(Path.Combine(catalog.DataDirectory,"index"));
    readonly Dictionary<string,NtfsMap> _maps=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,(string Scope,Dictionary<string,IndexedPdf> Books)> _published=new(StringComparer.OrdinalIgnoreCase);
    readonly object _gate=new();
    CancellationTokenSource? _cancel;
    Timer? _timer;
    bool _disposed,_enabled;
    public bool Running {get;private set;}
    public bool Connected=>_client.Connected;
    public Task CurrentTask {get;private set;}=Task.CompletedTask;
    public event Action<IndexProgress>? Progress;
    public event Action? Changed;
    public static List<string> FixedDrives()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.RootDirectory.FullName).ToList();
    public List<string> Roots()=>overrideRoot is not null?[Path.GetFullPath(overrideRoot)]:LibraryNavigation.DiscoveryRoots(catalog,catalog.Setting("discoveryScope")=="folders"?[]:FixedDrives());
    public async Task EnableAsync(string executable)
    {
        await _client.ConnectAsync(executable);_enabled=true;Watch();await ScanAsync();
    }
    public Task ScanAsync(IEnumerable<string>? chosen=null)
    {
        lock(_gate)
        {
            if(_disposed)return Task.CompletedTask;if(Running)return CurrentTask;
            Running=true;_enabled=_client.Connected;_cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            return CurrentTask=Task.Run(async()=>
            {
                string? error=null;int found=0;
                try
                {
                    var scopes=LibraryNavigation.NormalizeRoots(chosen??Roots());var excluded=catalog.Roots(true);
                    var volumes=scopes.Select(Path.GetPathRoot).Where(root=>root is not null).Select(root=>root!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    foreach(var root in volumes)
                    {
                        token.ThrowIfCancellationRequested();
                        if(root.Length!=3||root[1]!=':'){error=$"{root}: fast indexing supports local NTFS drives. Directory scanning is disabled.";continue;}
                        bool loaded=false;
                        if(!_maps.TryGetValue(root,out var map)){map=_cache.Load(root);if(map is not null){_maps[root]=map;loaded=true;}}
                        if(!_client.Connected)
                        {
                            if(map is not null){var cached=map.Pdfs();catalog.ApplyNtfsIndex(root,cached,scopes,excluded,live:false);Changed?.Invoke();found+=cached.Count;}
                            error="Fast indexing needs Windows permission. Existing books are available; directory scanning is disabled.";continue;
                        }
                        var watch=System.Diagnostics.Stopwatch.StartNew();
                        var update=await _client.ReadAsync(root,map,token,records=>
                        {if(watch.ElapsedMilliseconds>=350){Progress?.Invoke(new(found,records,0,root,true,false,Source:map is null?"MFT":"USN"));watch.Restart();}});
                        var pdfs=update.Map.Pdfs();found+=pdfs.Count;
                        string scope=string.Join('|',scopes)+"\0"+string.Join('|',excluded);
                        bool changed=loaded||!_published.TryGetValue(root,out var published)||published.Scope!=scope||published.Books.Count!=pdfs.Count||pdfs.Any(pdf=>!published.Books.TryGetValue(pdf.Identity,out var old)||old!=pdf);
                        if(changed){catalog.ApplyNtfsIndex(root,pdfs,scopes,excluded);_published[root]=(scope,pdfs.ToDictionary(pdf=>pdf.Identity));Changed?.Invoke();}
                        _cache.Save(update.Map,update.Full);_maps[root]=update.Map;
                    }
                    if(error is null&&_client.Connected)catalog.SetSetting("lastIndex",DateTimeOffset.UtcNow.ToString("O"));
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception e){error=e.Message;_enabled=false;}
                finally{lock(_gate)Running=false;Progress?.Invoke(new(found,0,0,"",false,token.IsCancellationRequested,error));}
            });
        }
    }
    public void Watch()
    {
        lock(_gate)
        {
            if(_disposed)return;
            _timer??=new Timer(state=>{lock(_gate){if(!_disposed&&_enabled&&_client.Connected&&!Running)_=ScanAsync();}},null,TimeSpan.FromSeconds(3),TimeSpan.FromSeconds(3));
        }
    }
    public void Cancel(){lock(_gate){_enabled=false;_cancel?.Cancel();}Progress?.Invoke(new(0,0,0,"",false,true));}
    public void Dispose(){lock(_gate){_disposed=true;_enabled=false;_cancel?.Cancel();}_timer?.Dispose();_client.Dispose();}
}
