using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

if (args is ["--version"])
{
    Console.WriteLine($"Leaf {Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion}");
    return 0;
}

if (args is ["--help"] or ["-h"])
{
    Console.WriteLine("""
        Leaf — PDF library and reader for Windows x64

        leaf                         Open your library
        leaf "C:\Books\book.pdf"      Open a PDF directly
        leaf --version               Show the installed version
        leaf --data-dir <directory>  Use a separate library
        leaf --scan-root <directory> Limit discovery to this folder for this run
        leaf --library status --data-dir <directory>
        leaf --library pause|resume|stop|backup --data-dir <directory>
        leaf --library prepare-bookmarks|activate-bookmarks --data-dir <directory>
        leaf --library prepare-library|activate-library --data-dir <directory>
        leaf --library prepare-notes|activate-notes|enable-writeback --data-dir <directory>
        leaf --library upgrade-notes --data-dir <directory>
        leaf --library restore --data-dir <directory> --restore <backup.db>
        leaf --library register-native --data-dir <directory> --development-extension-id <id>
        leaf --library unregister-native

        Settings, shelves, tags and reading progress are stored in
        %LOCALAPPDATA%\Leaf\Native. Updates and uninstall leave them intact.
        """);
    return 0;
}

if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64)
{
    Console.Error.WriteLine("Leaf requires Windows 10/11 x64.");
    return 1;
}

try
{
    var appDirectory = Path.Combine(AppContext.BaseDirectory, "app");
    var executable = Path.Combine(appDirectory, "Leaf.exe");
    if (!File.Exists(executable))
    {
        Console.Error.WriteLine("The Leaf application is missing. Reinstall the Leaf.Reader tool package.");
        return 1;
    }

    var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = appDirectory };
    if(args.Length>=2&&args[0]=="--library")
    {
        var service=Path.Combine(appDirectory,"daemon","Leaf.Service.exe");
        if(!File.Exists(service))throw new IOException("The library service is missing. Reinstall the Leaf.Reader package.");
        var maintenance=new ProcessStartInfo(service){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.CurrentDirectory};
        if(args[1]=="unregister-native")
        {
            if(args.Length!=2)throw new ArgumentException("Unregister uses this installation's Native host binding.");maintenance.ArgumentList.Add("--unregister-native");
        }
        else
        {
            foreach(var value in new[]{"--command",args[1],"--app-executable",executable})maintenance.ArgumentList.Add(value);
            foreach(var value in args.Skip(2))maintenance.ArgumentList.Add(value);
        }
        using var operation=Process.Start(maintenance)??throw new IOException("Unable to start library maintenance.");
        var output=operation.StandardOutput.ReadToEndAsync();var errors=operation.StandardError.ReadToEndAsync();await operation.WaitForExitAsync();Console.Out.Write(await output);Console.Error.Write(await errors);return operation.ExitCode;
    }
    var options=Leaf.Core.LaunchOptions.Parse(args);
    if(options.DataDirectory is { } data){start.ArgumentList.Add("--data-dir");start.ArgumentList.Add(data);}
    if(options.ScanRoot is { } root){start.ArgumentList.Add("--scan-root");start.ArgumentList.Add(root);}
    if(options.Development)start.ArgumentList.Add("--dev");
    if(options.PdfPath is { } pdf)start.ArgumentList.Add(pdf);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start Leaf.");
    return 0;
}
catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or ArgumentException or InvalidOperationException or NotSupportedException)
{
    Console.Error.WriteLine($"Unable to open Leaf: {error.Message}");
    return 1;
}
