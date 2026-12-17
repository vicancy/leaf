using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace Leaf.Shared;

public sealed class DaemonClient : IAsyncDisposable
{
    readonly NamedPipeClientStream _pipe;
    readonly string _pipeName;
    readonly SemaphoreSlim _send=new(1,1),_capacity=new(DaemonWire.MaxRequests,DaemonWire.MaxRequests);
    readonly CancellationTokenSource _closed=new();
    readonly ConcurrentDictionary<string,TaskCompletionSource<JsonElement>> _pending=new();
    readonly Task _reader;
    public AppWelcome Welcome {get;}
    public event Action<JsonElement>? Event;
    public bool Connected=>!_closed.IsCancellationRequested;
    public double LastServerMilliseconds {get;private set;}
    DaemonClient(NamedPipeClientStream pipe,string name,AppWelcome welcome){_pipe=pipe;_pipeName=name;Welcome=welcome;_reader=Read();}
    public static async Task<DaemonClient> Connect(string directory,string executable,string appExecutable,string? scanRoot=null,CancellationToken cancellation=default,bool start=true,AppHello? hello=null)
    {
        directory=Path.GetFullPath(directory);var name=DaemonWire.PipeName(directory);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        bool launched=false;NamedPipeClientStream? pipe=null;
        try
        {
            while(true)
            {
                pipe=DaemonWire.Client(name);
                try{await pipe.ConnectAsync(250,timeout.Token);break;}
                catch(TimeoutException)
                {
                    pipe.Dispose();pipe=null;
                    if(start&&!launched)
                    {
                        // The daemon itself acquires app.lock before opening SQLite.
                        // A competing launch never terminates an existing owner.
                        var arguments=new List<string>{"--data-dir",directory,"--app-executable",Path.GetFullPath(appExecutable)};
                        if(scanRoot is not null){arguments.Add("--scan-root");arguments.Add(scanRoot);}
                        DaemonProcess.Start(executable,arguments);launched=true;
                    }
                    timeout.Token.ThrowIfCancellationRequested();
                }
            }
            if(!DaemonWire.SamePath(DaemonWire.Executable(DaemonWire.Peer(pipe,false)),executable))throw new ProtocolException(ErrorCode.Forbidden,"The library endpoint belongs to a different executable.");
            string? expected=null;int schema=DaemonWire.Schema;string profile="NotesWriteback";string manifest=Path.Combine(directory,"library.manifest.json");
            if(File.Exists(manifest))using(var document=JsonDocument.Parse(File.ReadAllText(manifest))){expected=document.RootElement.GetProperty("LibraryId").GetString();schema=document.RootElement.GetProperty("Schema").GetInt32();profile=document.RootElement.GetProperty("Profile").GetString()!;}
            hello??=new(directory,expected,Wire.ProtocolMajor,schema,DaemonWire.Version,profile,scanRoot);
            await FramedJson.WriteAsync(pipe,new{id="hello",method="hello",payload=hello},timeout.Token);
            using var reply=await FramedJson.ReadAsync(pipe,timeout.Token)??throw new IOException("The library service closed during negotiation.");
            RequireSuccess(reply.RootElement);
            var welcome=reply.RootElement.GetProperty("value").Deserialize<AppWelcome>(Wire.Json)!;
            if(welcome.LibraryId!=expected&&expected is not null||welcome.Schema!=schema||welcome.ProtocolMajor!=Wire.ProtocolMajor||welcome.Profile!=profile||welcome.BinaryVersion!=DaemonWire.Version)
                throw new ProtocolException(ErrorCode.UpgradeRequired,"The library service requires a compatible Leaf version.");
            var client=new DaemonClient(pipe,name,welcome);pipe=null;return client;
        }
        catch(OperationCanceledException)when(!cancellation.IsCancellationRequested){throw new IOException("The library service is unavailable. Close the previous Leaf normally, or review daemon.log in this library folder.");}
        finally{pipe?.Dispose();}
    }
    static void RequireSuccess(JsonElement response)
    {
        if(response.GetProperty("ok").GetBoolean())return;
        var error=response.GetProperty("error").Deserialize<ApiError>(Wire.Json)!;throw new ProtocolException(error.Code,error.Message,error.Details);
    }
    async Task Send(object value,CancellationToken cancellation)
    {
        await _send.WaitAsync(cancellation);try{await FramedJson.WriteAsync(_pipe,value,cancellation);}finally{_send.Release();}
    }
    async Task SendEncoded(byte[] bytes,CancellationToken cancellation)
    {
        await _send.WaitAsync(cancellation);try{await FramedJson.WriteEncodedAsync(_pipe,bytes,cancellation);}finally{_send.Release();}
    }
    public async Task<object?> Call(string method,object? parameters=null,CancellationToken cancellation=default)
    {
        if(!Connected)throw new ProtocolException(ErrorCode.Disconnected,"Leaf disconnected from its library. Reconnect before retrying; pending writes are not replayed.");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(cancellation,_closed.Token);lifetime.CancelAfter(TimeSpan.FromMinutes(5));
        await _capacity.WaitAsync(lifetime.Token);
        string id=Guid.NewGuid().ToString("N");var result=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);_pending[id]=result;
        ContentOffer? offer=null;Task? upload=null;
        try
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new{id,method,payload=parameters??new{}},Wire.Json);
            if(bytes.Length>DaemonWire.InlineBytes)
            {
                offer=new(_pipeName,JsonSerializer.SerializeToUtf8Bytes(parameters??new{},Wire.Json));upload=offer.Send(Welcome.ProcessId,lifetime.Token);
                await Send(new{id,method,content=offer.Ticket},lifetime.Token);
            }
            else if(ControlCompression.Pack(bytes) is { } packed)await Send(new{id,method,deflated=Convert.ToBase64String(packed),length=bytes.Length},lifetime.Token);
            else await SendEncoded(bytes,lifetime.Token);
            var response=await result.Task.WaitAsync(lifetime.Token);RequireSuccess(response);
            LastServerMilliseconds=response.TryGetProperty("serverMs",out var duration)?duration.GetDouble():0;
            if(upload is not null)await upload;
            if(response.TryGetProperty("deflated",out var deflated))
            {
                using var decoded=JsonDocument.Parse(ControlCompression.Unpack(deflated.GetBytesFromBase64(),response.GetProperty("length").GetInt32()),new JsonDocumentOptions{MaxDepth=32});return decoded.RootElement.GetProperty("value").Clone();
            }
            if(response.TryGetProperty("compressed",out var compressed))
            {
                int length=response.GetProperty("length").GetInt32();if(length<1||length>DaemonWire.ContentBytes)throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid expanded image size.");
                byte[] decoded=new byte[length];
                using var source=new MemoryStream(compressed.GetBytesFromBase64());using var image=new System.IO.Compression.DeflateStream(source,System.IO.Compression.CompressionMode.Decompress);
                image.ReadExactly(decoded);if(image.ReadByte()!=-1)throw new InvalidDataException("Invalid expanded image size.");
                return decoded;
            }
            if(response.TryGetProperty("content",out var content))
            {
                var data=await ContentOffer.Receive(_pipeName,content.Deserialize<ContentTicket>(Wire.Json)!,Welcome.ProcessId,lifetime.Token,allowUnhashedImage:method is "pdf.render" or "library.cover");
                if(response.GetProperty("binary").GetBoolean())return data;
                using var document=JsonDocument.Parse(data);return document.RootElement.GetProperty("value").Clone();
            }
            return response.GetProperty("value").Clone();
        }
        catch(OperationCanceledException)
        {
            if(Connected)try{await Send(new{id=Guid.NewGuid().ToString("N"),method="request.cancel",payload=new{requestId=id}},_closed.Token);}catch(IOException){}
            throw;
        }
        finally
        {
            lifetime.Cancel();if(offer is not null)await offer.DisposeAsync();
            if(upload is not null)try{await upload;}catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}
            _pending.TryRemove(id,out _);_capacity.Release();
        }
    }
    async Task Read()
    {
        try
        {
            while(await FramedJson.ReadAsync(_pipe,_closed.Token) is { } message)
            using(message)
            {
                var value=message.RootElement;
                if(value.TryGetProperty("event",out _)){try{Event?.Invoke(value.Clone());}catch{}continue;}
                if(value.TryGetProperty("id",out var id)&&_pending.TryGetValue(id.GetString()!,out var result))result.TrySetResult(value.Clone());
            }
        }
        catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException or JsonException){}
        finally
        {
            _closed.Cancel();foreach(var pending in _pending.Values)pending.TrySetException(new ProtocolException(ErrorCode.Disconnected,"The library connection closed. A submitted write may have completed; reload before retrying."));
            try{Event?.Invoke(JsonSerializer.SerializeToElement(new{@event="status",message="Library disconnected. Reopen Leaf to reconnect; submitted changes are not replayed."}));}catch{}
        }
    }
    public async ValueTask DisposeAsync(){_closed.Cancel();_pipe.Dispose();await _reader;}
}
