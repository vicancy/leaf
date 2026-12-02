using Leaf.Core;
using System.Diagnostics;

internal static class ReaderFeatureTests
{
    public static void Run(string feature)
    {
        if(feature=="search-projection"){SearchProjectionTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="maintainability"){MaintainabilityTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shelf-move"){ShelfMoveTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="review-regressions"){ReviewRegressionTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="review-fixes"){ReviewFixTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="render"){PageRenderingTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-fixtures"){SharedLibraryPreparationTests.Run();return;}
        if(feature=="shared-contracts"){SharedLibraryPreparationTests.Contracts();return;}
        if(feature=="shared-baseline"){SharedLibraryPreparationTests.Baseline();return;}
        if(feature=="shared-protocol"){SharedLibraryProtocolTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-app-baseline"){SharedLibraryAppBaseline.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-load-baseline"){SharedLibraryPreparationTests.LoadBaseline();return;}
        if(feature=="shared-pdf-risks"){SharedLibraryPdfRiskTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-host"){SharedLibraryHostTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-daemon"){SharedLibraryDaemonTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-daemon-baseline"){SharedLibraryDaemonBaseline.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-daemon-resources"){SharedLibraryDaemonBaseline.Resources().GetAwaiter().GetResult();return;}
        if(feature=="shared-bookmarks"){SharedBookmarkTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-bookmarks-sample"){SharedBookmarkTests.PrepareSample().GetAwaiter().GetResult();return;}
        if(feature=="shared-bookmarks-load"){SharedBookmarkTests.ConcurrentLoad().GetAwaiter().GetResult();return;}
        if(feature=="unified-library"){UnifiedLibraryTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="canonical-notes"){CanonicalNotesTests.Run();return;}
        if(feature=="shared-notes"){SharedNotesTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-library-completion"){SharedLibraryCompletionTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="pdf-writeback"){PdfWritebackTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="pdf-writeback-performance"){PdfWritebackPerformance.Run().GetAwaiter().GetResult();return;}
        if(feature=="unified-library-sample"){SharedBookmarkTests.PrepareSample(true).GetAwaiter().GetResult();return;}
        if(feature=="unified-library-load"){SharedBookmarkTests.ConcurrentLoad(true).GetAwaiter().GetResult();return;}
        if(feature=="unified-library-performance"){UnifiedLibraryPerformance.Run();return;}
        if(feature=="bookmarks"){BookmarksTests.Run();return;}
        if(feature=="notes"){NotesTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="development"){DevelopmentTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="discovery"){DiscoveryTests.Run();return;}
        if(feature=="shared-ui"){WebIntegrationTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-cleanup"){WebCleanupTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="bulk-cleanup"){BulkCleanupTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="shared-copies"){SharedCopiesTests.Run().GetAwaiter().GetResult();return;}
        if(feature is "library" or "ntfs"){NtfsFeatureTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="ntfs-probe"){NtfsFeatureTests.Probe();return;}
        if(feature=="cleanup"){CleanupTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="recycle-book"){BookRecycleTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="cleanup-folders"){DuplicateFolderPreferencesTests.Run().GetAwaiter().GetResult();return;}
        if(feature=="responsiveness"){ResponsivenessTests.Run().GetAwaiter().GetResult();return;}
        var clock=Stopwatch.StartNew();int checks=0;
        void Check(bool passed,string name)
        {if(!passed)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}

        if(feature=="titlebar")
        {
            var row=new TitleBarRegions.Bounds(0,0,1000,48);
            var search=new TitleBarRegions.Bounds(152,8,300,32);
            var normal=TitleBarRegions.InteractiveRegion(search,row,1)!.Value;
            Check(normal==new TitleBarRegions.Pixels(152,8,300,32),"Search input retains its full interactive area");
            Check(80<normal.X&&500>=normal.X+normal.Width,"Title text and toolbar gaps stay outside interactive regions");
            Check(TitleBarRegions.InteractiveRegion(search,row,1.5)==new TitleBarRegions.Pixels(228,12,450,48),"150% scaling maps input to physical pixels");
            Check(TitleBarRegions.InteractiveRegion(new(900,-8,200,64),row,1)==new TitleBarRegions.Pixels(900,0,100,48),"Overflowing controls are clipped to the title row");
            Check(TitleBarRegions.InteractiveRegion(new(500,60,200,100),row,1) is null,"Open overflow menu items do not block title bar gestures");
            Check(TitleBarRegions.InteractiveRegion(new(100,8,0,32),row,1) is null,"Collapsed controls reserve no input region");
            Check(TitleBarRegions.InteractiveRegion(new(10.25,5.25,20.5,30.5),row,1.25)==new TitleBarRegions.Pixels(12,6,27,39),"Fractional DPI rounding preserves the edges of click targets");
        }
        else if(feature=="chinese")
        {
            var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
            var fixtures=Path.Combine(root,"native","Leaf.Tests","Fixtures");
            using(var pdf=new PdfDocument(Path.Combine(fixtures,"mixed-pages.pdf")))
            {
                var glyphs=pdf.Text(1);var text=string.Concat(glyphs.Select(g=>g.Text));
                Check(text.IndexOf("中文阅读",StringComparison.OrdinalIgnoreCase)>=0,"Chinese text remains searchable in the English UI");
                Check(pdf.Outline().Any(item=>item.Title.Any(c=>c>127)),"Chinese outline titles survive unchanged");
                var image=pdf.Render(1,320);
                Check(image.Width==320&&image.Pixels.Any(value=>value<150),"Chinese PDF pages render nonblank");
                const string note="中文批注：值得再读一次。";
                using var saved=new PdfDocument(pdf.Export([new("chinese-note",1,1,"#EDC74C",2,[new(.7,.3,.04,.04)],[],note)],[]));
                Check(saved.ReadNotes(1).Any(item=>item.Text==note),"Chinese notes survive PDF save and reopen");
            }
            bool passwordPrompt=false;
            try{using var _=new PdfDocument(Path.Combine(fixtures,"encrypted.pdf"));}
            catch(PdfPasswordRequiredException){passwordPrompt=true;}
            Check(passwordPrompt,"Password prompts use an error type, independent of UI language");
            using(var pdf=new PdfDocument(Path.Combine(fixtures,"encrypted.pdf"),"leaf-test"))
                Check(pdf.ReadOnly&&pdf.PageCount>0,"Password-protected PDFs still open read-only");

            var folder=Path.Combine(root,".qa","features",Guid.NewGuid().ToString("N"),"中文书库");Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,"中文阅读.pdf");File.Copy(Path.Combine(fixtures,"reading.pdf"),file);
            var database=Path.Combine(folder,"library.db");string id;
            using(var catalog=new Catalog(database))
            {
                catalog.Discover([new(file)]);id=catalog.Search(new(Search:"中文阅读")).Books.Single().Id;
                catalog.AddShelf("周末阅读");catalog.Metadata(id,["烹饪"],["周末阅读"],"reading",true);
                Check(catalog.Search(new(Search:"烹饪",Shelf:"周末阅读")).Total==1,"Chinese filenames, tags and shelves remain searchable");
                Check(catalog.Get(id).StatusLabel=="Reading","Library status labels are English");
            }
            using(var catalog=new Catalog(database))
                Check(catalog.Get(id).Tags.SequenceEqual(["烹饪"])&&catalog.Get(id).Shelves.SequenceEqual(["周末阅读"]),"English UI leaves existing Chinese library metadata unchanged");
        }
        else throw new ArgumentException("Unknown feature. Choose reader, titlebar, or chinese.");
        Console.WriteLine($"Verified {checks} {feature} checks in {clock.ElapsedMilliseconds} ms.");
    }
}
