using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace Leaf.Core;

public static class NtfsWorker
{
    public const string Prefix="leaf-ntfs-";
    public static void Run(string pipeName)
    {
        if(!pipeName.StartsWith(Prefix,StringComparison.Ordinal)||!Guid.TryParseExact(pipeName[Prefix.Length..],"N",out _))throw new ArgumentException("Invalid index channel.");
        using var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.None,TokenImpersonationLevel.Identification);
        pipe.Connect(15000);using var reader=new BinaryReader(pipe,Encoding.UTF8,true);using var writer=new BinaryWriter(pipe,Encoding.UTF8,true);
        writer.Write(1);writer.Flush();
        while(pipe.IsConnected)
        {
            string root;ulong serial,journal;long cursor;
            try{root=reader.ReadString();serial=reader.ReadUInt64();journal=reader.ReadUInt64();cursor=reader.ReadInt64();}catch(EndOfStreamException){break;}
            bool began=false;
            try
            {
                using var volume=new NtfsVolume(root);
                bool full=NtfsVolume.NeedsFullIndex(serial,journal,cursor,volume.Serial,volume.JournalId,volume.FirstUsn,volume.NextUsn);
                long start=full?volume.NextUsn:cursor;
                writer.Write(true);writer.Write(full);writer.Write(volume.Serial);writer.Write(volume.RootId);writer.Write(volume.JournalId);began=true;
                long next=volume.Read(full,start,(data,length,enumeration)=>{writer.Write(length);writer.Write(enumeration);writer.Write(data,0,length);writer.Flush();});
                writer.Write(0);writer.Write(next);writer.Flush();
            }
            catch(Exception error)
            {
                if(!pipe.IsConnected)break;
                if(began)writer.Write(-1);else writer.Write(false);
                writer.Write(error.Message);writer.Flush();
            }
        }
    }
}

public sealed class NtfsIndexClient:IDisposable
{
    NamedPipeServerStream? _pipe;
    Process? _worker;
    public bool Connected=>_pipe?.IsConnected==true;
    public async Task ConnectAsync(string executable)
    {
        if(Connected)return;Dispose();
        var name=NtfsWorker.Prefix+Guid.NewGuid().ToString("N");
        var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        _pipe=pipe;
        try
        {
            var start=new ProcessStartInfo(executable){UseShellExecute=true,Verb="runas",WindowStyle=ProcessWindowStyle.Hidden};
            start.ArgumentList.Add("--ntfs-worker");start.ArgumentList.Add(name);
            _worker=await Task.Run(()=>Process.Start(start)??throw new IOException("Windows did not start the index worker."));
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await pipe.WaitForConnectionAsync(timeout.Token);
            await Task.Run(()=>{using var reader=new BinaryReader(pipe,Encoding.UTF8,true);if(reader.ReadInt32()!=1)throw new InvalidDataException("Unsupported index worker protocol.");});
        }
        catch{Dispose();throw;}
    }
    public Task<(NtfsMap Map,bool Full,bool Changed)> ReadAsync(string root,NtfsMap? previous,CancellationToken cancellation,Action<int>? progress=null)=>Task.Run(()=>
    {
        var pipe=_pipe;if(pipe is null||!pipe.IsConnected)throw new InvalidOperationException("Enable fast indexing to read NTFS metadata.");
        using var abort=cancellation.Register(()=>pipe.Dispose());
        try
        {
            using var reader=new BinaryReader(pipe,Encoding.UTF8,true);using var writer=new BinaryWriter(pipe,Encoding.UTF8,true);
            writer.Write(root);writer.Write(previous?.Serial??0);writer.Write(previous?.JournalId??0);writer.Write(previous?.Cursor??0);writer.Flush();
            if(!reader.ReadBoolean())throw new IOException(reader.ReadString());
            bool full=reader.ReadBoolean();ulong serial=reader.ReadUInt64(),rootId=reader.ReadUInt64(),journal=reader.ReadUInt64();
            var map=full?new NtfsMap(root,serial,rootId,journal,0):previous??throw new InvalidDataException("Missing incremental index state.");
            if(!full&&(map.Serial!=serial||map.JournalId!=journal||map.RootId!=rootId))throw new InvalidDataException("The index worker returned mismatched volume state.");
            var buffer=new byte[1024*1024];
            while(true)
            {
                cancellation.ThrowIfCancellationRequested();int length=reader.ReadInt32();
                if(length==0)break;if(length==-1)throw new IOException(reader.ReadString());
                if(length<8||length>1024*1024)throw new InvalidDataException("Invalid NTFS block size.");
                bool enumeration=reader.ReadBoolean();pipe.ReadExactly(buffer.AsSpan(0,length));
                map.ApplyBlock(buffer.AsSpan(0,length),enumeration);progress?.Invoke(map.RecordsRead);
            }
            map.Cursor=reader.ReadInt64();return(map,full,full||map.Changes.Count>0);
        }
        catch(Exception)when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
    },CancellationToken.None);
    public void Dispose(){_pipe?.Dispose();_pipe=null;_worker?.Dispose();_worker=null;}
}
