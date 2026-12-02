using Leaf.Core;
using Leaf.Shared;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

internal static class SharedLibraryPreparationTests
{
    public static void Run()
    {
        var fixture=new SharedLibraryFixtures("preparation");fixture.Create();int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        string Scalar(string path,string query){using var db=SharedLibraryFixtures.Open(path);using var cmd=db.CreateCommand();cmd.CommandText=query;return Convert.ToString(cmd.ExecuteScalar())!;}
        var sourceHash=SHA256.HashData(File.ReadAllBytes(fixture.LegacyDatabase));
        Check(Scalar(fixture.LegacyDatabase,"PRAGMA user_version")=="1"&&Scalar(fixture.CurrentDatabase,"PRAGMA user_version")=="5","Frozen synthetic v1 input and current v5 working copy are separate");
        using(var catalog=new Catalog(fixture.CurrentDatabase))
        {
            Check(catalog.Get("legacy-reading") is {Page:2,Favorite:true} book&&book.Tags.SequenceEqual(["中文"])&&book.Shelves.SequenceEqual(["Research"]),"Stable ID, progress and relationships survive the existing legacy upgrade");
            Check(catalog.ReadBookmarks("legacy-reading")[0] is {Title:"开篇",Note:"第一行\n第二行"},"Chinese bookmark values survive real SQLite reopen");
            Check(catalog.Get("legacy-copy").Id!="legacy-reading"&&catalog.Get("legacy-missing").Missing,"Independent same-byte copy and unavailable document keep separate identities");
            foreach(string id in new[]{"legacy-corrupt","legacy-duplicate-page"})
            {
                string raw=catalog.Setting("bookmarks:"+id)!;bool failed=false;
                try{catalog.ReadBookmarks(id);}catch(Exception e)when(e is JsonException or ArgumentException){failed=true;}
                Check(failed&&catalog.Setting("bookmarks:"+id)==raw,"Invalid input is observable and raw source is retained: "+id);
            }
            Check(catalog.Setting("webDraft:legacy-corrupt")=="{broken draft","Broken draft is preserved for migration reporting");
        }
        Check(SHA256.HashData(File.ReadAllBytes(fixture.LegacyDatabase)).SequenceEqual(sourceHash),"Reading/upgrading the working copy does not modify frozen input");
        using(var db=SharedLibraryFixtures.Open(fixture.CurrentDatabase))
        {
            var restored=Path.Combine(fixture.Root,"restored.db");using(var target=SharedLibraryFixtures.Open(restored))db.BackupDatabase(target);
            fixture.AssertIsolated(restored);
            Check(Scalar(restored,"SELECT value FROM settings WHERE key='webDraft:legacy-reading'")==Scalar(fixture.CurrentDatabase,"SELECT value FROM settings WHERE key='webDraft:legacy-reading'"),"SQLite Backup API preserves the draft payload and isolated paths");
        }
        using(var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"geometry.pdf")))
            Check(pdf.PageCount==4&&pdf.PageSizes()[0].Width<pdf.PageSizes()[0].Height&&pdf.PageSizes()[1].Width>pdf.PageSizes()[1].Height,"Synthetic CropBox/UserUnit PDF loads at all four rotations");
        using(var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"existing-notes.pdf")))
            Check(pdf.ReadNotes(1).Single().Text=="原有批注：保留"&&string.Concat(pdf.Text(1).Select(g=>g.Text)).Contains("中文"),"Existing annotations and Chinese text are present in physical PDF fixtures");
        var browser=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(fixture.Root,"browser-storage.json")))!;
        Check(browser["leaf-bookmarks-corrupt"]=="[{broken JSON"&&browser["leaf-draft-corrupt"]=="{broken draft","Browser snapshot keeps raw storage strings without sanitizing corruption");
        fixture.Write("verification.json",new{checks,passed=true,scope="synthetic legacy fixtures and existing upgrade/backup only; no shared migration"});
        Console.WriteLine($"Verified {checks} preparation checks. Artifacts: {fixture.Root}");
    }

    public static void Contracts()
    {
        int checks=0;void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        void Reject(Action action,ErrorCode code,string name){try{action();throw new Exception("Expected rejection: "+name);}catch(ProtocolException error){Check(error.Code==code,name);}}
        var app=new ClientAccess("app",ClientKind.App,true);var extension=new ClientAccess("extension",ClientKind.Extension,false);
        var hello=new AppHello(Path.GetTempPath(),"library-test",Wire.ProtocolMajor,5,DaemonWire.Version,"AppOnly");
        void Validate(AppHello value,string id="library-test")=>DaemonWire.ValidateHello(value,Path.GetTempPath(),null,id,5,"AppOnly");
        Validate(hello);
        Reject(()=>Validate(hello with{ProtocolMajor=2}),ErrorCode.UpgradeRequired,"Major protocol mismatch rejects connection");
        Reject(()=>Validate(hello,"other-library"),ErrorCode.LibraryMismatch,"Wrong library never silently opens another store");
        Reject(()=>Validate(hello with{Schema=6}),ErrorCode.UpgradeRequired,"Schema compatibility is checked separately from binary version");
        Reject(()=>MethodAccess.Require(FeatureProfile.Bookmarks,extension,"draft.write"),ErrorCode.Forbidden,"Extension cannot invoke legacy draft writer");
        Reject(()=>MethodAccess.Require(FeatureProfile.AppOnly,app,"bookmark.update"),ErrorCode.Forbidden,"Shared bookmark writes require the bookmark gate");
        Reject(()=>MethodAccess.Require(FeatureProfile.Bookmarks,app,"bookmarks.write"),ErrorCode.Forbidden,"Legacy whole-list bookmark writer is closed after migration");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesExport,app,"pdf.save"),ErrorCode.Forbidden,"Export-only stage forbids legacy original PDF writes");
        Reject(()=>MethodAccess.Require(FeatureProfile.AppOnly,app with{LegacyWriterLease=false},"draft.write"),ErrorCode.Forbidden,"A second App without the legacy writer lease cannot submit drafts");
        Reject(()=>MethodAccess.Require(FeatureProfile.NotesWriteback,extension,"writeFile"),ErrorCode.Forbidden,"Arbitrary filesystem operations are never exposed");
        Check(MethodAccess.Allowed(FeatureProfile.Bookmarks,extension).Contains("bookmark.update")&&!MethodAccess.Allowed(FeatureProfile.Bookmarks,extension).Contains("reading.update"),"Bookmark-stage browser can edit bookmarks but cannot persist shared progress");
        var json=JsonSerializer.Serialize(new ChangeEvent("9007199254740993","legacy-reading","b1","bookmark.updated",3),Wire.Json);
        Check(JsonDocument.Parse(json).RootElement.GetProperty("sequence").ValueKind==JsonValueKind.String,"Event sequences cross the JS boundary as strings");
        Console.WriteLine($"Verified {checks} contract checks (no CRUD execution or durable receipts claimed).");
    }

    public static void Baseline()
    {
        var fixture=new SharedLibraryFixtures("baseline");fixture.Create();
        using var catalog=new Catalog(fixture.CurrentDatabase);catalog.InitializeWebCatalog();
        // Fixed data set: 1,000 additional real PDF copies, all in the isolated scan root.
        var files=new List<FileInfo>();for(int i=0;i<1000;i++){string path=Path.Combine(fixture.PdfRoot,$"book-{i:0000}.pdf");File.Copy(Path.Combine(fixture.PdfRoot,"reading.pdf"),path);files.Add(new(path));}
        catalog.Discover(files);fixture.AssertIsolated(fixture.CurrentDatabase);
        var metrics=new Dictionary<string,object>();
        object Measure(Action action,int count=40)
        {
            action();var samples=new List<double>();for(int i=0;i<count;i++){var watch=Stopwatch.StartNew();action();samples.Add(watch.Elapsed.TotalMilliseconds);}
            var sorted=samples.Order().ToArray();return new{samplesMs=samples,medianMs=sorted[sorted.Length/2],p95Ms=sorted[(int)Math.Ceiling(sorted.Length*.95)-1]};
        }
        metrics["catalogOpen"]=Measure(()=>{using var opened=new Catalog(fixture.CurrentDatabase);opened.InitializeWebCatalog();});
        metrics["libraryPage200"]=Measure(()=>catalog.WebSearch(new()));
        using var pdf=new PdfDocument(Path.Combine(fixture.PdfRoot,"long-document.pdf"));
        metrics["pdfOpenAndFirstRender800"]=Measure(()=>{using var opened=new PdfDocument(Path.Combine(fixture.PdfRoot,"long-document.pdf"));opened.PageSizes();opened.Render(1,800);},20);
        int page=1;metrics["pageRender800"]=Measure(()=>pdf.Render(page++%160+1,800));
        using(var db=SharedLibraryFixtures.Open(fixture.CurrentDatabase))
        {
            using var query=db.CreateCommand();query.CommandText="PRAGMA synchronous";metrics["synchronous"]=query.ExecuteScalar()!;
            query.CommandText="PRAGMA journal_mode";metrics["journalMode"]=query.ExecuteScalar()!;
        }
        foreach(int count in new[]{1,100,1000})
        {
            var bookmarks=Enumerable.Range(1,count).Select(p=>new PageBookmark(p,"Bookmark "+p,new string('n',128))).ToList();int version=0;
            metrics["bookmarkArrayWrite"+count]=Measure(()=>{bookmarks[0]=bookmarks[0] with{Note="edited "+version++};catalog.SaveBookmarks("legacy-reading",bookmarks);});
        }
        metrics["processWorkingSetBytes"]=Process.GetCurrentProcess().WorkingSet64;
        metrics["machine"]=Environment.MachineName;metrics["os"]=Environment.OSVersion.ToString();metrics["processorCount"]=Environment.ProcessorCount;
        metrics["runtime"]=Environment.Version.ToString();metrics["configuration"]="Debug x64, warm filesystem, no debugger; same process; 1005 rows; FULL/WAL; render width 800";
        metrics["limitations"]="Core baseline only; no App startup/paint, browser notification, concurrent index or large-byte PDF timings. 160-page PDF is only 60 KB.";
        fixture.Write("core-baseline.json",metrics);Console.WriteLine("Core baseline: "+Path.Combine(fixture.Root,"core-baseline.json"));
    }
    public static void LoadBaseline()
    {
        var fixture=new SharedLibraryFixtures("load-baseline");fixture.Create();string large=fixture.CreateLargePdf();
        using var catalog=new Catalog(fixture.CurrentDatabase);catalog.Discover([new(large)]);
        var samples=new List<double>();using var pdf=new PdfDocument(large);pdf.Render(1,800);
        var files=Directory.GetFiles(fixture.PdfRoot,"*.pdf",SearchOption.AllDirectories).Select(p=>new FileInfo(p)).ToArray();
        using var ready=new ManualResetEventSlim();
        var index=Task.Run(()=>{ready.Set();for(int i=0;i<40;i++)catalog.Discover(files);});ready.Wait();
        for(int i=0;i<80;i++){var watch=Stopwatch.StartNew();pdf.Render(i%32+1,800);samples.Add(watch.Elapsed.TotalMilliseconds);}
        index.GetAwaiter().GetResult();
        var opens=new List<double>();for(int i=0;i<10;i++){var watch=Stopwatch.StartNew();using var opened=new PdfDocument(large);opened.PageSizes();opened.Render(1,800);opens.Add(watch.Elapsed.TotalMilliseconds);}
        fixture.AssertIsolated(fixture.CurrentDatabase);
        fixture.Write("load-baseline.json",new{fileBytes=new FileInfo(large).Length,sha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(large))),pageCount=32,renderWidth=800,pageSamplesMs=samples,openAndRenderSamplesMs=opens,workingSetBytes=Process.GetCurrentProcess().WorkingSet64,
            configuration="Debug x64; warm filesystem; 24 MiB uncompressed image PDF; 80 renders overlapping 40 Catalog.Discover passes over isolated PDF files; WAL/FULL",
            limitations="Exercises actual discovery writer; no elevated live MFT scan, remote/cloud storage, or UI scrolling."});
        Console.WriteLine("Load baseline: "+Path.Combine(fixture.Root,"load-baseline.json"));
    }
}
