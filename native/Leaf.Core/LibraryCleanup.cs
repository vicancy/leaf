using System.Security.Cryptography;

namespace Leaf.Core;

public sealed record CleanupFile(Book Book,long Size,long Modified,string? Identity,string? Hash=null)
{
    public string Description=>$"{Book.Name}\n{Book.Path}\n{LibraryCleanup.SizeLabel(Size)} · {Book.StatusLabel}"+
        (Book.Favorite?" · Favorite":"")+(Book.Pages>0?$" · Page {Book.Page} of {Book.Pages}":"")+
        (Book.Tags.Count>0?$" · Tags: {string.Join(", ",Book.Tags)}":"")+
        (Book.Shelves.Count>0?$" · Collections: {string.Join(", ",Book.Shelves)}":"");
}
public sealed record DuplicateGroup(List<CleanupFile> Files)
{
    public long ExtraBytes=>Files[0].Size*(Files.Count-1);
    public string Description=>$"{Files[0].Book.Name}\n{Files.Count} identical copies · {LibraryCleanup.SizeLabel(ExtraBytes)} in extra copies";
}
public sealed record CleanupIssue(string Path,string Reason);
public sealed record DuplicateResults(List<DuplicateGroup> Groups,List<CleanupIssue> Skipped);
public sealed record CleanupProgress(string Stage,int Completed,int Total);
public sealed record CleanupRename(string Id,string From,string To);
public sealed record CleanupResult(List<string> Recycled,List<CleanupIssue> Failed,bool Cancelled,List<CleanupRename>? Renamed=null);

public static class LibraryCleanup
{
    public static string SizeLabel(long bytes)=>bytes<1024*1024?$"{bytes/1024d:N0} KB":bytes<1024L*1024*1024?$"{bytes/1024d/1024d:N1} MB":$"{bytes/1024d/1024d/1024d:N2} GB";

    public static CleanupFile Inspect(Book book)
    {
        var file=new FileInfo(book.Path);
        if(!file.Exists)throw new IOException("The file is missing.");
        // Inspect attributes before opening content: never hydrate placeholders or follow file links.
        if((file.Attributes&(FileAttributes.Offline|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0||file.LinkTarget is not null)
            throw new IOException("Cloud placeholders and linked files are skipped. Use a local, downloaded copy.");
        if(!file.Extension.Equals(".pdf",StringComparison.OrdinalIgnoreCase)||IsRecycleBinPath(file.FullName))
            throw new IOException("Choose a PDF outside the Recycle Bin.");
        return new(book,file.Length,file.LastWriteTimeUtc.Ticks,Catalog.FileIdentity(file.FullName));
    }

    public static bool IsRecycleBinPath(string path)=>path.Split(['\\','/']).Any(part=>part.Equals("$Recycle.Bin",StringComparison.OrdinalIgnoreCase));

    public static async Task<DuplicateResults> FindDuplicatesAsync(IEnumerable<Book> books,IProgress<CleanupProgress>? progress=null,CancellationToken token=default)
    {
        var source=books.DistinctBy(b=>b.Path,StringComparer.OrdinalIgnoreCase).ToList();
        var files=new List<CleanupFile>();var skipped=new List<CleanupIssue>();int done=0;
        foreach(var book in source)
        {
            token.ThrowIfCancellationRequested();
            try{files.Add(Inspect(book));}catch(Exception e)when(e is IOException or UnauthorizedAccessException){skipped.Add(new(book.Path,e.Message));}
            progress?.Report(new("Checking file sizes",++done,source.Count));
        }
        var candidates=files.GroupBy(f=>f.Size).Where(g=>g.Count()>1).SelectMany(g=>g).ToList();
        var hashed=new List<CleanupFile>();done=0;
        foreach(var file in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream=OpenChecked(file,false);
                var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
                hashed.Add(file with{Hash=hash});
            }
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){skipped.Add(new(file.Book.Path,e.Message));}
            progress?.Report(new("Comparing file contents",++done,candidates.Count));
        }
        var groups=hashed.GroupBy(f=>(f.Size,f.Hash)).Select(group=>group
            // Hard links refer to one physical file; they cannot reclaim another copy's space.
            .DistinctBy(f=>f.Identity??f.Book.Path,StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f=>f.Book.Favorite).ThenByDescending(f=>f.Book.LastOpened)
            .ThenBy(f=>f.Book.Path,StringComparer.OrdinalIgnoreCase).ToList())
            .Where(group=>group.Count>1).Select(group=>new DuplicateGroup(group)).OrderByDescending(g=>g.ExtraBytes).ToList();
        return new(groups,skipped);
    }

