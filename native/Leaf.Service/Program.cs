using Leaf.Core;

if(args is ["--ntfs-worker",var pipe]){NtfsWorker.Run(pipe);return 0;}
string? data=null,root=null,app=null,restore=null,developmentId=null,storeId=null,hostName=null,command=null;int idle=30;
try
{
    if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Leaf requires Windows.");
    if(args.Length>0&&args[0].StartsWith("chrome-extension://",StringComparison.Ordinal)){await NativeHostRegistration.Relay(args[0]);return 0;}
    if(args is ["--unregister-native"]){NativeHostRegistration.Unregister(Environment.ProcessPath!);return 0;}
    for(int i=0;i<args.Length;i++)
    {
        if(i+1>=args.Length)throw new ArgumentException("Missing service option value.");
        switch(args[i])
        {
            case "--data-dir":data=Path.GetFullPath(args[++i]);break;
            case "--scan-root":root=Path.GetFullPath(args[++i]);break;
            case "--app-executable":app=Path.GetFullPath(args[++i]);break;
            case "--idle-seconds":idle=Math.Clamp(int.Parse(args[++i]),1,600);break;
            case "--restore":restore=Path.GetFullPath(args[++i]);break;
            case "--development-extension-id":developmentId=args[++i];break;
            case "--store-extension-id":storeId=args[++i];break;
            case "--host-name":hostName=args[++i];break;
            case "--command":command=args[++i];break;
            default:throw new ArgumentException("Unknown service option.");
        }
    }
    if(data is null)throw new ArgumentException("A library directory is required.");
    if(command is not(null or "pause" or "resume" or "stop" or "status" or "backup" or "restore" or "register-native"))throw new ArgumentException("Unknown library command.");
    if(command=="restore"&&restore is null)throw new ArgumentException("Provide --restore <backup.db>.");
    if(restore is not null&&command is not(null or "restore"))throw new ArgumentException("Restore cannot be combined with another library command.");
    if(restore is not null){LibraryStore.Restore(data,restore);return 0;}
    if(command is "pause" or "resume" or "stop" or "status" or "backup")
    {
        var manifest=LibraryStore.Preflight(data)??throw new InvalidDataException("No registered library exists at this directory.");
        if(command=="pause")File.WriteAllText(Path.Combine(data,"writes.paused"),"Paused from the Leaf recovery command.");
        if(command=="resume")File.Delete(Path.Combine(data,"writes.paused"));
        if(command=="stop")
        {
            bool Locked(){try{using var ownership=new FileStream(Path.Combine(data,"app.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);return false;}catch(IOException){return true;}}
            var request=Path.Combine(data,"stop.request");
            if(Locked())
            {
                File.WriteAllText(request,"Drain the current owner.");var deadline=DateTime.UtcNow.AddSeconds(30);
                while(Locked()){if(DateTime.UtcNow>=deadline)throw new IOException("The library is still draining accepted work. It has not been terminated.");await Task.Delay(100);}
            }
            File.Delete(request);
        }
        if(command=="backup")Console.WriteLine(LibraryStore.Backup(Path.Combine(data,manifest.Store)));
        else Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{manifest.LibraryId,manifest.Schema,manifest.Profile,paused=File.Exists(Path.Combine(data,"writes.paused")),command}));
        return 0;
    }
    if(app is null||!File.Exists(app))throw new ArgumentException("A supported App executable is required.");
    if(command=="register-native"){Console.WriteLine(NativeHostRegistration.Register(Environment.ProcessPath!,data,app,root,developmentId,storeId,hostName));return 0;}
    await using var daemon=new LibraryDaemon(new(data,root,null),app,TimeSpan.FromSeconds(idle));
    await daemon.Run();return 0;
}
catch(Exception e)
{
    Console.Error.WriteLine(e.Message);
    if(data is not null)try{Directory.CreateDirectory(data);File.AppendAllText(Path.Combine(data,"daemon.log"),DateTimeOffset.UtcNow+" "+e+Environment.NewLine);}catch{}
    return 1;
}
