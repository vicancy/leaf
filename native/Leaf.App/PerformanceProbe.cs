using System.Diagnostics;
using System.Text.Json;
using Leaf.Core;

namespace Leaf.App;

// Opt-in instrumentation for isolated performance runs; no automation or UI changes.
internal sealed class PerformanceProbe
{
    readonly string _path;
    readonly HashSet<string> _seen=[];
    PerformanceProbe(string path){_path=path;}
    public static PerformanceProbe? Create(LaunchOptions options)
    {
        if(Environment.GetEnvironmentVariable("LEAF_PERFORMANCE_PROBE")!="1")return null;
        if(!options.Development||options.DataDirectory is null||options.ScanRoot is null)
            throw new ArgumentException("Performance measurements require development mode, an explicit data directory and scan root.");
        return new(Path.Combine(options.DataDirectory,"performance.jsonl"));
    }
    public void Mark(string stage,IEnumerable<int>? webViewProcesses=null,int? daemonPid=null)
    {
        if(!_seen.Add(stage))return;
        using var process=Process.GetCurrentProcess();process.Refresh();
        long webViewPrivateBytes=0;foreach(int id in webViewProcesses??[])
        {try{using var child=Process.GetProcessById(id);webViewPrivateBytes+=child.PrivateMemorySize64;}catch(ArgumentException){}}
        long daemonPrivateBytes=0;if(daemonPid is { } daemon)try{using var service=Process.GetProcessById(daemon);daemonPrivateBytes=service.PrivateMemorySize64;}catch(ArgumentException){}
        File.AppendAllText(_path,JsonSerializer.Serialize(new{stage,pid=process.Id,elapsedMs=(DateTime.UtcNow-process.StartTime.ToUniversalTime()).TotalMilliseconds,workingSetBytes=process.WorkingSet64,privateBytes=process.PrivateMemorySize64,webViewPrivateBytes,daemonPrivateBytes,totalPrivateBytes=process.PrivateMemorySize64+webViewPrivateBytes+daemonPrivateBytes})+Environment.NewLine);
    }
    public const string Script="""
        (()=>{
          const seen=new Set();
          const report=stage=>{if(seen.has(stage))return;seen.add(stage);requestAnimationFrame(()=>requestAnimationFrame(()=>chrome.webview.postMessage({id:0,method:'diagnostic.performance',params:{stage}})));};
          const inspect=()=>{
            const library=document.querySelector('#library-shell');
            if(library&&!library.hidden&&document.querySelector('#book-list')?.children.length)report('library-presented');
            const page=document.querySelector('.pdf-page[data-ready="true"]');
            if(page&&page.getBoundingClientRect().height>0)report('pdf-presented');
          };
          new MutationObserver(inspect).observe(document,{subtree:true,childList:true,attributes:true,attributeFilter:['data-ready','hidden']});
          document.addEventListener('DOMContentLoaded',inspect);
        })();
        """;
}
