using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Text.Json;

internal static class SharedLibraryDaemonBaseline
{
    public static async Task Resources()
    {
        var fixture=new SharedLibraryFixtures("daemon-resources");fixture.Create();var samples=new List<object>();int? pid=null;
        var service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        for(int i=0;i<25;i++)
        {
            await using(var client=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
            {
                if(pid is not null&&pid!=client.Welcome.ProcessId)throw new Exception("Owner unexpectedly restarted.");pid=client.Welcome.ProcessId;
                var book=(JsonElement)(await client.Call("file.open",new{path=Path.Combine(fixture.PdfRoot,"long-document.pdf")}))!;
                var opened=(JsonElement)(await client.Call("pdf.open",new{id=book.GetProperty("id").GetString()}))!;string session=opened.GetProperty("session").GetString()!;
                for(int page=1;page<=6;page++)await client.Call("pdf.render",new{session,page,width=1200});
                var status=(JsonElement)(await client.Call("daemon.status"))!;
                using var process=Process.GetProcessById(pid.Value);process.Refresh();samples.Add(new{cycle=i,pid,privateBytes=process.PrivateMemorySize64,handles=process.HandleCount,status});
                if(i==24){await client.Call("daemon.stop");await process.WaitForExitAsync();}
            }
            await Task.Delay(75);
        }
        File.WriteAllText(Path.Combine(fixture.Root,"writes.paused"),"Isolated restart verification");
        await using(var recovery=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot))
        {
            var status=(JsonElement)(await recovery.Call("daemon.status"))!;
            if(!status.GetProperty("paused").GetBoolean()||status.GetProperty("indexRunning").GetBoolean())throw new Exception("Paused owner resumed indexing on startup.");
            string newPdf=Path.Combine(fixture.PdfRoot,"paused-only.pdf");File.Copy(Path.Combine(fixture.PdfRoot,"reading.pdf"),newPdf);
            var bootstrap=(JsonElement)(await recovery.Call("library.init",new{development=true,pdfPath=newPdf}))!;
            if(bootstrap.GetProperty("initialBook").ValueKind!=JsonValueKind.Null||bootstrap.GetProperty("library").GetProperty("books").GetArrayLength()==0)throw new Exception("Paused bootstrap must read the library without importing a new file.");
            var opened=(JsonElement)(await recovery.Call("pdf.open",new{id="legacy-reading"}))!;string session=opened.GetProperty("session").GetString()!;
            if((await recovery.Call("pdf.render",new{session,page=1,width=400})) is not byte[]{Length:>54})throw new Exception("Paused PDF rendering failed.");
            using(var exported=new PdfDocument((byte[])(await recovery.Call("pdf.export",new{session,marks=Array.Empty<WebMark>()}))!))if(exported.PageCount==0)throw new Exception("Paused PDF export failed.");
            await recovery.Call("bookmarks.read",new{id="legacy-reading"});
            bool rejected=false;try{await recovery.Call("bookmarks.write",new{id="legacy-reading",bookmarks=Array.Empty<PageBookmark>()});}catch(ProtocolException e)when(e.Code==ErrorCode.ReadOnly){rejected=true;}
            if(!rejected)throw new Exception("Paused restart accepted a write.");
            await recovery.Call("daemon.resume");await recovery.Call("bookmarks.write",new{id="legacy-reading",bookmarks=new[]{new PageBookmark(1,"Resumed","保留当前库")}});
            using var process=Process.GetProcessById(recovery.Welcome.ProcessId);await recovery.Call("daemon.stop");await process.WaitForExitAsync();
        }
        using(var catalog=new Catalog(fixture.CurrentDatabase))
        {
            if(catalog.ReadBookmarks("legacy-reading").Single().Note!="保留当前库")throw new Exception("Resumed write was not preserved.");
            if(catalog.FindPath(Path.Combine(fixture.PdfRoot,"paused-only.pdf")) is not null)throw new Exception("Paused bootstrap imported a file.");
        }
        fixture.Write("resources.json",new{scope="25 App-client disconnect/reconnect cycles, same owner, six 1200px pages per cycle, no forced GC; steady-state observation, not a long-term leak proof",pausedRestartPassed=true,samples});Console.WriteLine("Resource lifetime evidence: "+Path.Combine(fixture.Root,"resources.json"));
    }
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("daemon-baseline");fixture.Create();string large=fixture.CreateLargePdf();
        string longId,largeId;
        using(var catalog=new Catalog(fixture.CurrentDatabase))
        {
            var files=new List<FileInfo>();for(int i=0;i<1000;i++){string path=Path.Combine(fixture.PdfRoot,$"book-{i:0000}.pdf");File.Copy(Path.Combine(fixture.PdfRoot,"reading.pdf"),path);files.Add(new(path));}
            files.Add(new(large));files.Add(new(Path.Combine(fixture.PdfRoot,"long-document.pdf")));catalog.Discover(files);
            longId=catalog.FindPath(Path.Combine(fixture.PdfRoot,"long-document.pdf"))!.Id;largeId=catalog.FindPath(large)!.Id;
        }
        var service=Path.Combine(SharedLibraryFixtures.Repository,"native","Leaf.Service","bin","Debug","net10.0","Leaf.Service.exe");
        await using var client=await DaemonClient.Connect(fixture.Root,service,Environment.ProcessPath!,fixture.PdfRoot);
        using(var serviceProcess=Process.GetProcessById(client.Welcome.ProcessId))Console.WriteLine($"Service priority {serviceProcess.PriorityClass}; client priority {Process.GetCurrentProcess().PriorityClass}");
        var metrics=new Dictionary<string,object>();
        async Task Measure(string name,Func<Task> action,int count=40)
        {
            await action();var samples=new List<double>();var server=new List<double>();for(int i=0;i<count;i++){var clock=Stopwatch.StartNew();await action();samples.Add(clock.Elapsed.TotalMilliseconds);server.Add(client.LastServerMilliseconds);}
            var sorted=samples.Order().ToArray();var result=new{samplesMs=samples,serverSamplesMs=server,medianMs=sorted[sorted.Length/2],p95Ms=sorted[(int)Math.Ceiling(sorted.Length*.95)-1]};metrics[name]=result;Console.WriteLine($"{name}: median {result.medianMs:F2} ms, p95 {result.p95Ms:F2} ms; last operation server median {server.Order().ElementAt(count/2):F2} ms");
        }
        async Task<string> Open(string id)=>((JsonElement)(await client.Call("pdf.open",new{id}))!).GetProperty("session").GetString()!;
        await Measure("libraryPage200",()=>client.Call("library.search",new{}));
        await Measure("pdfOpenAndFirstRender800",async()=>{var session=await Open(longId);await client.Call("pdf.render",new{session,page=1,width=800});},20);
        var current=await Open(longId);int page=0;
        await Measure("pageRender800",()=>client.Call("pdf.render",new{session=current,page=page++%160+1,width=800}));
        foreach(int count in new[]{1,100,1000})
        {
            var bookmarks=Enumerable.Range(1,count).Select(p=>new PageBookmark(p,"Bookmark "+p,new string('n',128))).ToList();int version=0;
            await Measure("bookmarkArrayWrite"+count,()=>{bookmarks[0]=bookmarks[0] with{Note="edited "+version++};return client.Call("bookmarks.write",new{id="legacy-reading",bookmarks});});
        }
        await Measure("largePdfOpenAndFirstRender800",async()=>{var session=await Open(largeId);await client.Call("pdf.render",new{session,page=1,width=800});},10);
        current=await Open(largeId);page=0;
        var writer=Task.Run(async()=>{for(int i=0;i<40;i++)await client.Call("file.open",new{path=Path.Combine(fixture.PdfRoot,"reading.pdf")});});
        await Measure("largePageWithDiscovery",()=>client.Call("pdf.render",new{session=current,page=page++%32+1,width=800}),80);await writer;
        using var process=Process.GetProcessById(client.Welcome.ProcessId);process.Refresh();metrics["daemonPrivateBytes"]=process.PrivateMemorySize64;
        metrics["configuration"]="Debug x64, FULL/WAL; fixed isolated PDF copies; all timings include real production pipe, serialization and raw content verification. 1007 rows includes large and long PDFs.";
        fixture.Write("daemon-baseline.json",metrics);Console.WriteLine("Daemon baseline: "+Path.Combine(fixture.Root,"daemon-baseline.json"));await client.Call("daemon.stop");await process.WaitForExitAsync();
    }
}
