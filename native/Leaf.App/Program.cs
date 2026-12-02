using Microsoft.UI.Xaml;

namespace Leaf.App;
internal static class Program
{
    static string? _logDirectory;
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    internal static extern int MessageBoxW(IntPtr window,string text,string title,uint type);
    [STAThread]
    static void Main(string[] args)
    {
        if(args is ["--ntfs-worker",var pipe])
        {try{Leaf.Core.NtfsWorker.Run(pipe);}catch(Exception error){Log("NTFS worker: "+error.Message);}return;}
        try{_logDirectory=Leaf.Core.LaunchOptions.Parse(args).DataDirectory;}catch(ArgumentException){}
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Log(e.ExceptionObject.ToString()??"Unknown error");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(init=>{
            var queue=Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(queue));
            _=new LeafApplication(args);
        });
    }
    internal static void Log(string message)
    {
        try{var folder=_logDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Leaf","Native");Directory.CreateDirectory(folder);File.AppendAllText(Path.Combine(folder,"error.log"),DateTimeOffset.Now+" "+message+Environment.NewLine);}catch{}
    }
}
public sealed partial class LeafApplication:Application
{
    readonly string[] _args;
    public LeafApplication(string[] args){_args=args;UnhandledException+=(_,error)=>Program.Log(error.Exception.ToString());try{InitializeComponent();}catch(Exception error){Program.Log(error.ToString());throw;}}
    Window? _window;
    protected override void OnLaunched(LaunchActivatedEventArgs e)
    {
        UnhandledException+=(_,error)=>Program.Log(error.Exception.ToString());
        try{
        _window=new WebShellWindow(_args);_window.Activate();
        }catch(Exception error){Program.Log(error.ToString());Program.MessageBoxW(IntPtr.Zero,error is IOException?"Leaf may already be open, or its library folder is unavailable. Close the existing window and try again.":"Unable to start Leaf: "+error.Message,"Leaf",0x10);Exit();}
    }
}