    static FileStream OpenChecked(CleanupFile expected,bool allowDelete)
    {
        var current=Inspect(expected.Book);
        if(current.Size!=expected.Size||current.Modified!=expected.Modified||current.Identity!=expected.Identity)
            throw new IOException("The file changed since review. Review it again before recycling.");
        var stream=new FileStream(expected.Book.Path,FileMode.Open,FileAccess.Read,allowDelete?FileShare.Read|FileShare.Delete:FileShare.Read,128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        try
        {
            current=Inspect(expected.Book);
            if(stream.Length!=expected.Size||current.Modified!=expected.Modified||current.Identity!=expected.Identity)
                throw new IOException("The file changed since review. Review it again before recycling.");
            return stream;
        }
        catch{stream.Dispose();throw;}
    }

    public static async Task<CleanupResult> RecycleAsync(Catalog catalog,IReadOnlyList<CleanupFile> selected,Action<string> recycle,
        CleanupFile? keep=null,IProgress<CleanupProgress>? progress=null,CancellationToken token=default,string? finalName=null)
    {
        var recycled=new List<string>();var failed=new List<CleanupIssue>();var renamed=new List<CleanupRename>();
        if(selected.Count==0)return new(recycled,failed,false);
        ValidateSelection(selected,keep);
        FileStream? kept=null;
        try
        {
            token.ThrowIfCancellationRequested();
            if(keep is not null)
            {
                string destination=FinalPath(keep,finalName);
                bool rename=!destination.Equals(keep.Book.Path,StringComparison.Ordinal);
                kept=rename?SafePdfPublish.OpenCleanupRename(keep):OpenChecked(keep,false);
                if(Convert.ToHexString(await SHA256.HashDataAsync(kept,token))!=keep.Hash)
                    throw new IOException("The copy to keep changed. Find duplicates again.");
                foreach(var file in selected)if(catalog.CleanupReading(file.Book.Id).Protected)
                    throw new IOException("A selected copy has saved reading data. Keep it and review the group again.");
                token.ThrowIfCancellationRequested();
                if(rename)
                {
                    catalog.RenameCleanupFile(keep,destination,path=>SafePdfPublish.Rename(kept.SafeFileHandle,path));
                    renamed.Add(new(keep.Book.Id,keep.Book.Path,destination));
                }
            }
            foreach(var file in selected)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(!catalog.Get(file.Book.Id).Path.Equals(file.Book.Path,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("This book moved since review. Review it again.");
                    using var stream=OpenChecked(file,true);
                    if(file.Hash is not null&&Convert.ToHexString(await SHA256.HashDataAsync(stream,token))!=file.Hash)
                        throw new IOException("The contents changed since review. Find duplicates again.");
                    token.ThrowIfCancellationRequested();
                    if(keep is not null)catalog.RecycleDuplicate(file,recycle);
                    else{recycle(file.Book.Path);catalog.MarkRecycled(file.Book.Id,file.Book.Path);}
                    recycled.Add(file.Book.Id);
                }
                catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
                {failed.Add(new(file.Book.Path,e.Message));}
                progress?.Report(new("Moving to Recycle Bin",recycled.Count+failed.Count,selected.Count));
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){return new(recycled,failed,true,renamed);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        {failed.Add(new(keep?.Book.Path??"",e.Message));}
        finally{kept?.Dispose();}
        return new(recycled,failed,false,renamed);
    }

    public static string FinalPath(CleanupFile keep,string? name)
    {
        if(name is null)return keep.Book.Path;
        if(string.IsNullOrWhiteSpace(name)||name!=name.Trim()||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||!name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)||name.Length>255||name.Length<=4)
            throw new ArgumentException("Enter a valid filename ending in .pdf.");
        string stem=name.Split('.')[0].TrimEnd(' ','.');
        if(new[]{"CON","PRN","AUX","NUL","CONIN$","CONOUT$"}.Contains(stem,StringComparer.OrdinalIgnoreCase)||System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(COM|LPT)[1-9¹²³]$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("Choose a filename that is not reserved by Windows.");
        return Path.Combine(keep.Book.Folder,name);
    }

    static void ValidateSelection(IReadOnlyList<CleanupFile> selected,CleanupFile? keep)
    {
        if(selected.Select(f=>f.Book.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selected.Count)
            throw new ArgumentException("Select each file only once.");
        if(keep is not null&&(keep.Hash is null||selected.Any(f=>f.Hash!=keep.Hash||f.Size!=keep.Size||
            f.Book.Path.Equals(keep.Book.Path,StringComparison.OrdinalIgnoreCase)||(f.Identity is not null&&f.Identity==keep.Identity))))
            throw new ArgumentException("Keep at least one separate, identical copy.");
    }

    public static async Task<CleanupResult> RecycleDuplicatesAsync(Catalog catalog,IReadOnlyList<DuplicateRecyclePlan> plans,Action<string> recycle,
        IProgress<CleanupProgress>? progress=null,CancellationToken token=default)
    {
        foreach(var plan in plans)ValidateSelection(plan.Selected,plan.Keep);
        var selected=plans.SelectMany(p=>p.Selected).ToList();
        var keptPaths=plans.Select(p=>p.Keep.Book.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keptIdentities=plans.Select(p=>p.Keep.Identity).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(selected.Select(f=>f.Book.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=selected.Count||
            selected.Any(f=>keptPaths.Contains(f.Book.Path)||(f.Identity is not null&&keptIdentities.Contains(f.Identity))))
            throw new ArgumentException("The folder choices conflict. Review which copies to keep.");
        var recycled=new List<string>();var failed=new List<CleanupIssue>();var renamed=new List<CleanupRename>();int done=0;
        foreach(var plan in plans)
        {
            var result=await RecycleAsync(catalog,plan.Selected,recycle,plan.Keep,token:token,finalName:plan.FinalName);
            recycled.AddRange(result.Recycled);failed.AddRange(result.Failed);
            renamed.AddRange(result.Renamed??[]);
            progress?.Report(new("Recycling duplicate groups",++done,plans.Count));
            if(result.Cancelled)return new(recycled,failed,true,renamed);
        }
        return new(recycled,failed,token.IsCancellationRequested,renamed);
    }
}
