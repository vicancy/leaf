using Leaf.Shared;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Leaf.Core;

public sealed record NativeBinding(string HostName,string Directory,string LibraryId,string AppExecutable,string? ScanRoot,string[] Origins,string Profile,string Version);

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class NativeHostRegistration
{
    static readonly string[] Browsers=[@"Software\Google\Chrome\NativeMessagingHosts\",@"Software\Microsoft\Edge\NativeMessagingHosts\"];
    static string BindingKey(string executable)=>@"Software\Leaf\NativeMessaging\"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(DaemonWire.DirectoryKey(executable))))[..24];
    public static NativeBinding Read(string executable)
    {
        using var key=Registry.CurrentUser.OpenSubKey(BindingKey(executable));
        var binding=JsonSerializer.Deserialize<NativeBinding>(key?.GetValue("Binding") as string??throw new InvalidOperationException("This Native host is not registered."))!;
        var manifest=LibraryStore.Preflight(binding.Directory)??throw new InvalidDataException("The registered library has no manifest.");
        if(binding.LibraryId!=manifest.LibraryId||binding.Profile!=manifest.Profile||binding.Version!=DaemonWire.Version)throw new InvalidDataException("The Native host binding requires recovery or an update.");
        return binding;
    }
    public static string Register(string executable,string directory,string app,string? scanRoot,string? developmentId,string? storeId,string? hostName=null)
    {
        var ids=new[]{developmentId,storeId}.Where(id=>id is not null).Cast<string>().Distinct().ToArray();
        if(ids.Length==0)throw new ArgumentException("Provide an explicit development or store extension ID.");
        var origins=ids.Select(id=>"chrome-extension://"+id+"/").ToArray();foreach(var origin in origins)NativeRelay.RequireOrigin(origin,origins);
        var manifest=LibraryStore.Preflight(directory)??throw new InvalidOperationException("Open this library with the compatible App before registering it.");
        hostName??="com.leaf.reader";
        if(!System.Text.RegularExpressions.Regex.IsMatch(hostName,@"^com\.leaf\.[a-z0-9_]+(\.[a-z0-9_]+)*$"))throw new ArgumentException("Invalid Leaf Native host name.");
        var binding=new NativeBinding(hostName,Path.GetFullPath(directory),manifest.LibraryId,Path.GetFullPath(app),scanRoot,origins,manifest.Profile,DaemonWire.Version);
        string output=Path.Combine(directory,"native-host");Directory.CreateDirectory(output);string path=Path.Combine(output,hostName+".json");
        File.WriteAllText(path,JsonSerializer.Serialize(new{name=hostName,description="Leaf shared library",path=Path.GetFullPath(executable),type="stdio",allowed_origins=origins}));
        using(var key=Registry.CurrentUser.CreateSubKey(BindingKey(executable)))key.SetValue("Binding",JsonSerializer.Serialize(binding));
        foreach(var browser in Browsers)using(var key=Registry.CurrentUser.CreateSubKey(browser+hostName))key.SetValue("",path);
        File.WriteAllText(Path.Combine(output,"registration.json"),JsonSerializer.Serialize(new{binding,developmentId,storeId,storeEnabled=storeId is not null}));return path;
    }
    public static void Unregister(string executable)
    {
        using var key=Registry.CurrentUser.OpenSubKey(BindingKey(executable));if(key?.GetValue("Binding") is not string json)return;
        var binding=JsonSerializer.Deserialize<NativeBinding>(json)!;
        string expected=Path.Combine(binding.Directory,"native-host",binding.HostName+".json");
        foreach(var browser in Browsers)
        {
            using var registered=Registry.CurrentUser.OpenSubKey(browser+binding.HostName);
            if(registered?.GetValue("") is string path&&DaemonWire.SamePath(path,expected))Registry.CurrentUser.DeleteSubKey(browser+binding.HostName,false);
        }
        key.Dispose();Registry.CurrentUser.DeleteSubKey(BindingKey(executable),false);
    }
    public static async Task Relay(string origin)
    {
        var binding=Read(Environment.ProcessPath!);NativeRelay.RequireOrigin(origin,binding.Origins);
        // Ensure the configured owner is available without acquiring an App lease.
        await using(var connection=await DaemonClient.Connect(binding.Directory,Environment.ProcessPath!,binding.AppExecutable,binding.ScanRoot)){}
        await NativeRelay.RunAsync(Console.OpenStandardInput(),Console.OpenStandardOutput(),DaemonWire.PipeName(binding.Directory),origin,binding.Origins,boundHello:new(binding.Directory,binding.LibraryId,Wire.ProtocolMajor,LibraryStore.Preflight(binding.Directory)!.Schema,DaemonWire.Version,binding.Profile,binding.ScanRoot));
    }
}
