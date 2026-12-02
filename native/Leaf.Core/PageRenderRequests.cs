namespace Leaf.Core;

// Reserve before fetching so a cancellation cannot race ahead of registration.
public sealed class PageRenderRequests:IDisposable
{
    readonly object _gate=new();
    readonly Dictionary<string,CancellationTokenSource> _pending=new();
    public string Register()
    {
        lock(_gate){var id=Guid.NewGuid().ToString("N");_pending.Add(id,new());return id;}
    }
    public async Task<T> Run<T>(string id,Func<CancellationToken,Task<T>> work)
    {
        CancellationToken token;
        lock(_gate)
        {
            if(!_pending.TryGetValue(id,out var source))throw new OperationCanceledException();
            token=source.Token;
        }
        try{token.ThrowIfCancellationRequested();return await work(token);}
        finally{Finish(id,false);}
    }
    public void Cancel(string id)=>Finish(id,true);
    void Finish(string id,bool cancel)
    {
        CancellationTokenSource? source;
        lock(_gate){if(!_pending.Remove(id,out source))return;}
        if(cancel)source.Cancel();
        source.Dispose();
    }
    public void CancelAll()
    {
        CancellationTokenSource[] sources;
        lock(_gate){sources=_pending.Values.ToArray();_pending.Clear();}
        foreach(var source in sources){source.Cancel();source.Dispose();}
    }
    public void Dispose()=>CancelAll();
}
