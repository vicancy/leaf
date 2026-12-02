using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Text.Json;

internal static class PdfWritebackPerformance
{
    sealed class Clock:TimeProvider{DateTimeOffset now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>now;public void Advance()=>now=now.AddSeconds(6);}
    public static async Task Run()
    {
        var fixture=await PdfWritebackTests.Fixture();string source=fixture.CreateLargePdf(incompressible:true);long initialBytes=new FileInfo(source).Length,minBytes=initialBytes;var clock=new Clock();var writes=new List<double>();var saves=new List<double>();long peak=0;int changes=0;
        using var catalog=new Catalog(Path.Combine(fixture.Root,NotesMigration.StoreName),true,clock);catalog.Discover([new FileInfo(source)]);string document=catalog.FindPath(source)!.Id;var revision=catalog.CaptureRevision(document);catalog.EnsureAnnotations(revision);var client=catalog.OpenSharedClient("App");
        JsonElement Command(string method,object payload){var value=catalog.LibraryCommand(client,method,JsonSerializer.SerializeToElement(payload,Wire.Json));if(!value.GetProperty("ok").GetBoolean())throw new Exception(value.GetRawText());return value.GetProperty("value");}
        var note=Command("annotation.create",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=document,id="continuous",revisionId=revision.Revision.RevisionId,pageIndex=0,kind="note",comment="first",excerpt="",color="#315bdc",geometry=new AnnotationGeometry(Point:[40,500])});
        long version=note.GetProperty("version").GetInt64();var scheduler=new PdfWritebackScheduler(catalog);
        for(int generation=0;generation<40;generation++)
        {
            clock.Advance();var elapsed=Stopwatch.StartNew();var save=Task.Run(scheduler.Tick);
            for(int i=0;i<8;i++)
            {
                var timer=Stopwatch.StartNew();var result=Command("annotation.update",new{operationId=Guid.NewGuid().ToString("N"),writerEpoch=client.WriterEpoch,documentId=document,id="continuous",expectedVersion=version,changes=new{comment="持续中文批注 "+(++changes)}});writes.Add(timer.Elapsed.TotalMilliseconds);version=result.GetProperty("version").GetInt64();await Task.Delay(5);
            }
            await save;saves.Add(elapsed.Elapsed.TotalMilliseconds);minBytes=Math.Min(minBytes,new FileInfo(source).Length);catalog.CollectContent([]);using var process=Process.GetCurrentProcess();process.Refresh();peak=Math.Max(peak,process.PrivateMemorySize64);
            if(generation%10==9)Console.WriteLine($"Continuous PDF saves: {generation+1}/40");
        }
        clock.Advance();scheduler.Tick();catalog.CollectContent([]);
        double P95(List<double> values)=>values.Order().ElementAt((int)Math.Ceiling(values.Count*.95)-1);
        long content=Directory.GetFiles(catalog.ContentDirectory,"*.pdf").Sum(p=>new FileInfo(p).Length),backups=Directory.GetFiles(fixture.PdfRoot,".leaf-source-*.pdf").Length,stages=Directory.GetFiles(fixture.PdfRoot,".leaf-stage-*.pdf").Length;
        long jobs,items;using(var db=SharedLibraryFixtures.Open(Path.Combine(fixture.Root,NotesMigration.StoreName))){using var q=db.CreateCommand();q.CommandText="SELECT count(*) FROM pdf_save_jobs";jobs=Convert.ToInt64(q.ExecuteScalar());q.CommandText="SELECT count(*) FROM pdf_save_job_items";items=Convert.ToInt64(q.ExecuteScalar());}
        var report=new{initialBytes,minimumSourceBytes=minBytes,sourceBytes=new FileInfo(source).Length,generations=41,changes,writeP95Ms=P95(writes),saveP95Ms=P95(saves),peakPrivateMiB=peak/1048576d,retainedContentBytes=content,sourceBackups=backups,stagingFiles=stages,retainedJobs=jobs,retainedItems=items,status=catalog.WritebackStatus(document)};
        fixture.Write("writeback-performance.json",report);Console.WriteLine(JsonSerializer.Serialize(report));Console.WriteLine("Performance evidence: "+fixture.Root);
        if(P95(writes)>6)throw new Exception("Concurrent writer p95 exceeds the frozen 6 ms gate.");
        if(minBytes<24L*1024*1024)throw new Exception("The continuous-save fixture no longer represents a large PDF.");
        if(backups!=0||stages!=0||jobs>32||items>32||content>64L*1024*1024)throw new Exception("Automatic saving retains unbounded history or files.");
        using var final=new PdfDocument(source);if(final.ReadCanonicalAnnotations().Single(n=>n.Nm=="continuous").Comment!="持续中文批注 "+changes)throw new Exception("Final PDF did not catch up to the latest accepted edit.");
    }
}
