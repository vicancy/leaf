using System.IO.Pipes;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace Leaf.Shared;

public static partial class NativeRelay
{
    [GeneratedRegex("^chrome-extension://[a-p]{32}/$",RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionOrigin();
    public static void RequireOrigin(string origin,IReadOnlyCollection<string> allowedOrigins)
    {
        if(!ExtensionOrigin().IsMatch(origin)||!allowedOrigins.Contains(origin,StringComparer.Ordinal))
            throw new ProtocolException(ErrorCode.Forbidden,"This extension origin is not registered.");
    }
    public static async Task RunAsync(Stream input,Stream output,string pipeName,string origin,IReadOnlyCollection<string> allowedOrigins,CancellationToken cancellation=default,AppHello? boundHello=null)
    {
        RequireOrigin(origin,allowedOrigins);
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await pipe.ConnectAsync(5000,stop.Token);
        async Task Copy(Stream from,Stream to)
        {
            while(await FramedJson.ReadAsync(from,stop.Token) is { } message)
                using(message)
                {
                    var value=message.RootElement;
                    if(boundHello is not null&&ReferenceEquals(from,input)&&value.TryGetProperty("method",out var method)&&method.GetString()=="hello")
                    {
                        var p=value.GetProperty("payload");
                        if(p.TryGetProperty("libraryId",out var expected)&&expected.ValueKind!=JsonValueKind.Null&&expected.GetString()!=boundHello.LibraryId)throw new ProtocolException(ErrorCode.LibraryMismatch,"The registered host points to a different library.");
                        string profile=p.GetProperty("profile").GetString()!;
                        if(profile=="Shared"&&p.TryGetProperty("profiles",out var supported)&&supported.EnumerateArray().Any(x=>x.GetString()==boundHello.Profile))profile=boundHello.Profile;
                        var hello=boundHello with{ProtocolMajor=p.GetProperty("protocolMajor").GetInt32(),BinaryVersion=p.GetProperty("binaryVersion").GetString()!,Profile=profile};
                        await FramedJson.WriteAsync(to,new{id=value.GetProperty("id").GetString(),method="hello",payload=hello},stop.Token);
                    }
                    else await FramedJson.WriteAsync(to,value,stop.Token);
                }
        }
        var incoming=Copy(input,pipe);var outgoing=Copy(pipe,output);
        try{await await Task.WhenAny(incoming,outgoing);}
        finally
        {
            stop.Cancel();pipe.Dispose();input.Dispose();
            try{await Task.WhenAll(incoming,outgoing);}catch(Exception e)when(e is OperationCanceledException or ObjectDisposedException or IOException){}
        }
    }
}
