using Leaf.Core;
using Microsoft.Data.Sqlite;

internal static class DuplicateFolderPreferencesTests
{
    public static async Task Run()
    {
        int checks=0;
        void Check(bool passed,string name){if(!passed)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        var area=Path.Combine(Path.GetTempPath(),"leaf-folder-preferences-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(area);
        var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
        try
        {
            string dbPath=Path.Combine(area,"library.db");using var catalog=new Catalog(dbPath);
            var folderA=Path.Combine(area,"原本");var folderB=Path.Combine(area,"备份");var folderC=Path.Combine(area,"Third");
            string Copy(string folder,string name,string text)
            {
                Directory.CreateDirectory(folder);var path=Path.Combine(folder,name+".pdf");File.Copy(fixture,path);File.AppendAllText(path,"\n%"+text);catalog.Discover([new(path)]);return path;
            }
            var first=Copy(folderA,"中文原本","one");Copy(folderB,"renamed-one","one");Copy(folderC,"third-one","one");
            var second=Copy(folderA,"second","two");Copy(folderA,"second-extra","two");Copy(folderB,"second-b","two");Copy(folderC,"second-c","two");
            var subset=Copy(folderA,"subset","three");Copy(folderB,"subset-b","three");
            var extra=Copy(folderA,"additional-folder","four");Copy(folderB,"four-b","four");Copy(folderC,"four-c","four");Copy(Path.Combine(area,"Fourth"),"four-d","four");
            var nested=Copy(Path.Combine(folderA,"Sub"),"nested","five");Copy(Path.Combine(folderB,"Sub"),"nested","five");
            var unique=Copy(folderB,"unique","unique content");
            var results=await LibraryCleanup.FindDuplicatesAsync(catalog.CleanupBooks());
            DuplicateGroup Group(string path)=>results.Groups.Single(g=>g.Files.Any(f=>f.Book.Path==path));
            var g1=Group(first);var g2=Group(second);var preferences=DuplicateFolderPreferences.Load(catalog);
            Check(results.Groups.Count==5&&DuplicateFolderPreferences.Combinations(results.Groups).Count(c=>c.Count==2)==1,"Different books sharing the same folder set appear as one reusable folder combination");
            Check(preferences.Plan(g1) is null,"New folder combinations require an explicit choice");
            preferences.Set(g1,folderA+Path.DirectorySeparatorChar);var plan1=preferences.Plan(g1)!;var plan2=preferences.Plan(g2)!;
            Check(plan1.Keep.Book.Path==first&&plan1.Selected.Count==2&&plan2.Selected.Count==2,"One kept-folder choice applies across different filenames and books");
            Check(plan2.Selected.All(f=>f.Book.Folder!=folderA)&&g2.Files.Count==4,"All copies inside the preferred folder remain kept");
            Check(preferences.Plan(Group(subset)) is null&&preferences.Plan(Group(extra)) is null&&preferences.Plan(Group(nested)) is null,"Subsets, additional folders and nested folders do not inherit an unrelated choice");
            var reordered=new DuplicateGroup(g1.Files.AsEnumerable().Reverse().Select(f=>f with{Book=f.Book with{Path=f.Book.Path.ToUpperInvariant().Replace('\\','/')}}).ToList());
            Check(preferences.Plan(reordered)?.Selected.Count==2,"Folder matching ignores case, path separator spelling and result order");
            Check(DuplicateFolderPreferences.FolderToRemember(g2,plan2.Selected)==folderA,"Manual file selection can learn the kept folder even when it contains two copies");
            Check(DuplicateFolderPreferences.FolderToRemember(g1,[plan1.Selected[0]]) is null&&DuplicateFolderPreferences.FolderToRemember(g1,g1.Files) is null,"Mixed keep folders and selecting every copy cannot become a folder rule");
            preferences.Save(catalog);
            using(var reopened=new Catalog(dbPath))
            {
                var loaded=DuplicateFolderPreferences.Load(reopened);
                Check(loaded.Plan(g2)?.Keep.Book.Folder==folderA,"Folder preferences survive closing and reopening the SQLite catalog");
                loaded.Set(g1,folderB);loaded.Save(reopened);
            }
            preferences=DuplicateFolderPreferences.Load(catalog);
            Check(preferences.Plan(g2)?.Keep.Book.Folder==folderB,"Changing a preference updates all matching book groups");
            preferences.Set(g1,null);preferences.Save(catalog);
            Check(DuplicateFolderPreferences.Load(catalog).Plan(g2) is null,"Choose manually clears the saved folder choice");
            preferences.Set(g1,folderA);plan1=preferences.Plan(g1)!;plan2=preferences.Plan(g2)!;
            bool rejected=false;
            var reversedPlan=new DuplicateRecyclePlan(plan1.Selected[0],[plan1.Keep]);
            try{await LibraryCleanup.RecycleDuplicatesAsync(catalog,[plan1,reversedPlan],_=>throw new Exception("Must not recycle"));}catch(ArgumentException){rejected=true;}
            Check(rejected&&g1.Files.All(f=>File.Exists(f.Book.Path)),"Conflicting batch choices are rejected before any file moves");
            var destination=Path.Combine(area,"test-recycle");Directory.CreateDirectory(destination);
            void Recycle(string path)=>File.Move(path,Path.Combine(destination,Path.GetFileName(path)));
            File.AppendAllText(plan2.Keep.Book.Path,"\n%changed after review");
            var outcome=await LibraryCleanup.RecycleDuplicatesAsync(catalog,[plan1,plan2],Recycle);
            Check(outcome.Recycled.Count==2&&outcome.Failed.Count==1&&File.Exists(plan1.Keep.Book.Path)&&plan1.Selected.All(f=>!File.Exists(f.Book.Path)),"A batch recycles only the approved extra copies and retains the first group's keeper");
            Check(g2.Files.All(f=>File.Exists(f.Book.Path))&&File.Exists(unique),"A changed keeper leaves its whole group untouched without affecting unrelated books");
            Check(catalog.WebSearch(new()).Books.All(b=>!plan1.Selected.Any(f=>f.Book.Id==b.Id)),"Batch recycling updates the actual library records");
            preferences.Set(Group(subset),folderA);preferences.Set(Group(extra),folderA);
            var plan3=preferences.Plan(Group(subset))!;var plan4=preferences.Plan(Group(extra))!;
            using(var cancellation=new CancellationTokenSource())
            {
                var cancelled=await LibraryCleanup.RecycleDuplicatesAsync(catalog,[plan3,plan4],path=>{Recycle(path);cancellation.Cancel();},token:cancellation.Token);
                Check(cancelled.Cancelled&&cancelled.Recycled.Count==1&&plan4.Selected.All(f=>File.Exists(f.Book.Path))&&File.Exists(plan3.Keep.Book.Path),"Cancelling a batch keeps completed results and leaves later groups untouched");
            }
            Console.WriteLine($"Verified {checks} folder-preference checks using temporary SQLite and synthetic PDFs.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if(Path.GetFullPath(area).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(area,true);
        }
    }
}
