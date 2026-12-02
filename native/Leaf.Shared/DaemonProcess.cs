using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Leaf.Shared;

// A Native Messaging process inherits browser pipe handles. Start the detached
// owner with handle inheritance disabled so its lifetime cannot hold ports open.
public static class DaemonProcess
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]struct StartupInfo
    {
        public int Size;public string? Reserved,Desktop,Title;public int X,Y,Width,Height,CharsX,CharsY,Fill,Flags;public short Show,ReservedBytes;public IntPtr ReservedPointer,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)]struct ProcessInfo{public IntPtr Process,Thread;public uint ProcessId,ThreadId;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern bool CreateProcessW(string app,StringBuilder command,IntPtr processAttributes,IntPtr threadAttributes,bool inherit,uint flags,IntPtr environment,string directory,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    public static void Start(string executable,IEnumerable<string> arguments)
    {
        static string Quote(string value)
        {
            if(value.Contains('"'))throw new ArgumentException("A launch path cannot contain quotes.");
            return "\""+value+new string('\\',value.Length-value.TrimEnd('\\').Length)+"\"";
        }
        var command=new StringBuilder(string.Join(' ',new[]{executable}.Concat(arguments).Select(Quote)));
        var startup=new StartupInfo{Size=Marshal.SizeOf<StartupInfo>()};
        bool started=CreateProcessW(executable,command,IntPtr.Zero,IntPtr.Zero,false,0x08000000|0x01000000|0x20,IntPtr.Zero,Path.GetDirectoryName(executable)!,ref startup,out var process);
        // Some parent jobs forbid breakaway (including test runners). Handle
        // isolation is still mandatory, and independent lifetime is verified by
        // the browser-close test for the supported host configuration.
        if(!started&&Marshal.GetLastWin32Error()==5)
        {
            command=new StringBuilder(string.Join(' ',new[]{executable}.Concat(arguments).Select(Quote)));
            started=CreateProcessW(executable,command,IntPtr.Zero,IntPtr.Zero,false,0x08000000|0x20,IntPtr.Zero,Path.GetDirectoryName(executable)!,ref startup,out process);
        }
        if(!started)throw new Win32Exception(Marshal.GetLastWin32Error(),"Unable to start the library owner.");
        CloseHandle(process.Thread);CloseHandle(process.Process);
    }
}
