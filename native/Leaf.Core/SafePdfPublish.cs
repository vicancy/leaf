using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Leaf.Core;

// Windows has no conditional ReplaceFile(target, expectedFileId). Keep the
// verified source under an exclusive DELETE-capable handle, rename that exact
// object to a recovery name, then publish with a no-overwrite rename. A competing
// creator can block publication but can never have its file silently replaced.
internal static class SafePdfPublish
{
    [StructLayout(LayoutKind.Sequential)] struct FileId {public ulong Volume,Low,High;}
    [StructLayout(LayoutKind.Sequential)] struct FileInformation {public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out FileId info,uint size);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle file,out FileInformation info);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,IntPtr info,uint size);
    internal static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    internal static void Rename(SafeFileHandle handle,string destination)
    {
        byte[] name=Encoding.Unicode.GetBytes(Path.GetFullPath(destination));int length=20+name.Length+2;IntPtr buffer=Marshal.AllocHGlobal(length);
        try{Marshal.Copy(new byte[length],0,buffer,length);Marshal.WriteInt32(buffer,16,name.Length);Marshal.Copy(name,0,buffer+20,name.Length);if(!SetFileInformationByHandle(handle,3,buffer,(uint)length))throw new IOException("The verified PDF could not be reserved for publication.",new Win32Exception(Marshal.GetLastWin32Error()));}
        finally{Marshal.FreeHGlobal(buffer);}
    }
    internal static FileStream OpenCleanupRename(CleanupFile file)
    {
        var current=LibraryCleanup.Inspect(file.Book);
        if(current.Identity!=file.Identity||current.Size!=file.Size||current.Modified!=file.Modified)throw new IOException("The retained copy changed. Compare files again.");
        var handle=CreateFileW(file.Book.Path,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        try
        {
            if(handle.IsInvalid)throw new IOException("The retained PDF is open or cannot be renamed.",new Win32Exception(Marshal.GetLastWin32Error()));
            if(!GetFileInformationByHandleEx(handle,18,out var id,24)||$"{id.Volume:x16}:{id.Low:x16}{id.High:x16}"!=file.Identity)
                throw new IOException("The retained copy changed. Compare files again.");
            return new FileStream(handle,FileAccess.Read,128*1024,false);
        }
        catch{handle.Dispose();throw;}
    }
    public static void Publish(string target,string stage,string backup,string expectedId,string expectedHash,Action<string>? checkpoint=null)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        if((File.GetAttributes(target)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)throw new PdfWritebackBlockedException("ReadOnly");
        using var handle=CreateFileW(target,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if(handle.IsInvalid)throw new IOException("The PDF is busy in another application.",new Win32Exception(Marshal.GetLastWin32Error()));
        if(!GetFileInformationByHandleEx(handle,18,out var id,24)||!GetFileInformationByHandle(handle,out var information))throw new PdfWritebackBlockedException("NoStableFileIdentity");
        if($"{id.Volume:x16}:{id.Low:x16}{id.High:x16}"!=expectedId)throw new PdfWritebackBlockedException("SourceChanged");
        if(information.Links!=1)throw new PdfWritebackBlockedException("MultipleHardLinks");
        using(var input=new FileStream(handle,FileAccess.Read,4096,false))
        {
            if(Convert.ToHexString(SHA256.HashData(input))!=expectedHash)throw new PdfWritebackBlockedException("SourceChanged");
            checkpoint?.Invoke("verified");Rename(handle,backup);checkpoint?.Invoke("reserved");
            // Failure retains both the exact source and generated result. Recovery
            // only fills an absent path, never overwrites a competing file.
            File.Move(stage,target,false);checkpoint?.Invoke("published");
        }
    }
    public static void RemoveGenerated(string path,string expectedHash)
    {
        if(!File.Exists(path))return;
        using var handle=CreateFileW(path,0x80010000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);if(handle.IsInvalid)return;
        using var stream=new FileStream(handle,FileAccess.Read,4096,false);
        if(Convert.ToHexString(SHA256.HashData(stream))!=expectedHash)return;
        IntPtr disposition=Marshal.AllocHGlobal(4);
        try{Marshal.WriteInt32(disposition,1);SetFileInformationByHandle(handle,4,disposition,4);}finally{Marshal.FreeHGlobal(disposition);}
    }
}
public sealed class PdfWritebackBlockedException(string reason):IOException(reason){public string Reason {get;}=reason;}
