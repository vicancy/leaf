using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Leaf.Core;

// The worker only opens volume metadata for reading. It never creates or changes a USN journal.
public sealed class NtfsVolume:IDisposable
{
    readonly SafeFileHandle _volume;
    public string Root {get;}
    public ulong Serial {get;}
    public ulong RootId {get;}
    public ulong JournalId {get;private set;}
    public long FirstUsn {get;private set;}
    public long NextUsn {get;private set;}
    public NtfsVolume(string root)
    {
        if(root.Length!=3||!char.IsAsciiLetter(root[0])||root[1]!=':'||root[2]!='\\')throw new ArgumentException("Choose a local NTFS drive.");
        Root=char.ToUpperInvariant(root[0])+":\\";
        if(!new DriveInfo(Root).DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))throw new NotSupportedException($"{Root} does not use NTFS. Folder traversal is disabled.");
        _volume=CreateFileW(@"\\.\"+Root[..2],0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(_volume.IsInvalid){_volume.Dispose();throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows permission is required to read NTFS metadata.");}
        try
        {
            using var directory=CreateFileW(Root,0x80,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
            if(directory.IsInvalid||!GetFileInformationByHandleEx(directory,18,out var id,24))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(id.High!=0)throw new NotSupportedException("This volume uses unsupported file identifiers.");
            Serial=id.Volume;RootId=id.Low;RefreshJournal();
        }
        catch{_volume.Dispose();throw;}
    }
    public void RefreshJournal()
    {
        var data=new byte[128];if(!DeviceIoControl(_volume,0x900f4,null,0,data,data.Length,out int length,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error(),"The NTFS change journal is unavailable. No directory traversal will be used.");
        if(length<56)throw new InvalidDataException("Incomplete NTFS journal information.");
        JournalId=BinaryPrimitives.ReadUInt64LittleEndian(data);FirstUsn=Math.Max(BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8)),BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(24)));NextUsn=BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(16));
    }
    public static bool NeedsFullIndex(ulong serial,ulong journal,long cursor,ulong actualSerial,ulong actualJournal,long first,long next)=>serial!=actualSerial||journal!=actualJournal||cursor<first||cursor>next;
    public long Read(bool full,long start,Action<byte[],int,bool> block)
    {
        var output=new byte[1024*1024];
        if(full)
        {
            var input=new byte[24];BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(16),long.MaxValue);
            while(true)
            {
                if(!DeviceIoControl(_volume,0x900b3,input,input.Length,output,output.Length,out int count,IntPtr.Zero))
                {int error=Marshal.GetLastWin32Error();if(error==38)break;throw new Win32Exception(error);}
                if(count<8)throw new InvalidDataException("Incomplete MFT response.");
                var next=BinaryPrimitives.ReadUInt64LittleEndian(output);if(next<=BinaryPrimitives.ReadUInt64LittleEndian(input))throw new InvalidDataException("MFT enumeration did not advance.");
                block(output,count,true);BinaryPrimitives.WriteUInt64LittleEndian(input,next);
            }
            // Replay from the pre-enumeration cursor so changes during the MFT read cannot be lost.
            return Read(false,start,block);
        }
        var request=new byte[40];BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8),uint.MaxValue);BinaryPrimitives.WriteUInt64LittleEndian(request.AsSpan(32),JournalId);
        var expectedJournal=JournalId;RefreshJournal();if(JournalId!=expectedJournal||start<FirstUsn)throw new InvalidDataException("The NTFS journal changed during indexing. Refresh the index.");
        long cursor=start,target=NextUsn;
        while(cursor<target)
        {
            BinaryPrimitives.WriteInt64LittleEndian(request,cursor);
            if(!DeviceIoControl(_volume,0x900bb,request,request.Length,output,output.Length,out int count,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(count<8)throw new InvalidDataException("Incomplete USN response.");
            long next=BinaryPrimitives.ReadInt64LittleEndian(output);if(next<=cursor)throw new InvalidDataException("USN reading did not advance.");
            block(output,count,false);cursor=next;
        }
        return cursor;
    }
    public void Dispose()=>_volume.Dispose();
    [StructLayout(LayoutKind.Sequential)]struct FileId{public ulong Volume,Low,High;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out FileId info,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[]? input,int inputSize,[Out]byte[] output,int outputSize,out int returned,IntPtr overlapped);
}
