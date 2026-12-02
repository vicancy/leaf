namespace Leaf.Core;

public sealed record WebCleanupCopy(string Id,string Name,string Path,string Folder,long Size,string Description,CleanupReadingData? Reading=null);
public sealed record WebDuplicateGroup(string Id,List<WebCleanupCopy> Files,List<string> Folders,string? KeepFolder,List<string> Selected);
public sealed record WebDuplicateScan(string Id,List<WebDuplicateGroup> Groups,List<CleanupIssue> Skipped);
public sealed record WebDuplicateChoice(string GroupId,List<string> Selected,string? KeepId=null,string? FinalName=null);
public sealed record WebCleanupReview(string Id,List<WebCleanupPlan> Plans,int Count,long Bytes);
public sealed record WebCleanupPlan(WebCleanupCopy Keep,List<WebCleanupCopy> Selected,List<WebCleanupCopy> Retained,string FinalPath);

// The web UI sends IDs only. File identities, hashes and the reviewed plan stay in the host.
public sealed class WebCleanupSession(Catalog catalog,Action<string> recycle):IDisposable
{
    readonly object _gate=new();
    CancellationTokenSource? _cancel;
    string? _scanId,_reviewId;
    DuplicateResults? _scan;
    List<DuplicateRecyclePlan>? _plans;
    bool _disposed;
    public Task CurrentTask {get;private set;}=Task.CompletedTask;

    WebCleanupCopy Copy(CleanupFile file)=>new(file.Book.Id,file.Book.Name,file.Book.Path,file.Book.Folder,file.Size,file.Description,catalog.CleanupReading(file.Book.Id));
    void Idle(){if(_disposed)throw new ObjectDisposedException(nameof(WebCleanupSession));if(!CurrentTask.IsCompleted)throw new InvalidOperationException("A cleanup operation is still running.");}
    void RequireScan(string scanId){Idle();if(_scan is null||scanId!=_scanId)throw new InvalidOperationException("These results have expired. Find duplicates again.");}
    DuplicateGroup Group(string id)=>int.TryParse(id,out var index)&&index>=0&&index<_scan!.Groups.Count?_scan.Groups[index]:throw new ArgumentException("Unknown duplicate group.");
    WebDuplicateScan Snapshot()
    {
        var preferences=DuplicateFolderPreferences.Load(catalog);
        return new(_scanId!,_scan!.Groups.Select((group,index)=>new WebDuplicateGroup(index.ToString(),group.Files.Select(Copy).ToList(),
            DuplicateFolderPreferences.Folders(group),preferences.PreferredFolder(group),preferences.Plan(group)?.Selected.Select(f=>f.Book.Id).ToList()??[])).ToList(),_scan.Skipped);
    }
    public Task<WebDuplicateScan> ScanAsync(IProgress<CleanupProgress>? progress=null)
    {
        lock(_gate)
        {
            Idle();_scan=null;_scanId=null;_plans=null;_reviewId=null;_cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            var task=Task.Run(async()=>
            {
                var result=await LibraryCleanup.FindDuplicatesAsync(catalog.CleanupBooks(),progress,token);
                lock(_gate){token.ThrowIfCancellationRequested();_scan=result;_scanId=Guid.NewGuid().ToString("N");return Snapshot();}
            });
            CurrentTask=task;return task;
        }
    }
    public WebDuplicateScan SetFolder(string scanId,string groupId,string? folder)
    {
        lock(_gate)
        {
            RequireScan(scanId);var preferences=DuplicateFolderPreferences.Load(catalog);preferences.Set(Group(groupId),folder);preferences.Save(catalog);
            _plans=null;_reviewId=null;return Snapshot();
        }
    }
    public WebCleanupReview Review(string scanId,IReadOnlyList<WebDuplicateChoice> choices)
    {
        lock(_gate)
        {
            RequireScan(scanId);_plans=null;_reviewId=null;
            if(choices.Select(c=>c.GroupId).Distinct().Count()!=choices.Count)throw new ArgumentException("Select each group only once.");
            var plans=new List<DuplicateRecyclePlan>();
            foreach(var choice in choices)
            {
                var group=Group(choice.GroupId);var ids=choice.Selected.ToHashSet(StringComparer.Ordinal);
                if(ids.Count==0)continue;
                if(ids.Count!=choice.Selected.Count||ids.Count>=group.Files.Count||ids.Any(id=>group.Files.All(f=>f.Book.Id!=id)))
                    throw new ArgumentException("Select copies from these results and keep at least one copy per group.");
                var retained=group.Files.Where(f=>!ids.Contains(f.Book.Id)).ToList();
                var keep=choice.KeepId is null?retained[0]:retained.SingleOrDefault(f=>f.Book.Id==choice.KeepId)??throw new ArgumentException("The named keeper must be one of the retained copies.");
                var selected=group.Files.Where(f=>ids.Contains(f.Book.Id)).ToList();
                if(selected.Any(f=>catalog.CleanupReading(f.Book.Id).Protected))throw new InvalidOperationException("A selected copy has saved notes, bookmarks or reading data. Keep it and review the group again.");
                string destination=LibraryCleanup.FinalPath(keep,choice.FinalName);catalog.ValidateCleanupName(keep,destination);
                plans.Add(new(keep,selected,choice.FinalName,retained));
            }
            if(plans.Count==0)throw new ArgumentException("Choose at least one copy to recycle.");
            var destinations=plans.Select(p=>LibraryCleanup.FinalPath(p.Keep,p.FinalName)).ToList();
            if(destinations.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=destinations.Count)throw new ArgumentException("Two retained files would have the same final path. Choose different names.");
            _plans=plans;_reviewId=Guid.NewGuid().ToString("N");
            return new(_reviewId,plans.Select(p=>new WebCleanupPlan(Copy(p.Keep),p.Selected.Select(Copy).ToList(),p.Retained!.Select(Copy).ToList(),LibraryCleanup.FinalPath(p.Keep,p.FinalName))).ToList(),
                plans.Sum(p=>p.Selected.Count),plans.Sum(p=>p.Selected.Sum(f=>f.Size)));
        }
    }
    public Task<CleanupResult> RecycleAsync(string reviewId,IProgress<CleanupProgress>? progress=null)
    {
        lock(_gate)
        {
            Idle();if(_plans is null||reviewId!=_reviewId)throw new InvalidOperationException("Review the selected copies before recycling.");
            var plans=_plans;_plans=null;_reviewId=null;_scan=null;_scanId=null;_cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            var task=Task.Run(()=>LibraryCleanup.RecycleDuplicatesAsync(catalog,plans,recycle,progress,token));CurrentTask=task;return task;
        }
    }
    public void Cancel(){lock(_gate)_cancel?.Cancel();}
    public void Dispose(){lock(_gate){_disposed=true;_cancel?.Cancel();} }
}
