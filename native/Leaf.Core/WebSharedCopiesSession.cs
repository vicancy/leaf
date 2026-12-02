using System.Security.Cryptography;
namespace Leaf.Core;

public sealed record SharedCopyGroup(string Id,string Match,List<WebCleanupCopy> Files);
public sealed record SharedCopyScan(string Id,List<SharedCopyGroup> Groups,List<CleanupIssue> Skipped);
public sealed record SharedCopyChoice(string GroupId,string PrimaryId);
public sealed record SharedCopyReview(string Id,List<CopyMergePreview> Plans,List<CleanupIssue> Skipped);
public sealed record SharedCopyResult(List<string> Linked,List<CleanupIssue> Failed,bool Cancelled);

public sealed class WebSharedCopiesSession(Catalog catalog):IDisposable
{
    readonly object _gate=new();CancellationTokenSource? _cancel;
    SharedCopyScan? _scan;List<CopyMergePlan>? _plans;string? _review;bool _disposed;
    public Task CurrentTask {get;private set;}=Task.CompletedTask;
    void Idle(){if(_disposed)throw new ObjectDisposedException(nameof(WebSharedCopiesSession));if(!CurrentTask.IsCompleted)throw new InvalidOperationException("Wait for the current comparison to finish.");}
    public Task<SharedCopyScan> Scan(bool includeAnnotated,IProgress<CleanupProgress>? progress=null)
    {
        lock(_gate)
        {
            Idle();if(!catalog.NotesEnabled)throw new InvalidOperationException("Upgrade this library to shared Notes before sharing records.");
            _scan=null;_plans=null;_review=null;_cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            var task=Task.Run(()=>
            {
                var rows=new List<(Book Book,string Hash,string Signature)>();var skipped=new List<CleanupIssue>();var signatures=new Dictionary<string,string>();
                var inspected=new List<CleanupFile>();
                foreach(var book in catalog.CleanupBooks())
                {
                    token.ThrowIfCancellationRequested();
                    try{inspected.Add(LibraryCleanup.Inspect(book));}catch(Exception e)when(e is IOException or UnauthorizedAccessException){skipped.Add(new(book.Path,e.Message));}
                }
                var books=(includeAnnotated?inspected:inspected.GroupBy(file=>file.Size).Where(group=>group.Count()>1).SelectMany(group=>group)).Select(file=>file.Book).ToList();int done=0;
                foreach(var book in books)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        LibraryCleanup.Inspect(book);using var stream=new FileStream(book.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                        if(stream.Length>Leaf.Shared.DaemonWire.ContentBytes)throw new InvalidOperationException("This PDF exceeds the shared reader's size limit.");
                        byte[] bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);string hash=Convert.ToHexString(SHA256.HashData(bytes));
                        if(!signatures.TryGetValue(hash,out var signature)){signature=includeAnnotated?Catalog.PageSignature(bytes,token):hash;signatures[hash]=signature;}
                        rows.Add((book,hash,signature));
                    }
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or PdfPasswordRequiredException or ArgumentException){skipped.Add(new(book.Path,e.Message));}
                    progress?.Report(new(includeAnnotated?"Comparing pages without annotations":"Comparing PDF copies",++done,books.Count));
                }
                var groups=rows.GroupBy(row=>row.Signature).Where(group=>group.Count()>1).Select((group,index)=>new SharedCopyGroup(index.ToString(),group.Select(row=>row.Hash).Distinct().Count()==1?"exact":"pages",group.Select(row=>new WebCleanupCopy(row.Book.Id,row.Book.Name,row.Book.Path,row.Book.Folder,row.Book.Size,"PDF",catalog.CleanupReading(row.Book.Id))).ToList())).ToList();
                lock(_gate){token.ThrowIfCancellationRequested();return _scan=new(Guid.NewGuid().ToString("N"),groups,skipped);}
            },token);CurrentTask=task;return task;
        }
    }
    public Task<SharedCopyReview> Review(string scanId,IReadOnlyList<SharedCopyChoice> choices)
    {
        lock(_gate)
        {
            Idle();if(_scan?.Id!=scanId)throw new InvalidOperationException("Compare these copies again before sharing records.");
            if(choices.Count==0||choices.Select(c=>c.GroupId).Distinct().Count()!=choices.Count)throw new ArgumentException("Choose each group once.");
            var scan=_scan;_plans=null;_review=null;
            _cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            var task=Task.Run(()=>
            {
                var plans=new List<CopyMergePlan>();var skipped=new List<CleanupIssue>();
                foreach(var choice in choices)
                {
                    var group=scan.Groups.SingleOrDefault(g=>g.Id==choice.GroupId)??throw new ArgumentException("Unknown copy group.");
                    token.ThrowIfCancellationRequested();
                    try{plans.Add(catalog.PrepareCopyMerge(group.Files.Select(f=>f.Id).ToList(),choice.PrimaryId,token));}
                    catch(Exception e)when(e is IOException or InvalidOperationException or ArgumentException or Leaf.Shared.ProtocolException){skipped.Add(new(group.Files[0].Path,e.Message));}
                }
                lock(_gate){token.ThrowIfCancellationRequested();_plans=plans;_review=Guid.NewGuid().ToString("N");return new SharedCopyReview(_review,plans.Select(p=>p.Preview).ToList(),skipped);}
            });CurrentTask=task;return task;
        }
    }
    public Task<SharedCopyResult> Apply(string reviewId,IReadOnlyDictionary<string,string> choices)
    {
        lock(_gate)
        {
            Idle();if(_plans is null||_review!=reviewId)throw new InvalidOperationException("Review the shared records first.");
            var plans=_plans;_plans=null;_review=null;_scan=null;_cancel?.Dispose();_cancel=new();var token=_cancel.Token;
            var task=Task.Run(()=>
            {
                var linked=new List<string>();var failed=new List<CleanupIssue>();
                foreach(var plan in plans)
                {
                    if(token.IsCancellationRequested)break;
                    try{catalog.ApplyCopyMerge(plan,choices);linked.Add(plan.Preview.PrimaryId);}
                    catch(Exception e)when(e is IOException or InvalidOperationException or ArgumentException or Leaf.Shared.ProtocolException or Microsoft.Data.Sqlite.SqliteException){failed.Add(new(plan.Preview.Paths[0],e.Message));}
                }
                return new SharedCopyResult(linked,failed,token.IsCancellationRequested);
            });CurrentTask=task;return task;
        }
    }
    public void Cancel(){lock(_gate)_cancel?.Cancel();}
    public void Dispose(){lock(_gate){_disposed=true;_cancel?.Cancel();}}
}
