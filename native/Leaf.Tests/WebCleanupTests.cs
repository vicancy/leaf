using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class WebCleanupTests
{
    sealed class Reporter(Action<CleanupProgress> report):IProgress<CleanupProgress>{public void Report(CleanupProgress value)=>report(value);}
    public static async Task Run()
    {
        var temp=Path.Combine(Path.GetTempPath(),"leaf-web-cleanup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(temp);
        var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);int count=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);}
        void Reject(Action action,string label){bool rejected=false;try{action();}catch(Exception e)when(e is ArgumentException or InvalidOperationException){rejected=true;}Check(rejected,label);}
        try
        {
            using var catalog=new Catalog(Path.Combine(temp,"library.db"));catalog.InitializeWebCatalog();
            string Add(string folder,string name,string tail="")
            {
                var path=Path.Combine(temp,folder,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.Copy(fixture,path);if(tail.Length>0)File.AppendAllText(path,tail);
                catalog.Discover([new(path)]);return path;
            }
            string a=Add("原本","中文.pdf"),b=Add("备份","Renamed.pdf"),c=Add("Third","Third.pdf");Add("Other","中文.pdf","\n%different");
            var keepId=catalog.FindPath(a)!.Id;catalog.Metadata(keepId,["阅读"],[],"reading",true);catalog.Progress(keepId,2,3,true);
            var bin=Path.Combine(temp,"recycled");Directory.CreateDirectory(bin);
            using var session=new WebCleanupSession(catalog,path=>{if(path==c)throw new IOException("Synthetic locked file");File.Move(path,Path.Combine(bin,Path.GetFileName(path)));});
            var scan=await session.ScanAsync();
            // Serialize the actual host response, then bind the web request using the same options.
            var wire=JsonSerializer.Deserialize<WebDuplicateScan>(JsonSerializer.Serialize(scan,json),json)!;
            Check(wire.Groups.Count==1&&wire.Groups[0].Files.Count==3&&wire.Groups[0].Files.Any(f=>f.Path==a&&f.Description.Contains("阅读")),"Shared cleanup returns actual identical files and Unicode review metadata");
            var group=wire.Groups[0];var target=group.Files.Single(f=>f.Path==b);var extra=group.Files.Single(f=>f.Path==c);
            var preferred=session.SetFolder(scan.Id,group.Id,Path.GetDirectoryName(a));
            Check(preferred.Groups[0].Selected.Count==2&&DuplicateFolderPreferences.Load(catalog).PreferredFolder((await LibraryCleanup.FindDuplicatesAsync(catalog.CleanupBooks())).Groups[0])==Path.GetDirectoryName(a),"Folder choices persist in SQLite and propose only outside copies");
            Reject(()=>session.Review(scan.Id,[new(group.Id,group.Files.Select(f=>f.Id).ToList())]),"The host rejects recycling every copy");
            Reject(()=>session.Review(scan.Id,[new(group.Id,["not-in-this-scan"])]),"The host rejects forged file IDs");
            var choices=JsonSerializer.Deserialize<List<WebDuplicateChoice>>(JsonSerializer.Serialize(new[]{new{groupId=group.Id,selected=new[]{target.Id,extra.Id}}},json),json)!;
            var review=session.Review(scan.Id,choices);
            Check(review.Plans[0].Keep.Path==a&&review.Count==2&&File.Exists(b),"Review resolves IDs to kept and selected paths without moving files");
            var newer=session.Review(scan.Id,[new(group.Id,[target.Id])]);
            Reject(()=>session.RecycleAsync(review.Id),"Replacing a review invalidates its earlier execution token");
            scan=await session.ScanAsync();
            Reject(()=>session.Review(wire.Id,choices),"A new scan rejects stale selections");
            Reject(()=>session.RecycleAsync(newer.Id),"A new scan rejects stale recycling confirmation");
            group=scan.Groups[0];review=session.Review(scan.Id,[new(group.Id,[target.Id,extra.Id])]);
            var outcome=await session.RecycleAsync(review.Id);
            Check(outcome.Recycled.SequenceEqual([target.Id])&&outcome.Failed.Count==1&&File.Exists(a)&&File.Exists(c)&&!File.Exists(b),"Partial recycling returns successes and failures while preserving the keeper");
            Check(catalog.WebSearch(new()).Books.All(book=>book.Id!=target.Id)&&catalog.Get(keepId).Page==2,"Shared library omits recycled copies and preserves retained reading progress");
            Reject(()=>session.RecycleAsync(review.Id),"A recycling token cannot be replayed");
            scan=await session.ScanAsync();group=scan.Groups[0];review=session.Review(scan.Id,[new(group.Id,[extra.Id])]);
            File.AppendAllText(a,"\n%changed after review");
            outcome=await session.RecycleAsync(review.Id);
            Check(outcome.Recycled.Count==0&&outcome.Failed.Count==1&&File.Exists(c),"A changed retained PDF blocks the reviewed recycling operation");
            using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
            var running=session.ScanAsync(new Reporter(_=>{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Test did not release comparison");}));
            if(!entered.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Comparison did not start");
            try{Reject(()=>session.ScanAsync(),"Overlapping comparisons cannot replace active cleanup state");session.Cancel();}finally{release.Set();}
            bool cancelled=false;try{await running;}catch(OperationCanceledException){cancelled=true;}
            Check(cancelled&&File.Exists(a)&&File.Exists(c),"Cancelling comparison leaves files untouched and permits recovery");
            var recovered=await session.ScanAsync();Check(recovered.Groups.Count==0,"A fresh comparison works after cancellation");
            Console.WriteLine($"Verified {count} shared cleanup checks using temporary SQLite and synthetic PDFs.");
        }
        finally{SqliteConnection.ClearAllPools();if(Path.GetFullPath(temp).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(temp,true);}
    }
}
