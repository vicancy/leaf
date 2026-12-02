using System.Runtime.InteropServices;

namespace Leaf.Core;

// Use the Windows Shell undo operation, with a sink that refuses permanent deletion.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class RecycleBin
{
    public static void Move(string path)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("The Windows Recycle Bin is required.");
        Exception? error=null;
        var thread=new Thread(()=>
        {
            try{MoveOnSta(path);}catch(Exception e){error=e;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    static void MoveOnSta(string path)
    {
        var operation=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"))!)!;
        IShellItem? item=null;
        try
        {
            var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item));
            // Silent, no confirmation/error UI, recycle, stop on error, Explorer undo record.
            operation.SetOperationFlags(0x4|0x10|0x400|0x80000|0x100000|0x20000000);
            var sink=new RecycleSink();operation.DeleteItem(item,sink);operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            if(aborted||!sink.Recycled)throw new IOException("Windows could not recycle this file. It was not approved for permanent deletion.");
        }
        finally
        {
            if(item is not null)Marshal.FinalReleaseComObject(item);
            Marshal.FinalReleaseComObject(operation);
        }
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]
    static extern int SHCreateItemFromParsingName(string path,IntPtr binding,ref Guid iid,out IShellItem item);

    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr binding,ref Guid handler,ref Guid iid,out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind,out IntPtr name);
        void GetAttributes(uint mask,out uint attributes);
        void Compare(IShellItem other,uint hint,out int order);
    }

    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IFileOperationProgressSink sink,out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)]string message);
        void SetProgressDialog([MarshalAs(UnmanagedType.Interface)]object dialog);
        void SetProperties([MarshalAs(UnmanagedType.Interface)]object properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem([MarshalAs(UnmanagedType.Interface)]object item);
        void ApplyPropertiesToItems([MarshalAs(UnmanagedType.Interface)]object items);
        void RenameItem([MarshalAs(UnmanagedType.Interface)]object item,[MarshalAs(UnmanagedType.LPWStr)]string name,IFileOperationProgressSink sink);
        void RenameItems([MarshalAs(UnmanagedType.Interface)]object items,[MarshalAs(UnmanagedType.LPWStr)]string name);
        void MoveItem([MarshalAs(UnmanagedType.Interface)]object item,[MarshalAs(UnmanagedType.Interface)]object destination,[MarshalAs(UnmanagedType.LPWStr)]string name,IFileOperationProgressSink sink);
        void MoveItems([MarshalAs(UnmanagedType.Interface)]object items,[MarshalAs(UnmanagedType.Interface)]object destination);
        void CopyItem([MarshalAs(UnmanagedType.Interface)]object item,[MarshalAs(UnmanagedType.Interface)]object destination,[MarshalAs(UnmanagedType.LPWStr)]string name,IFileOperationProgressSink sink);
        void CopyItems([MarshalAs(UnmanagedType.Interface)]object items,[MarshalAs(UnmanagedType.Interface)]object destination);
        void DeleteItem(IShellItem item,IFileOperationProgressSink sink);
        void DeleteItems([MarshalAs(UnmanagedType.Interface)]object items);
        void NewItem([MarshalAs(UnmanagedType.Interface)]object destination,uint attributes,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,IFileOperationProgressSink sink);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }

    [ComVisible(true),Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig]int StartOperations();
        [PreserveSig]int FinishOperations(int result);
        [PreserveSig]int PreRenameItem(uint flags,IntPtr item,[MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int PostRenameItem(uint flags,IntPtr item,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IntPtr created);
        [PreserveSig]int PreMoveItem(uint flags,IntPtr item,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int PostMoveItem(uint flags,IntPtr item,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IntPtr created);
        [PreserveSig]int PreCopyItem(uint flags,IntPtr item,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int PostCopyItem(uint flags,IntPtr item,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name,int result,IntPtr created);
        [PreserveSig]int PreDeleteItem(uint flags,IntPtr item);
        [PreserveSig]int PostDeleteItem(uint flags,IntPtr item,int result,IntPtr created);
        [PreserveSig]int PreNewItem(uint flags,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name);
        [PreserveSig]int PostNewItem(uint flags,IntPtr destination,[MarshalAs(UnmanagedType.LPWStr)]string name,[MarshalAs(UnmanagedType.LPWStr)]string template,uint attributes,int result,IntPtr created);
        [PreserveSig]int UpdateProgress(uint total,uint completed);
        [PreserveSig]int ResetTimer();
        [PreserveSig]int PauseTimer();
        [PreserveSig]int ResumeTimer();
    }

    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleSink:IFileOperationProgressSink
    {
        public bool Recycled {get;private set;}
        public int PreDeleteItem(uint flags,IntPtr item)=>(flags&0x80)!=0?0:unchecked((int)0x800704C7);
        public int PostDeleteItem(uint flags,IntPtr item,int result,IntPtr created){Recycled=result>=0&&created!=IntPtr.Zero;return 0;}
        public int StartOperations()=>0;
        public int FinishOperations(int result)=>0;
        public int PreRenameItem(uint flags,IntPtr item,string name)=>0;
        public int PostRenameItem(uint flags,IntPtr item,string name,int result,IntPtr created)=>0;
        public int PreMoveItem(uint flags,IntPtr item,IntPtr destination,string name)=>0;
        public int PostMoveItem(uint flags,IntPtr item,IntPtr destination,string name,int result,IntPtr created)=>0;
        public int PreCopyItem(uint flags,IntPtr item,IntPtr destination,string name)=>0;
        public int PostCopyItem(uint flags,IntPtr item,IntPtr destination,string name,int result,IntPtr created)=>0;
        public int PreNewItem(uint flags,IntPtr destination,string name)=>0;
        public int PostNewItem(uint flags,IntPtr destination,string name,string template,uint attributes,int result,IntPtr created)=>0;
        public int UpdateProgress(uint total,uint completed)=>0;
        public int ResetTimer()=>0;
        public int PauseTimer()=>0;
        public int ResumeTimer()=>0;
    }
}
