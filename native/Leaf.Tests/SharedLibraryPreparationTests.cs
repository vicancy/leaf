using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SharedLibraryPreparationTests
{
    public static void Run()
    {
        var fixture=new SharedLibraryFixtures("current");
        fixture.Create();
        fixture.AssertIsolated(fixture.CurrentDatabase);
        Console.WriteLine(fixture.Root);
    }
    public static void Contracts()
    {
        int checks=0;void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        void Reject(Action action,ErrorCode code,string name){try{action();throw new Exception("Expected rejection: "+name);}catch(ProtocolException error){Check(error.Code==code,name);}}
        var app=new ClientAccess("app",ClientKind.App,true);var extension=new ClientAccess("extension",ClientKind.Extension,false);
        var hello=new AppHello(Path.GetTempPath(),"library-test",Wire.ProtocolMajor,8,DaemonWire.Version,"NotesExport");
        void Validate(AppHello value,string id="library-test")=>DaemonWire.ValidateHello(value,Path.GetTempPath(),null,id,8,"NotesExport");
        Validate(hello);
        Reject(()=>Validate(hello with{ProtocolMajor=2}),ErrorCode.UpgradeRequired,"Major protocol mismatch rejects connection");
        Reject(()=>Validate(hello,"other-library"),ErrorCode.LibraryMismatch,"Wrong library never silently opens another store");
        Reject(()=>Validate(hello with{Schema=6}),ErrorCode.UpgradeRequired,"Schema compatibility is checked separately from binary version");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesExport,extension,"draft.write"),ErrorCode.Forbidden,"Extension cannot invoke legacy draft writer");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesExport,app,"bookmarks.write"),ErrorCode.Forbidden,"Legacy whole-list bookmark writer is closed after migration");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesExport,app,"pdf.save"),ErrorCode.Forbidden,"Export-only stage forbids legacy original PDF writes");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesExport,app with{DesktopLease=false},"pdf.open"),ErrorCode.Forbidden,"Only the active desktop window owns the render session");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesWriteback,extension,"writeFile"),ErrorCode.Forbidden,"Arbitrary filesystem operations are never exposed");
        Check(MethodAccess.Allowed(FeatureProfile.NotesExport,extension).Contains("bookmark.update")&&MethodAccess.Allowed(FeatureProfile.NotesExport,extension).Contains("reading.update"),"Browser can edit bookmarks and progress");
        var json=JsonSerializer.Serialize(new ChangeEvent("9007199254740993","reading","b1","bookmark.updated",3),Wire.Json);
        Check(JsonDocument.Parse(json).RootElement.GetProperty("sequence").ValueKind==JsonValueKind.String,"Event sequences cross the JS boundary as strings");
        Console.WriteLine($"Verified {checks} contract checks (no CRUD execution or durable receipts claimed).");
    }
}
