using Leaf.Core;
using System.Text.Json;

internal static class SharedLibraryHostTests
{
    public static async Task Run()
    {
        var fixture=new SharedLibraryFixtures("legacy-host");fixture.Create();int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        var options=new LaunchOptions(fixture.Root,fixture.PdfRoot,null);
        void NoRecycle(string path)=>throw new InvalidOperationException("This test does not recycle files.");
        await using(var host=new LegacyLibraryHost(options,NoRecycle))
        {
            bool locked=false;try{await using var other=new LegacyLibraryHost(options,NoRecycle);}catch(IOException){locked=true;}
            Check(locked,"Headless service owner holds the same app.lock as the legacy App");
            Check(host.Index.Roots().SequenceEqual([fixture.PdfRoot]),"Headless index roots stay inside the isolated PDF directory");
            var opened=JsonSerializer.SerializeToElement(host.Pdf.Open("legacy-reading"));string session=opened.GetProperty("session").GetString()!;
            Check(host.Pdf.Render(session,1,400).Length>1000&&host.Pdf.Text(session,1).Count>0,"Existing PDF render and text services work without a window");
            host.Catalog.SaveBookmarks("legacy-reading",[new(1,"Host bookmark","中文备注")]);
            host.Catalog.Progress("legacy-reading",2,2,true);
            host.Catalog.SetSetting("webDraft:legacy-reading","[{\"id\":\"pending\"}]");
            await host.Pdf.Save(session,[new("host-note",1,"note",Point:[.2,.3],Comment:"宿主写回")]);
            Check(host.Catalog.Setting("webDraft:legacy-reading")=="[]","Legacy manual save preserves its existing draft-clear behavior");
            await host.DisposeAsync();await host.DisposeAsync();
        }
        using(var oldProgram=new Catalog(fixture.CurrentDatabase))
        {
            Check(oldProgram.ReadBookmarks("legacy-reading").Single().Note=="中文备注"&&oldProgram.Get("legacy-reading").Page==2,"Existing Catalog reads writes accepted by the headless owner after shutdown");
            using var pdf=new PdfDocument(oldProgram.Get("legacy-reading").Path);
            Check(pdf.ReadNotes(1).Any(n=>n.Text=="宿主写回"),"Legacy PDF original save is readable after reopening");
        }
        await using(var next=new LegacyLibraryHost(options,NoRecycle))Check(next.Catalog.Get("legacy-reading").Id=="legacy-reading","Orderly shutdown releases the lock for a new owner");
        fixture.Write("host-verification.json",new{checks,scope="SL-101 composition root slice; in-process headless services and legacy compatibility; not a daemon/App IPC acceptance"});
        Console.WriteLine($"Verified {checks} legacy host checks. Evidence: {fixture.Root}");
    }
}
