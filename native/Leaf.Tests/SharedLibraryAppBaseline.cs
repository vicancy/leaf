using System.Diagnostics;
using System.Text.Json;

internal static class SharedLibraryAppBaseline
{
    public static async Task Run()
    {
        var executable=Environment.GetEnvironmentVariable("LEAF_BASELINE_APP")??Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.App","bin","Debug","net10.0-windows10.0.19041.0","win-x64","Leaf.exe");
        if(!File.Exists(executable))throw new FileNotFoundException("Build the Debug App before measuring startup.",executable);
        var fixture=new SharedLibraryFixtures("app-baseline");fixture.Create();
        using(var catalog=new Leaf.Core.Catalog(fixture.CurrentDatabase))
        {
            var files=new List<FileInfo>();for(int i=0;i<1000;i++){string path=Path.Combine(fixture.PdfRoot,$"book-{i:0000}.pdf");File.Copy(Path.Combine(fixture.PdfRoot,"reading.pdf"),path);files.Add(new(path));}
            catalog.Discover(files);
        }
        fixture.AssertIsolated(fixture.CurrentDatabase);
        string profile=Environment.GetEnvironmentVariable("LEAF_BASELINE_PROFILE")??"AppOnly";bool shared=profile is "Bookmarks" or "Library" or "NotesWriteback";
        if(shared){await using(var host=new Leaf.Core.LegacyLibraryHost(new(fixture.Root,fixture.PdfRoot,null),_=>{})){}Leaf.Core.BookmarkMigration.Prepare(fixture.Root);Leaf.Core.BookmarkMigration.Activate(fixture.Root);}
        if(profile is "Library" or "NotesWriteback"){Leaf.Core.LibraryMigration.Prepare(fixture.Root);Leaf.Core.LibraryMigration.Activate(fixture.Root);}
        if(profile=="NotesWriteback"){Leaf.Core.NotesMigration.Prepare(fixture.Root);Leaf.Core.NotesMigration.Activate(fixture.Root);Leaf.Core.NotesMigration.EnableWriteback(fixture.Root);}
        var results=new List<object>();
        for(int i=0;i<6;i++)
        {
            var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=SharedLibraryFixtures.Repository};
            foreach(var arg in new[]{"--dev","--data-dir",fixture.Root,"--scan-root",fixture.PdfRoot})start.ArgumentList.Add(arg);
            if(i>=3)start.ArgumentList.Add(Path.Combine(fixture.PdfRoot,"long-document.pdf"));
            start.Environment["LEAF_PERFORMANCE_PROBE"]="1";
            using var process=Process.Start(start)!;var watch=Stopwatch.StartNew();
            string expected=i<3?"library-presented":"pdf-presented";string trace=Path.Combine(fixture.Root,"performance.jsonl");
            var events=new List<JsonElement>();
            try
            {
                while(watch.Elapsed<TimeSpan.FromSeconds(35))
                {
                    if(process.HasExited)throw new InvalidOperationException("Measured App exited before first content.");
                    if(File.Exists(trace))
                    {
                        // Writer appends complete lines; tolerate a concurrently unfinished last line.
                        using var stream=new FileStream(trace,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);using var reader=new StreamReader(stream);
                        events=[];while(await reader.ReadLineAsync() is { } line){try{var value=JsonDocument.Parse(line).RootElement.Clone();if(value.GetProperty("pid").GetInt32()==process.Id)events.Add(value);}catch(JsonException){}}
                        if(events.Any(e=>e.GetProperty("stage").GetString()==expected))break;
                    }
                    await Task.Delay(100);
                }
                if(!events.Any(e=>e.GetProperty("stage").GetString()==expected))throw new TimeoutException("Missing "+expected+"; see "+trace);
                results.Add(new{sample=i,mode=i==0?"fresh WebView profile, warm OS cache":i<3?"warm library":"warm direct PDF",events});
            }
            finally
            {
                if(!process.HasExited){process.CloseMainWindow();using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));await process.WaitForExitAsync(stop.Token);}
            }
        }
        fixture.Write("app-baseline.json",new{profile,configuration="Debug --dev, 1005 isolated rows, fixed scan root, NTFS worker not enabled; double requestAnimationFrame after library rows/first rendered page ready; 6 separate App processes",limitations="No OS-cache eviction; first PDF uses an already warm WebView profile. App working set excludes WebView; totalPrivateBytes includes the environment's child processes. No visual verification or UI automation.",samples=results});
        Console.WriteLine("App baseline: "+Path.Combine(fixture.Root,"app-baseline.json"));
    }
}
