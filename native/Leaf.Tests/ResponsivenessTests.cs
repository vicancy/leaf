using Leaf.Core;
using System.Diagnostics;

internal static class ResponsivenessTests
{
    public static async Task Run()
    {
        int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.qa/responsiveness",Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);var file=Path.Combine(root,"one.pdf");File.WriteAllText(file,"%PDF index fixture");
        using var catalog=new Catalog(Path.Combine(root,"catalog.db"));catalog.SetSetting("sidebar","visible");
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        IEnumerable<FileInfo> SlowDirectory()
        {
            entered.Set();release.Wait(TimeSpan.FromSeconds(4));yield return new(file);
        }
        var discovery=Task.Run(()=>catalog.Discover(SlowDirectory()));
        Check(entered.Wait(TimeSpan.FromSeconds(2)),"Discovery reached the delayed file source");
        var query=Task.Run(()=>catalog.Setting("sidebar"));
        try
        {
            var completed=await Task.WhenAny(query,Task.Delay(1000));
            Check(completed==query&&await query=="visible","Slow filesystem work cannot block a library setting read");
        }
        finally{release.Set();await discovery;}
        await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Task.Run(()=>catalog.Discover([new(file)]))));
        Check(catalog.WebSearch(new()).Total==1,"Overlapping direct-open and discovery updates cannot duplicate a book");

        Console.WriteLine($"Verified {checks} responsiveness checks.");
    }
}
