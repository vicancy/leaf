using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Leaf.Shared;

public sealed record AppHello(string DataDirectory,string? LibraryId,int ProtocolMajor,int Schema,string BinaryVersion,string Profile,string? ScanRoot=null);
public sealed record AppWelcome(string LibraryId,int ProtocolMajor,int Schema,string BinaryVersion,string Profile,int ProcessId,string ConnectionId,bool DesktopLease=true);
public sealed record ContentTicket(string Pipe,int Length,string Sha256);

public static class DaemonWire
{
    public const int Schema=8,InlineBytes=Wire.ControlBytes-2048,ContentBytes=192*1024*1024,MaxRequests=16;
    public const string Version="0.3.10";
    public static void ValidateHello(AppHello hello,string directory,string? scanRoot,string libraryId,int schema,string profile)
    {
        if(!SamePath(hello.DataDirectory,directory)||hello.LibraryId is not null&&hello.LibraryId!=libraryId)
            throw new ProtocolException(ErrorCode.LibraryMismatch,"The requested library does not match this service.");
        if(hello.ScanRoot is not null&&(scanRoot is null||!SamePath(hello.ScanRoot,scanRoot)))
            throw new ProtocolException(ErrorCode.LibraryMismatch,"The running service has a different discovery scope. Stop it normally before changing the scan root.");
        if(hello.ProtocolMajor!=Wire.ProtocolMajor||hello.Schema!=schema||hello.BinaryVersion!=Version||hello.Profile!=profile)
            throw new ProtocolException(ErrorCode.UpgradeRequired,"Upgrade required: incompatible library client.");
    }
    public static string DirectoryKey(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant();
    public static string PipeName(string directory)=>"leaf-r1-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName+"\\"+Environment.UserName+"|"+DirectoryKey(directory))))[..32];
    public static NamedPipeServerStream Server(string name)=>new(name,PipeDirection.InOut,NamedPipeServerStream.MaxAllowedServerInstances,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,256*1024,256*1024);
    public static NamedPipeClientStream Client(string name)=>new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint id);
    public static int Peer(PipeStream pipe,bool server)
    {
        uint id;bool ok=server?GetNamedPipeClientProcessId(pipe.SafePipeHandle,out id):GetNamedPipeServerProcessId(pipe.SafePipeHandle,out id);
        if(!ok)throw new IOException("Unable to verify the local connection.");return checked((int)id);
    }
    public static string Executable(int pid){using var process=Process.GetProcessById(pid);return process.MainModule?.FileName??throw new IOException("Unable to identify the local client.");}
    public static bool SamePath(string a,string b)=>DirectoryKey(a)==DirectoryKey(b);
}

// Raw, backpressured content uses a separate current-user pipe. Only small
// descriptors travel over the control channel; slow content cannot block it.
public sealed class ContentOffer : IAsyncDisposable
{
    readonly NamedPipeServerStream _pipe;
    readonly byte[] _bytes;
    public ContentTicket Ticket {get;}
    public ContentOffer(string controlPipe,byte[] bytes,bool checksum=true)
    {
        if(bytes.Length==0||bytes.Length>DaemonWire.ContentBytes)throw new ProtocolException(ErrorCode.ResourceLimit,"Content exceeds the transfer limit.");
        _bytes=bytes;string name=controlPipe+"-content-"+Guid.NewGuid().ToString("N");_pipe=DaemonWire.Server(name);
        Ticket=new(name,bytes.Length,checksum?Convert.ToHexString(SHA256.HashData(bytes)):"");
    }
    public async Task Send(int expectedPid,CancellationToken cancellation)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _pipe.WaitForConnectionAsync(deadline.Token);
        if(DaemonWire.Peer(_pipe,true)!=expectedPid)throw new ProtocolException(ErrorCode.Forbidden,"Content connection identity mismatch.");
        await _pipe.WriteAsync(_bytes,deadline.Token);
        await _pipe.FlushAsync(deadline.Token);
    }
    public ValueTask DisposeAsync()=>_pipe.DisposeAsync();
    public static async Task<byte[]> Receive(string controlPipe,ContentTicket ticket,int expectedPid,CancellationToken cancellation,bool allowUnhashedImage=false)
    {
        if(ticket.Length<1||ticket.Length>DaemonWire.ContentBytes||!ticket.Pipe.StartsWith(controlPipe+"-content-",StringComparison.Ordinal)||ticket.Pipe.Length!=controlPipe.Length+9+32)
            throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid content descriptor.");
        if(ticket.Sha256.Length!=64&&!(allowUnhashedImage&&ticket.Sha256.Length==0))throw new ProtocolException(ErrorCode.InvalidRequest,"A content checksum is required.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using var pipe=DaemonWire.Client(ticket.Pipe);await pipe.ConnectAsync(deadline.Token);
        if(DaemonWire.Peer(pipe,false)!=expectedPid)throw new ProtocolException(ErrorCode.Forbidden,"Content owner mismatch.");
        byte[] bytes=new byte[ticket.Length];await pipe.ReadExactlyAsync(bytes,deadline.Token);
        if(ticket.Sha256.Length>0&&Convert.ToHexString(SHA256.HashData(bytes))!=ticket.Sha256)throw new InvalidDataException("Content checksum mismatch.");return bytes;
    }
}
