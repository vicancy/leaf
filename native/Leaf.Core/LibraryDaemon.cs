using Leaf.Shared;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;

namespace Leaf.Core;

public sealed class LibraryDaemon : IAsyncDisposable
{
    readonly LegacyLibraryHost _host;
    readonly PdfWritebackScheduler _writeback;
    readonly LegacyOperations _operations;
    readonly SharedContent? _sharedContent;
    readonly BookmarkUpload _bookmarkUploads=new();
    readonly string _directory,_pipeName,_appExecutable;
    readonly string? _scanRoot;
    readonly TimeSpan _idle;
    readonly CancellationTokenSource _stopping=new();
    readonly SemaphoreSlim _domain=new(1,1),_content=new(2,2);
    readonly ConcurrentDictionary<string,Connection> _connections=new();
    readonly object _gate=new();
    Connection? _writer;DateTime _lastActivity=DateTime.UtcNow;bool _paused;
    public LibraryDaemon(LaunchOptions options,string appExecutable,TimeSpan? idle=null)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Leaf requires Windows.");
        _directory=options.DataDirectory??options.DefaultDataDirectory;_pipeName=DaemonWire.PipeName(_directory);_appExecutable=Path.GetFullPath(appExecutable);_idle=idle??TimeSpan.FromSeconds(30);
        _scanRoot=options.ScanRoot;
        if(DaemonWire.SamePath(_appExecutable,Environment.ProcessPath!))throw new ArgumentException("The relay executable cannot be registered as an App writer.");
        _host=new(options,RecycleBin.Move);_operations=new(_host,Environment.ProcessPath!);
        if(_host.Manifest.Schema>=6)_sharedContent=new(_host.Catalog);
        _operations.Event+=value=>{foreach(var connection in _connections.Values)connection.Event(value);};
        _paused=File.Exists(Path.Combine(_directory,"writes.paused"));
        _writeback=new(_host.Catalog,()=>_paused||File.Exists(Path.Combine(_directory,"writes.paused")),document=>{_sharedContent?.Collect();foreach(var connection in _connections.Values)connection.Event(new{@event="shared-notes-changed",documentId=document});});
        if(!_paused&&!_host.Catalog.WritebackEnabled){_host.Index.Watch();_= _host.Index.ScanAsync();}
    }
    public async Task Run(CancellationToken cancellation=default)
    {
        using var registration=cancellation.Register(()=>_stopping.Cancel());
        await Task.Run(_writeback.Recover);
        if(!_paused&&_host.Catalog.WritebackEnabled){_host.Index.Watch();_= _host.Index.ScanAsync();}
        var idle=CheckIdle();var writeback=_writeback.Run(_stopping.Token);
        try
        {
            while(!_stopping.IsCancellationRequested)
            {
                var pipe=DaemonWire.Server(_pipeName);
                try{await pipe.WaitForConnectionAsync(_stopping.Token);}
                catch{pipe.Dispose();throw;}
                if(_connections.Count>=16){pipe.Dispose();continue;}
                var connection=new Connection(this,pipe);_connections[connection.Id]=connection;
                connection.Work=connection.Run();
            }
        }
        catch(OperationCanceledException)when(_stopping.IsCancellationRequested){}
        finally
        {
            _stopping.Cancel();foreach(var c in _connections.Values)c.Close();
            await Task.WhenAll(_connections.Values.Select(c=>c.Work));await idle;await writeback;
        }
    }
    async Task CheckIdle()
    {
        try
        {
            while(true)
            {
                await Task.Delay(250,_stopping.Token);
                bool paused=File.Exists(Path.Combine(_directory,"writes.paused"));
                if(paused&&!_paused)_host.Index.Cancel();_paused=paused;
                if(File.Exists(Path.Combine(_directory,"stop.request"))){File.Delete(Path.Combine(_directory,"stop.request"));_stopping.Cancel();return;}
                lock(_gate)
                {
                    if(_host.Catalog.HasWritebackWork||_connections.Count!=0||!_host.Index.CurrentTask.IsCompleted||!_host.Cleanup.CurrentTask.IsCompleted)_lastActivity=DateTime.UtcNow;
                    else if(DateTime.UtcNow-_lastActivity>_idle){_stopping.Cancel();return;}
                }
            }
        }
        catch(OperationCanceledException){}
    }
    public async ValueTask DisposeAsync(){_stopping.Cancel();_sharedContent?.Dispose();await _host.DisposeAsync();}
    static ApiError Error(Exception e)=>new(e is ProtocolException protocol?protocol.Code:e is OperationCanceledException?ErrorCode.Cancelled:e is FileNotFoundException?ErrorCode.NotFound:ErrorCode.InvalidRequest,e.Message,(e as ProtocolException)?.Details);
    sealed class Connection
    {
        readonly LibraryDaemon _owner;readonly NamedPipeServerStream _pipe;readonly CancellationTokenSource _closed=new();
        readonly SemaphoreSlim _send=new(1,1);
        readonly ConcurrentDictionary<string,(CancellationTokenSource Cancel,Task Work)> _requests=new();
        bool _app,_ready,_legacyWriter;int _pid;int _events;SharedClient? _sharedClient;string _helloId="hello";
        public string Id {get;}=Guid.NewGuid().ToString("N");
        public Task Work {get;set;}=Task.CompletedTask;
        public Connection(LibraryDaemon owner,NamedPipeServerStream pipe){_owner=owner;_pipe=pipe;}
        public void Close(){_closed.Cancel();_pipe.Dispose();}
        public void Event(object value)
        {
            if(!_ready||_closed.IsCancellationRequested)return;
            if(Interlocked.Increment(ref _events)>8){Interlocked.Decrement(ref _events);return;}
            _=SendEvent(value);
        }
        async Task SendEvent(object value){try{await Send(value);}catch(Exception e)when(e is IOException or ObjectDisposedException or OperationCanceledException){}finally{Interlocked.Decrement(ref _events);}}
        async Task Send(object value)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await _send.WaitAsync(timeout.Token);try{await FramedJson.WriteAsync(_pipe,value,timeout.Token);}finally{_send.Release();}
        }
        async Task SendEncoded(byte[] bytes)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await _send.WaitAsync(timeout.Token);try{await FramedJson.WriteEncodedAsync(_pipe,bytes,timeout.Token);}finally{_send.Release();}
        }
        async Task Handshake()
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);deadline.CancelAfter(TimeSpan.FromSeconds(5));
            using var message=await FramedJson.ReadAsync(_pipe,deadline.Token)??throw new IOException("Missing hello.");
            var request=message.RootElement;
            _helloId=request.GetProperty("id").GetString()??throw new ProtocolException(ErrorCode.InvalidRequest,"Missing handshake request ID.");
            if(_helloId.Length is <1 or >100)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid handshake request ID.");
            if(request.GetProperty("method").GetString()!="hello")throw new ProtocolException(ErrorCode.InvalidRequest,"Negotiate before calling the library.");
            var hello=request.GetProperty("payload").Deserialize<AppHello>(Wire.Json)!;
            _pid=DaemonWire.Peer(_pipe,true);var executable=DaemonWire.Executable(_pid);
            _app=DaemonWire.SamePath(executable,_owner._appExecutable);
            if(!_app&&!DaemonWire.SamePath(executable,Environment.ProcessPath!))throw new ProtocolException(ErrorCode.Forbidden,"This executable is not registered for the library.");
            DaemonWire.ValidateHello(hello,_owner._directory,_owner._scanRoot,_owner._host.Manifest.LibraryId,_owner._host.Manifest.Schema,_owner._host.Manifest.Profile);
            lock(_owner._gate)
            {
                if(_app&&_owner._writer is not null&&_owner._sharedContent is null)throw new ProtocolException(ErrorCode.Conflict,"This library already has an App writer. Close it normally before connecting another window.");
                if(_app&&_owner._writer is null){_owner._writer=this;_legacyWriter=true;}
            }
            await Send(new{id=_helloId,ok=true,value=new AppWelcome(_owner._host.Manifest.LibraryId,Wire.ProtocolMajor,_owner._host.Manifest.Schema,DaemonWire.Version,_owner._host.Manifest.Profile,Environment.ProcessId,Id,_legacyWriter)});
            _ready=true;
        }
        public async Task Run()
        {
            try
            {
                try{await Handshake();}catch(Exception e){await Send(new{id=_helloId,ok=false,error=Error(e)});return;}
                while(await FramedJson.ReadAsync(_pipe,_closed.Token) is { } message)
                using(message)
                {
                    var request=message.RootElement.Clone();string id=request.GetProperty("id").GetString()!,method=request.GetProperty("method").GetString()!;
                    if(id.Length>100||_requests.ContainsKey(id)){await Send(new{id,ok=false,error=new ApiError(ErrorCode.InvalidRequest,"Duplicate or invalid request id.")});continue;}
                    try{MethodAccess.Require(Profile,Access,method);}
                    catch(ProtocolException error){await Send(new{id,ok=false,error=Error(error)});continue;}
                    if(method=="request.cancel")
                    {
                        if(_requests.TryGetValue(request.GetProperty("payload").GetProperty("requestId").GetString()!,out var pending))pending.Cancel.Cancel();
                        await Send(new{id,ok=true,value=true});continue;
                    }
                    if(method=="daemon.status")
                    {
                        await Send(new{id,ok=true,value=new{libraryId=_owner._host.Manifest.LibraryId,profile=_owner._host.Manifest.Profile,pid=Environment.ProcessId,paused=_owner._paused,requests=_requests.Count,indexRunning=_owner._host.Index.Running,managedBytes=GC.GetTotalMemory(false),collections=GC.CollectionCount(2)}});continue;
                    }
                    if(method=="daemon.pause")
                    {
                        _owner._paused=true;File.WriteAllText(Path.Combine(_owner._directory,"writes.paused"),"App-only recovery pause");_owner._host.Index.Cancel();await Send(new{id,ok=true,value=true});continue;
                    }
                    if(method=="daemon.resume"){File.Delete(Path.Combine(_owner._directory,"writes.paused"));_owner._paused=false;await Send(new{id,ok=true,value=true});continue;}
                    if(method=="daemon.stop")
                    {
                        _owner._paused=true;await Send(new{id,ok=true,value=true});_owner._stopping.Cancel();break;
                    }
                    if(method=="cleanup.cancel"){_owner._host.Cleanup.Cancel();await Send(new{id,ok=true,value=true});continue;}
                    if(_requests.Count>=DaemonWire.MaxRequests){await Send(new{id,ok=false,error=new ApiError(ErrorCode.ResourceLimit,"Too many pending library requests.")});continue;}
                    var cancel=CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
                    // Insert before dispatch so even a synchronous failure removes the entry.
                    var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _requests[id]=(cancel,finished.Task);_=Execute(id,method,request,cancel,finished);
                }
            }
            catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException or JsonException or ProtocolException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException){}
            finally
            {
                Close();await Task.WhenAll(_requests.Values.Select(p=>p.Work));
                if(_sharedClient is not null)_owner._sharedContent?.Disconnect(_sharedClient.ClientId+":"+Id);
                _owner._bookmarkUploads.Disconnect(Id);_owner._host.Catalog.ReleaseReading(Id);
                lock(_owner._gate){if(_owner._writer==this)_owner._writer=null;_owner._lastActivity=DateTime.UtcNow;}
                _owner._connections.TryRemove(Id,out _);
            }
        }
        async Task Execute(string id,string method,JsonElement request,CancellationTokenSource cancel,TaskCompletionSource finished)
        {
            try
            {
                JsonElement payload;
                if(request.TryGetProperty("content",out var content))
                {
                    if(!await _owner._content.WaitAsync(0,cancel.Token))throw new ProtocolException(ErrorCode.ResourceLimit,"Two content transfers are already active.");
                    try{using var json=JsonDocument.Parse(await ContentOffer.Receive(_owner._pipeName,content.Deserialize<ContentTicket>(Wire.Json)!,_pid,cancel.Token));payload=json.RootElement.Clone();}
                    finally{_owner._content.Release();}
                }
                else if(request.TryGetProperty("deflated",out var deflated))
                {
                    using var decoded=JsonDocument.Parse(ControlCompression.Unpack(deflated.GetBytesFromBase64(),request.GetProperty("length").GetInt32()),new JsonDocumentOptions{MaxDepth=32});payload=decoded.RootElement.GetProperty("payload").Clone();
                }
                else payload=request.GetProperty("payload");
                object? value;
                var execution=System.Diagnostics.Stopwatch.StartNew();
                bool ownsDocument=method.StartsWith("pdf.",StringComparison.Ordinal)||method is "library.recycle" or "cleanup.recycle";
                if(ownsDocument)await _owner._domain.WaitAsync(cancel.Token);
                try
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    bool writesPaused=_owner._paused||File.Exists(Path.Combine(_owner._directory,"writes.paused"));
                    MethodAccess.Require(Profile,Access,method,writesPaused);
                    // After acceptance, a disconnect cannot abandon a native save or
                    // release its document. The next writer waits for this task.
                    if(method is "pdf.save" or "pdf.save-copy")try{await Send(new{@event="request-accepted",requestId=id,method});}catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}
                    value=MethodAccess.IsShared(Profile,method)?await Shared(method,payload,cancel.Token):await _owner._operations.Handle(method,payload,writesPaused);
                }
                finally{if(ownsDocument)_owner._domain.Release();}
                cancel.Token.ThrowIfCancellationRequested();
                double serverMs=execution.Elapsed.TotalMilliseconds;
                bool binary=value is byte[];byte[] bytes=binary?(byte[])value!:JsonSerializer.SerializeToUtf8Bytes(new{id,ok=true,value,serverMs},Wire.Json);
                bool image=binary&&method is "pdf.render" or "library.cover";
                if(image&&CompressImage(bytes) is { } compressed)
                {await Send(new{id,ok=true,length=bytes.Length,compressed=Convert.ToBase64String(compressed),serverMs});return;}
                if(binary||bytes.Length>DaemonWire.InlineBytes)
                {
                    if(!await _owner._content.WaitAsync(0,cancel.Token))throw new ProtocolException(ErrorCode.ResourceLimit,"Two content transfers are already active.");
                    try
                    {
                        // Ephemeral images use the reliable local pipe directly;
                        // PDF and JSON content retain end-to-end SHA-256 checks.
                        await using var offer=new ContentOffer(_owner._pipeName,bytes,checksum:!image);
                        await Send(new{id,ok=true,content=offer.Ticket,binary,serverMs});await offer.Send(_pid,cancel.Token);
                    }
                    finally{_owner._content.Release();}
                }
                else if(ControlCompression.Pack(bytes) is { } packed)await Send(new{id,ok=true,deflated=Convert.ToBase64String(packed),length=bytes.Length,serverMs});
                else await SendEncoded(bytes);
            }
            catch(Exception error)
            {
                try{await Send(new{id,ok=false,error=Error(error)});}catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}
            }
            finally{_requests.TryRemove(id,out _);cancel.Dispose();finished.TrySetResult();}
        }
        FeatureProfile Profile=>Enum.Parse<FeatureProfile>(_owner._host.Manifest.Profile);
        ClientAccess Access=>new(Id,_app?ClientKind.App:ClientKind.Extension,_legacyWriter);

        async Task<object?> Shared(string method,JsonElement p,CancellationToken cancellation)
        {
            var catalog=_owner._host.Catalog;string Text(string name)=>p.GetProperty(name).GetString()!;
            if(method=="client.open")
            {
                var registered=catalog.OpenSharedClient(_app?"App":"Extension",p.TryGetProperty("token",out var token)?token.GetString():null);
                if(_sharedClient is not null&&_sharedClient.ClientId!=registered.ClientId)_owner._sharedContent!.Disconnect(_sharedClient.ClientId+":"+Id);
                return _sharedClient=registered;
            }
            var client=_sharedClient??throw new ProtocolException(ErrorCode.Forbidden,"Register this library client before calling shared methods.");
            var reader=client with{ClientId=client.ClientId+":"+Id};
            if(!catalog.Unified&&(method.StartsWith("reading.",StringComparison.Ordinal)||method=="document.metadata"))throw new ProtocolException(ErrorCode.UpgradeRequired,"Enable the shared library profile before using metadata and reading leases.");
            if(method is "bookmark.create" or "bookmark.update" or "bookmark.delete" or "bookmark.reanchor")
            {
                var result=await Task.Run(()=>catalog.SharedBookmarkCommand(client,method,p),cancellation);
                foreach(var connection in _owner._connections.Values)connection.Event(new{@event="shared-changed",documentId=Text("documentId")});return result;
            }
            if(method is "annotation.create" or "annotation.update" or "annotation.delete" or "annotation.reanchor")
            {var result=catalog.LibraryCommand(client,method,p);foreach(var connection in _owner._connections.Values)connection.Event(new{@event="shared-notes-changed",documentId=Text("documentId")});return result;}
            if(method is "library.edit" or "library.discovery" or "document.patchMetadata" or "tag.create" or "tag.rename" or "tag.delete" or "shelf.create" or "shelf.rename" or "shelf.delete" or "membership.add" or "membership.remove" or "membership.move" or "library.resolveImport")
            {var result=catalog.LibraryCommand(client,method,p);foreach(var connection in _owner._connections.Values)connection.Event(new{@event="shared-library-changed"});return result;}
            switch(method)
            {
                case "pdf.writeback-status":return catalog.WritebackStatus(Text("documentId"));
                case "pdf.retry":return catalog.RetryWriteback(Text("documentId"));
                case "annotation.read":return catalog.AnnotationRead(Text("documentId"),Text("id"),p.GetProperty("version").GetInt64(),p.GetProperty("offset").GetInt32());
                case "pdf.export-copy":return await _owner._sharedContent!.Export(reader,Text("documentId"),cancellation);
                case "annotation.list":return catalog.AnnotationList(Text("documentId"),p.TryGetProperty("after",out var noteAfter)?noteAfter.GetString():null,p.TryGetProperty("snapshotToken",out var noteSnapshot)?noteSnapshot.GetString():null);
                case "document.metadata":return catalog.MetadataValue(Text("documentId"));
                case "library.book":return catalog.WebGet(Text("documentId"));
                case "reading.activate":return catalog.ActivateReading(Id,Text("documentId"),Text("revisionId"));
                case "reading.update":return catalog.UpdateReading(Id,p);
                case "reading.release":catalog.ReleaseReading(Id,Text("documentId"),Text("leaseId"));return true;
                case "library.list":return await Task.Run(()=>catalog.WebSearch(p.Deserialize<WebQuery>(Wire.Json)!),cancellation);
                case "document.open":return await _owner._sharedContent!.Open(reader,Text("documentId"),p.TryGetProperty("password",out var password)?password.GetString():null,cancellation,_owner._paused||File.Exists(Path.Combine(_owner._directory,"writes.paused")));
                case "document.read":return await Task.Run(()=>_owner._sharedContent!.Read(reader,Text("sessionId"),Text("revisionId"),p.GetProperty("offset").GetInt64(),p.GetProperty("length").GetInt32()),cancellation);
                case "stream.ack":_owner._sharedContent!.Acknowledge(reader,Text("sessionId"),Text("revisionId"),p.GetProperty("nextOffset").GetInt64());return true;
                case "stream.cancel":case "session.close":_owner._sharedContent!.Close(reader,Text("sessionId"));return true;
                case "bookmark.list":return await Task.Run(()=>catalog.SharedBookmarkList(client,Text("documentId"),p.TryGetProperty("snapshotToken",out var snapshot)?snapshot.GetString():null,p.TryGetProperty("afterPage",out var after)?after.GetInt32():-1),cancellation);
                case "events.read":return catalog.SharedEvents(Text("cursor"));
                case "operation.receipt":return catalog.SharedReceipt(client,Text("writerEpoch"),Text("operationId"));
                case "migration.review":return catalog.ImportReview(p.TryGetProperty("documentId",out var document)?document.GetString():null,p.TryGetProperty("offset",out var offset)?offset.GetInt32():0);
                case "document.associate":return await Task.Run(()=>catalog.AssociateDocument(Text("namespace"),Text("legacyId"),Text("documentId"),Text("sha256"),p.GetProperty("byteLength").GetInt64()),cancellation);
                case "migration.raw":return catalog.ImportRaw(Text("namespace"),Text("legacyId"),p.GetProperty("offset").GetInt32());
                case "migration.resolve":return catalog.ResolveImport(Text("namespace"),Text("legacyId"),Text("action"),Text("bookmarkId"),p.GetProperty("expectedVersion").GetInt64());
                case "migration.upload.begin":return _owner._bookmarkUploads.Begin(Id,Text("namespace"),Text("legacyId"),p.GetProperty("byteLength").GetInt32(),Text("sha256"));
                case "migration.upload.chunk":return _owner._bookmarkUploads.Append(Id,Text("uploadId"),p.GetProperty("offset").GetInt32(),Text("data"));
                case "migration.upload.cancel":_owner._bookmarkUploads.Disconnect(Id);return true;
                case "migration.upload.finish":
                    var input=_owner._bookmarkUploads.Finish(Id,Text("uploadId"));if(p.TryGetProperty("entity",out var notesEntity)&&notesEntity.GetString()=="notes")return catalog.ImportBrowserNotes(input.Source,input.LegacyId,input.Raw,p.TryGetProperty("dryRun",out var notesPreview)&&notesPreview.GetBoolean());return await Task.Run(()=>p.TryGetProperty("entity",out var entity)&&entity.GetString()=="library"?catalog.StageLibraryImport(input.Source,input.LegacyId,input.Raw,p.TryGetProperty("dryRun",out var previewLibrary)&&previewLibrary.GetBoolean()):catalog.ImportBrowserBookmarks(input.Source,input.LegacyId,input.Raw,p.TryGetProperty("dryRun",out var preview)&&preview.GetBoolean()),cancellation);
                case "migration.import":return await Task.Run(()=>catalog.ImportBrowserBookmarks(Text("namespace"),Text("legacyId"),Text("rawJson"),p.TryGetProperty("dryRun",out var dry)&&dry.GetBoolean()),cancellation);
                default:throw new ProtocolException(ErrorCode.InvalidRequest,"Unknown shared operation.");
            }
        }
        static byte[]? CompressImage(byte[] bytes)
        {
            if(bytes.Length<4096||bytes.Length>32*1024*1024)return null;
            // Sample across the raster so noisy scans avoid expensive compression.
            Span<byte> sample=stackalloc byte[4096];
            for(int i=0;i<16;i++)bytes.AsSpan((bytes.Length-256)*i/15,256).CopyTo(sample.Slice(i*256,256));
            using(var trial=new MemoryStream())
            {
                using(var compressor=new System.IO.Compression.DeflateStream(trial,System.IO.Compression.CompressionLevel.Fastest,true))compressor.Write(sample);
                if(trial.Length>1024)return null;
            }
            using var output=new MemoryStream();
            using(var compressor=new System.IO.Compression.DeflateStream(output,System.IO.Compression.CompressionLevel.Fastest,true))compressor.Write(bytes);
            return output.Length<=128*1024?output.ToArray():null;
        }
    }
}
