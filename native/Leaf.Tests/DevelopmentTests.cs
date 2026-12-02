using Leaf.Core;

internal static class DevelopmentTests
{
    public static async Task Run()
    {
        int count=0;void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);}
        var temp=Path.Combine(Path.GetTempPath(),"leaf-development-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        try
        {
            var normal=LaunchOptions.Parse([]);var development=LaunchOptions.Parse(["--dev","--scan-root",temp,"中文.pdf"]);
            Check(development.Development&&!normal.Development&&development.ScanRoot==temp&&Path.GetFileName(development.PdfPath)=="中文.pdf","Development is opt-in and preserves other launch options");
            Check(development.DefaultDataDirectory==normal.DefaultDataDirectory&&normal.DefaultDataDirectory.EndsWith(Path.Combine("Leaf","Native")),"Development and installed builds share the existing library by default");
            var isolated=LaunchOptions.Parse(["--dev","--data-dir",temp]);
            Check((isolated.DataDirectory??isolated.DefaultDataDirectory)==temp&&isolated.DataDirectory!=normal.DefaultDataDirectory,"An explicit data directory still selects a separate development library");
            var src=Path.Combine(temp,"src");var output=Path.Combine(temp,"output");Directory.CreateDirectory(src);Directory.CreateDirectory(Path.Combine(output,"vendor"));
            File.WriteAllText(Path.Combine(src,"index.html"),"<html></html>");File.WriteAllText(Path.Combine(src,"main.js"),"export const value=1;");
            File.WriteAllText(Path.Combine(output,"vendor","engine.mjs"),"export const engine=true;");File.WriteAllText(Path.Combine(output,"private.txt"),"outside dependencies");
            using var ui=new DevelopmentInterface(src,output);
            var changed=new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);ui.Changed+=paths=>changed.TrySetResult(paths);
            File.WriteAllText(Path.Combine(src,"live.css"),"body{color:blue}");
            Check((await changed.Task.WaitAsync(TimeSpan.FromSeconds(8))).Contains("live.css"),"Saving a stylesheet emits a live change from the actual filesystem");
            changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Directory.CreateDirectory(Path.Combine(src,"shared"));File.WriteAllText(Path.Combine(src,"shared","updated.js"),"export const updated=true;");
            var updates=await changed.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Check(updates.Contains("shared/updated.js")&&File.ReadAllText(Path.Combine(ui.SourceDirectory,"shared","updated.js")).Contains("updated=true"),"Nested source edits are available directly without copying or rebuilding");
            var dependency=ui.ResolveDependency(new Uri("https://leaf.local/vendor/engine.mjs?leaf-dev=1"));
            Check(dependency is not null&&File.ReadAllText(dependency).Contains("engine=true")&&WebResourceFiles.ContentType(dependency)=="text/javascript","The source UI can load generated dependencies with cache-busting URLs");
            var index=WebResourceFiles.Resolve(new Uri("https://leaf.local/index.html?reload=1"),src);
            Check(index is not null&&File.ReadAllText(index)=="<html></html>"&&WebResourceFiles.ContentType(index)=="text/html","The desktop request handler serves the HTML document with its media type");
            var script=WebResourceFiles.Resolve(new Uri("https://leaf.local/shared/updated.js"),src);
            Check(script is not null&&File.ReadAllText(script).Contains("updated=true"),"Desktop asset requests resolve nested source files");
            Check(WebResourceFiles.Resolve(new Uri("https://leaf.local/%2e%2e%5coutput/private.txt"),src) is null&&WebResourceFiles.Resolve(new Uri("https://other.local/index.html"),src) is null&&WebResourceFiles.Resolve(new Uri("https://leaf.local/missing.js"),src) is null,"Missing assets, other origins and paths outside the web folder are not served");
            Check(ui.ResolveDependency(new Uri("https://leaf.local/vendor/%2e%2e%5cprivate.txt")) is null&&ui.ResolveDependency(new Uri("https://other.local/vendor/engine.mjs")) is null&&ui.ResolveDependency(new Uri("https://leaf.local/render/session/1/400")) is null,"Dependency requests stay inside vendor assets and leave PDF rendering separate");
            bool rejected=false;try{using var missing=new DevelopmentInterface(output,output);}catch(DirectoryNotFoundException){rejected=true;}
            Check(rejected,"Development fails clearly when the source checkout is unavailable");
            Console.WriteLine($"Verified {count} development checks using a temporary source tree.");
        }
        finally{if(Path.GetFullPath(temp).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(temp,true);}
    }
}
