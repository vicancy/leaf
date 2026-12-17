using Leaf.Shared;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;

// A deliberately small protocol peer: no database, migration, file path, or PDF writer.
internal static class SharedLibraryProtocolTests
{
    sealed record StreamChunk(string StreamId,string RevisionId,long Offset,int Length,string Sha256,string Data);
    sealed record StreamAck(string StreamId,long NextOffset);
    sealed record StreamCancel(string StreamId);
    public const string Origin="chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/";
    public static async Task Relay(string pipe,string origin)
    {
        try{await NativeRelay.RunAsync(Console.OpenStandardInput(),Console.OpenStandardOutput(),pipe,origin,[Origin]);}
        catch(Exception e){Console.Error.WriteLine(e.Message);Environment.ExitCode=2;}
    }
    public static async Task Peer(NamedPipeServerStream server,CancellationToken cancellation)
    {
        await server.WaitForConnectionAsync(cancellation);bool hello=false;string? active=null;long sent=0,acknowledged=0;const int total=8*1024*1024;
        async Task Send(string id,string method,object payload)=>await FramedJson.WriteAsync(server,new{id,method,payload},cancellation);
        async Task Fill()
        {
            while(active is not null&&sent<total&&sent-acknowledged<Wire.ChunkBytes*Wire.UnacknowledgedChunks)
            {
                int count=(int)Math.Min(Wire.ChunkBytes,total-sent);var bytes=new byte[count];
                for(int i=0;i<count;i++)bytes[i]=(byte)((sent+i)%251);
                var chunk=new StreamChunk(active,"fixed-revision",sent,count,Convert.ToHexString(SHA256.HashData(bytes)),Convert.ToBase64String(bytes));
                await Send("","stream.chunk",chunk);sent+=count;
            }
        }
        try
        {
            while(await FramedJson.ReadAsync(server,cancellation) is { } request)
            using(request)
            {
                var root=request.RootElement;string id=root.GetProperty("id").GetString()!,method=root.GetProperty("method").GetString()!;
                var payload=root.GetProperty("payload");
                try
                {
                    if(method=="hello")
                    {
                        // This peer tests framing and flow control; production handshake checks use DaemonWire.
                        hello=true;await Send(id,"result",new{libraryId=payload.GetProperty("libraryId").GetString()});continue;
                    }
                    if(!hello)throw new ProtocolException(ErrorCode.Forbidden,"Handshake required.");
                    if(method=="probe.ping"){await Send(id,"result",new{pong=true});continue;}
                    if(method=="probe.stream")
                    {
                        if(active is not null)throw new ProtocolException(ErrorCode.ResourceLimit,"Only one probe stream is allowed.");
                        active="s1";sent=acknowledged=0;await Send(id,"result",new{streamId=active,revisionId="fixed-revision",length=total});await Fill();continue;
                    }
                    MethodAccess.Require(FeatureProfile.NotesExport,new("probe",ClientKind.Extension,false),method);
                    if(method=="stream.cancel")
                    {
                        if(payload.GetProperty("streamId").GetString()!=active)throw new ProtocolException(ErrorCode.NotFound,"Stream is not active.");
                        active=null;await Send(id,"result",new{cancelled=true});continue;
                    }
                    if(method=="stream.ack")
                    {
                        long next=payload.GetProperty("nextOffset").GetInt64();
                        if(active is null||payload.GetProperty("streamId").GetString()!=active||next<=acknowledged||next>sent||(next!=total&&next%Wire.ChunkBytes!=0))
                            throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid stream acknowledgement.");
                        acknowledged=next;await Fill();if(acknowledged==total){active=null;await Send(id,"stream.done",new{length=total});}continue;
                    }
                    throw new ProtocolException(ErrorCode.InvalidRequest,"The probe does not implement domain operations.");
                }
                catch(ProtocolException error){await Send(id,"error",new ApiError(error.Code,error.Message));}
            }
        }
        catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}
    }
    public static NamedPipeServerStream Server(string name)=>new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    public static async Task Serve(string name)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Console.WriteLine("READY");
        try{while(!timeout.IsCancellationRequested){using var server=Server(name);await Peer(server,timeout.Token);}}
        catch(OperationCanceledException){}
    }
    public static async Task Run()
    {
        int checks=0;void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        foreach(string bad in new[]{"chrome-extension://bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb/",Origin+"page.html","https://example.invalid/","chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.evil/"})
        {bool rejected=false;try{NativeRelay.RequireOrigin(bad,[Origin]);}catch(ProtocolException e){rejected=e.Code==ErrorCode.Forbidden;}Check(rejected,"Unregistered/malformed native origin rejected: "+bad);}
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var latencies=new List<double>();long received=0;var transfer=Stopwatch.StartNew();
        for(int connection=0;connection<2;connection++)
        {
            var name="leaf-protocol-probe-"+Guid.NewGuid().ToString("N");using var server=Server(name);var peer=Peer(server,timeout.Token);
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.ArgumentList.Add("--native-relay");start.ArgumentList.Add(name);start.ArgumentList.Add(Origin);
            using var process=Process.Start(start)!;var input=process.StandardOutput.BaseStream;var output=process.StandardInput.BaseStream;
            async Task Send(string id,string method,object payload)=>await FramedJson.WriteAsync(output,new{id,method,payload},timeout.Token);
            async Task<JsonDocument> Read()=>await FramedJson.ReadAsync(input,timeout.Token)??throw new EndOfStreamException();
            await Send("hello","hello",new{libraryId="probe-library"});
            using(var response=await Read())Check(response.RootElement.GetProperty("payload").GetProperty("libraryId").GetString()=="probe-library","Fresh worker process negotiates the same library: "+connection);
            await Send("forbidden","draft.write",new{});
            using(var response=await Read())Check(response.RootElement.GetProperty("method").GetString()=="error"&&response.RootElement.GetProperty("payload").GetProperty("code").GetString()=="Forbidden","Real pipe dispatch refuses extension legacy writes");
            await Send("open","probe.stream",new{});using(var opened=await Read())Check(opened.RootElement.GetProperty("id").GetString()=="open","Stream starts with a bounded control response");
            for(int i=0;i<4;i++)using(await Read()){}
            // Withhold all acknowledgements: data cannot grow, but control must progress.
            var ping=Stopwatch.StartNew();await Send("ping","probe.ping",new{});
            using(var pong=await Read())Check(pong.RootElement.GetProperty("id").GetString()=="ping","Control progresses while four data chunks remain unacknowledged");
            latencies.Add(ping.Elapsed.TotalMilliseconds);
            await Send("cancel","stream.cancel",new StreamCancel("s1"));
            using(var cancelled=await Read())Check(cancelled.RootElement.GetProperty("payload").GetProperty("cancelled").GetBoolean(),"Cancellation frees the stream without closing control channel");
            if(connection==1)
            {
                await Send("open-again","probe.stream",new{});using(await Read()){}
                transfer.Restart();long offset=0;
                while(offset<8*1024*1024)
                {
                    using var response=await Read();var chunk=response.RootElement.GetProperty("payload").Deserialize<StreamChunk>(Wire.Json)!;
                    var bytes=Convert.FromBase64String(chunk.Data);
                    if(chunk.Offset!=offset||chunk.RevisionId!="fixed-revision"||chunk.Sha256!=Convert.ToHexString(SHA256.HashData(bytes)))throw new Exception("Stream offset/revision/hash mismatch.");
                    offset+=bytes.Length;await Send("ack","stream.ack",new StreamAck(chunk.StreamId,offset));
                }
                using(var done=await Read())Check(done.RootElement.GetProperty("method").GetString()=="stream.done","8 MiB transfer verifies every offset, revision and SHA-256");
                received=offset;transfer.Stop();
            }
            output.Close();await process.WaitForExitAsync(timeout.Token);await peer;
            Check(process.ExitCode==0,"Relay exits after browser input EOF: "+await process.StandardError.ReadToEndAsync());
        }
        using(var oversized=new MemoryStream(new byte[]{0xff,0xff,0xff,0x7f}))
        {bool rejected=false;try{using var _=await FramedJson.ReadAsync(oversized);}catch(ProtocolException e){rejected=e.Code==ErrorCode.ResourceLimit;}Check(rejected,"Oversized frame rejected before body allocation/read");}
        using(var partial=new MemoryStream(new byte[]{5,0,0,0,123}))
        {bool rejected=false;try{using var _=await FramedJson.ReadAsync(partial);}catch(EndOfStreamException){rejected=true;}Check(rejected,"Truncated frame is a connection failure, never a new message");}
        using(var output=new MemoryStream())
        {bool rejected=false;try{await FramedJson.WriteAsync(output,new{method="hello",payload=new string('x',Wire.ControlBytes)});}catch(ProtocolException e){rejected=e.Code==ErrorCode.ResourceLimit;}Check(rejected&&output.Length==0,"Oversized control payload is rejected before writing its header");}
        using(var output=new MemoryStream())
        {bool rejected=false;try{await FramedJson.WriteAsync(output,new{method="stream.chunk",payload=new{length=Wire.ChunkBytes+1,data="AA=="}});}catch(ProtocolException e){rejected=e.Code==ErrorCode.ResourceLimit;}Check(rejected,"Raw chunk limit is independent from envelope limit");}
        using(var output=new MemoryStream())
        {bool rejected=false;try{await FramedJson.WriteAsync(output,new{method="stream.chunk",payload=new{length=2,data="AA=="}});}catch(ProtocolException e){rejected=e.Code==ErrorCode.InvalidRequest;}Check(rejected,"Mismatched decoded chunk length cannot cross the relay");}
        {
            var name="leaf-cancel-probe-"+Guid.NewGuid().ToString("N");using var server=Server(name);
            using var client=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            var accept=server.WaitForConnectionAsync();await client.ConnectAsync(2000);await accept;
            var writing=server.WriteAsync(new byte[]{10,0,0,0,123}).AsTask();
            using var cancel=new CancellationTokenSource(100);bool cancelled=false;
            try{using var _=await FramedJson.ReadAsync(client,cancel.Token);}catch(OperationCanceledException){cancelled=true;}
            await writing;
            Check(cancelled&&!client.IsConnected,"Cancellation during a partial frame closes the poisoned pipe");
        }
        var directory=Path.Combine(SharedLibraryFixtures.Repository,".qa","shared-library");Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"protocol-probe.json"),JsonSerializer.Serialize(new{checks,bytes=received,elapsedMs=transfer.Elapsed.TotalMilliseconds,throughputMiBPerSecond=received/1048576d/transfer.Elapsed.TotalSeconds,pingWithStalledStreamMs=latencies,
            scope="real current-user named pipe and separate stdio relay processes; browser registration/worker lifecycle not yet exercised"},SharedLibraryFixtures.Json));
        Console.WriteLine($"Verified {checks} protocol checks. Evidence: {directory}");
    }
}
