using Leaf.Core;
using System.Diagnostics;
using System.Text.Json;

internal static class UnifiedLibraryPerformance
{
    public static void Run()
    {
        string path=Environment.GetEnvironmentVariable("LEAF_LIBRARY_PERFORMANCE_STORE")??throw new ArgumentException("Select an isolated unified store.");
        path=Path.GetFullPath(path);if(!path.StartsWith(Path.Combine(SharedLibraryFixtures.Repository,".qa", "shared-library")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("An isolated test store is required.");
        static double Measure(Action run){run();var samples=new List<double>();for(int i=0;i<40;i++){var watch=Stopwatch.StartNew();run();samples.Add(watch.Elapsed.TotalMilliseconds);}samples.Sort();return samples[37];}
        double open=Measure(()=>{using var store=new Catalog(path);});
        using var catalog=new Catalog(path);double query=Measure(()=>catalog.WebSearch(new()));var client=catalog.OpenSharedClient("App");
        var book=catalog.WebSearch(new()).Books.First();bool favorite=book.Favorite;
        double metadata=Measure(()=>{var current=catalog.MetadataValue(book.Id);favorite=!favorite;var result=catalog.LibraryCommand(client,"document.patchMetadata",JsonSerializer.SerializeToElement(new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=book.Id,expectedVersion=current.GetProperty("metadataVersion").GetInt64(),changes=new{favorite}},Leaf.Shared.Wire.Json));if(!result.GetProperty("ok").GetBoolean())throw new Exception("Metadata benchmark command failed.");});
        var result=new{profile="NotesExport",documents=catalog.WebSearch(new()).Total,samples=40,catalogOpenP95Ms=open,queryP95Ms=query,metadataP95Ms=metadata,passed=open<=2.5&&query<=12};
        string evidence=Path.Combine(Path.GetDirectoryName(path)!,"unified-performance.json");File.WriteAllText(evidence,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine(JsonSerializer.Serialize(new{result,evidence}));if(!result.passed)throw new Exception("The frozen catalog performance threshold was exceeded.");
    }
}
