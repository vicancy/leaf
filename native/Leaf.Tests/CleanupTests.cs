using Leaf.Core;
using Microsoft.Data.Sqlite;
using System.Runtime.InteropServices;

internal static class CleanupTests
{
    public static async Task Run()
    {
        int checks=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
        var area=Path.Combine(Path.GetTempPath(),"leaf-cleanup-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(area);
        var fixture=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../native/Leaf.Tests/Fixtures/reading.pdf"));
        try
        {
            using var catalog=new Catalog(Path.Combine(area,"library.db"));
            string Copy(string relative,string tail="")
            {
                string path=Path.Combine(area,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path,File.ReadAllBytes(fixture));if(tail.Length>0)File.AppendAllText(path,tail);
                catalog.Discover([new(path)]);return path;
            }
            Book Book(string path)=>catalog.FindPath(path)!;
            var a=Copy("原本\\中文.pdf","\n%aa");var b=Copy("备份\\Different name.pdf","\n%aa");var c=Copy("Other\\中文.pdf","\n%bb");
            var third=Copy("Third\\Third.pdf","\n%aa");
            var missing=Copy("missing.pdf");File.Delete(missing);
            var offline=Copy("cloud.pdf","\n%aa");File.SetAttributes(offline,File.GetAttributes(offline)|FileAttributes.Offline);
            catalog.SetMetadata(Book(a).Id,["中文"],["Keep reading"],"reading",true);catalog.SetPage(Book(a).Id,2);
            var found=await LibraryCleanup.FindDuplicatesAsync(catalog.CleanupBooks());
            Check(found.Groups.Count==1&&found.Groups[0].Files.Count==3,"Renamed copies group by actual contents, while same-name and same-size differences stay separate");
            Check(found.Groups[0].Files[0].Book.Path==a&&found.Groups[0].Files[0].Description.Contains("Page 2 of 2"),"Review exposes favorite, reading position, tags and the full Unicode path");
            Check(found.Skipped.Count==2&&found.Skipped.Any(f=>f.Path==offline)&&found.Skipped.Any(f=>f.Path==missing),"Missing and cloud-only files are explicitly skipped");
            Check(File.GetAttributes(offline).HasFlag(FileAttributes.Offline),"Duplicate comparison does not hydrate the cloud placeholder");
            var group=found.Groups[0];var keep=group.Files.Single(f=>f.Book.Path==a);var target=group.Files.Single(f=>f.Book.Path==b);var extra=group.Files.Single(f=>f.Book.Path==third);
            bool rejected=false;try{await LibraryCleanup.RecycleAsync(catalog,[keep],_=>throw new Exception("Must not delete"),keep);}catch(ArgumentException){rejected=true;}
            Check(rejected&&File.Exists(a),"A duplicate cleanup cannot include its only retained copy");
            File.AppendAllText(a,"\n%changed");
            var changedKeeper=await LibraryCleanup.RecycleAsync(catalog,[target],_=>throw new Exception("Must not delete"),keep);
            Check(changedKeeper.Failed.Count==1&&File.Exists(b),"A changed keeper blocks duplicate recycling");
            File.WriteAllBytes(a,File.ReadAllBytes(b));File.SetLastWriteTimeUtc(a,new DateTime(keep.Modified,DateTimeKind.Utc));
            File.WriteAllBytes(b,File.ReadAllBytes(c));File.SetLastWriteTimeUtc(b,new DateTime(target.Modified,DateTimeKind.Utc));
            var changedTarget=await LibraryCleanup.RecycleAsync(catalog,[target],_=>throw new Exception("Must not delete"),keep);
            Check(changedTarget.Failed.Count==1&&File.Exists(b),"Content changes are caught even when size and timestamp are unchanged");
            File.WriteAllBytes(b,File.ReadAllBytes(a));File.SetLastWriteTimeUtc(b,new DateTime(target.Modified,DateTimeKind.Utc));
            var recycledFolder=Path.Combine(area,"test-recycle");Directory.CreateDirectory(recycledFolder);
            var partial=await LibraryCleanup.RecycleAsync(catalog,[target,extra],path=>
            {
                if(path==third)throw new IOException("Synthetic locked file");File.Move(path,Path.Combine(recycledFolder,Path.GetFileName(path)));
            },keep);
            Check(partial.Recycled.SequenceEqual([target.Book.Id])&&partial.Failed.Count==1&&!File.Exists(b)&&File.Exists(a)&&File.Exists(third),"Partial failures preserve the keeper and failed file while reporting the recycled copy");
            Check(catalog.WebSearch(new()).Books.All(book=>book.Id!=target.Book.Id)&&catalog.WebSearch(new(Scope:"missing")).Books.All(book=>book.Id!=target.Book.Id),"Recycled records leave all book and missing-file views");
            Check(catalog.WebSearch(new()).Total==5&&catalog.Folders().All(f=>f.Path!=Path.GetDirectoryName(b)),"Library totals and folder counts omit recycled records");
            var volume=Path.GetPathRoot(area)!;
            catalog.ApplyNtfsIndex(volume,[new(a,keep.Identity!,0),new(b,target.Identity!,0),new(third,extra.Identity!,0),new(Path.Combine(volume,"$Recycle.Bin","user","$Rtest.pdf"),"recycled-test",0)],[area,Path.Combine(volume,"$Recycle.Bin")],[]);
            Check(catalog.Get(target.Book.Id).Missing&&!catalog.WebSearch(new()).Books.Any(book=>book.Id==target.Book.Id||book.Folder.Contains("$Recycle.Bin")),"Stale NTFS snapshots cannot resurrect recycled files or import the Recycle Bin");
            File.Move(Path.Combine(recycledFolder,Path.GetFileName(b)),b);catalog.Discover([new(b)]);
            Check(catalog.WebSearch(new()).Books.Any(book=>book.Id==target.Book.Id),"Opening a restored PDF returns the same record to the library");
            Check(catalog.Get(keep.Book.Id).Tags.SequenceEqual(["中文"])&&catalog.Get(keep.Book.Id).Page==2,"Cleanup preserves the retained copy's metadata and progress");
            using(var cancellation=new CancellationTokenSource())
            {
                var first=Copy("cancel-first.pdf");var second=Copy("cancel-second.pdf");
                var interrupted=await LibraryCleanup.RecycleAsync(catalog,[LibraryCleanup.Inspect(Book(first)),LibraryCleanup.Inspect(Book(second))],path=>
                {File.Move(path,Path.Combine(recycledFolder,Path.GetFileName(path)));cancellation.Cancel();},token:cancellation.Token);
                Check(interrupted.Cancelled&&interrupted.Recycled.Count==1&&!File.Exists(first)&&File.Exists(second),"Cancellation between files preserves completed results and leaves remaining files intact");
            }
            using(var cancellation=new CancellationTokenSource())
            {
                cancellation.Cancel();
                var cancelled=await LibraryCleanup.RecycleAsync(catalog,[LibraryCleanup.Inspect(Book(c))],_=>throw new Exception("Must not delete"),token:cancellation.Token);
                Check(cancelled.Cancelled&&cancelled.Recycled.Count==0&&File.Exists(c),"Cancelling before recycling leaves files untouched");
                bool scanCancelled=false;try{await LibraryCleanup.FindDuplicatesAsync(catalog.CleanupBooks(),token:cancellation.Token);}catch(OperationCanceledException){scanCancelled=true;}
                Check(scanCancelled,"Duplicate comparison supports cancellation");
            }
            // Catalog cleanup must not inherit the normal UI's 10,000-row query cap.
            using(var db=new SqliteConnection($"Data Source={Path.Combine(area,"library.db")}"))
            {
                db.Open();using var command=db.CreateCommand();command.CommandText="""
                    WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<10001)
                    INSERT INTO documents(id,title,added_at) SELECT 'bulk-'||x,x||'.pdf',1 FROM n;
                    INSERT INTO document_locations(id,document_id,kind,local_path,path_key,file_name,folder,availability)
                    SELECT id,id,'local_file','Z:\bulk\'||title,id,title,'Z:\bulk','available' FROM documents WHERE id LIKE 'bulk-%';
                    UPDATE documents SET preferred_location_id=id WHERE id LIKE 'bulk-%';
                    """;command.ExecuteNonQuery();
            }
            Check(catalog.CleanupBooks().Count>10000,"Cleanup covers the whole saved library, beyond the visible page limit");
            if(OperatingSystem.IsWindows())
            {
                var native=Copy("shell-"+Guid.NewGuid().ToString("N")+".pdf");
                var original=File.ReadAllBytes(native);
                var actual=await LibraryCleanup.RecycleAsync(catalog,[LibraryCleanup.Inspect(Book(native))],RecycleBin.Move);
                Check(actual.Recycled.Count==1&&!File.Exists(native),"Windows Shell actually moves the synthetic PDF to the Recycle Bin");
                // Read the actual recycled item and restore only this test's uniquely named PDF.
                Exception? shellError=null;bool restored=false;
                var thread=new Thread(()=>
                {
                    if(!OperatingSystem.IsWindows())return;
                    dynamic? shell=null;
                    try
                    {
                        shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
                        dynamic bin=shell!.NameSpace(10);dynamic items=bin.Items();
                        for(int i=0;i<items.Count;i++)
                        {
                            dynamic item=items.Item(i);
                            if(!string.Equals((string)item.Name,Path.GetFileName(native),StringComparison.OrdinalIgnoreCase))continue;
                            string recycledPath=(string)item.Path;
                            if(!File.ReadAllBytes(recycledPath).SequenceEqual(original))throw new Exception("Recycled PDF bytes differ");
                            shell.NameSpace(area).MoveHere(item,4|16|1024);restored=true;break;
                        }
                    }
                    catch(Exception e){shellError=e;}
                    finally{if(shell is not null)Marshal.FinalReleaseComObject(shell);}
                });thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
                if(shellError is not null)throw shellError;
                Check(restored&&File.Exists(native)&&File.ReadAllBytes(native).SequenceEqual(original),"The actual recycled PDF is readable and can be restored intact by Windows");
            }
            Console.WriteLine($"Verified {checks} cleanup checks using temporary SQLite and synthetic PDFs.");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            // The generated test directory is the only recursive cleanup target.
            if(Path.GetFullPath(area).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))Directory.Delete(area,true);
        }
    }
}
