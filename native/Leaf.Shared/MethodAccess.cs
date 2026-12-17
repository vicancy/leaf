namespace Leaf.Shared;

// One registry controls access, recovery mode and dispatch in the production daemon.
public static class MethodAccess
{
    sealed record Rule(bool Desktop=false,bool Shared=false,bool Recovery=false,bool Automatic=false);
    static readonly IReadOnlyDictionary<string,Rule> Rules=CreateRules();
    static Dictionary<string,Rule> CreateRules()
    {
        var rules=new Dictionary<string,Rule>(StringComparer.Ordinal);
        void Add(Rule rule,params string[] methods){foreach(string method in methods)rules.Add(method,rule);}
        Add(new(Recovery:true),"daemon.status","request.cancel");
        Add(new(Desktop:true,Recovery:true),"daemon.pause","daemon.resume","daemon.stop","library.init","library.search","library.cover","settings.read","pdf.open","pdf.text","pdf.render","cleanup.cancel","copies.history","copies.cancel");
        Add(new(Desktop:true),"file.open","library.recycle","settings.scope","settings.add-folder","settings.remove-folder","index.enable","index.refresh","cleanup.scan","cleanup.folder","cleanup.review","cleanup.recycle","copies.scan","copies.review","copies.apply");
        Add(new(Shared:true,Recovery:true),"client.open","library.list","library.book","document.open","document.read","document.metadata","bookmark.list","operation.receipt","events.read","stream.ack","stream.cancel","session.close","reading.release","pdf.writeback-status","annotation.read","annotation.list","pdf.export-copy");
        Add(new(Desktop:true,Shared:true),"library.discovery");
        Add(new(Shared:true),"bookmark.create","bookmark.update","bookmark.delete","bookmark.reanchor","library.edit","document.patchMetadata","tag.create","tag.rename","tag.delete","shelf.create","shelf.rename","shelf.delete","membership.add","membership.remove","membership.move","reading.activate","reading.update","annotation.create","annotation.update","annotation.delete","annotation.reanchor");
        Add(new(Shared:true,Automatic:true),"pdf.retry");
        return rules;
    }
    static bool Allows(Rule rule,FeatureProfile profile,ClientAccess access)=>Enum.IsDefined(profile)&&Enum.IsDefined(access.Kind)
        &&(!rule.Automatic||profile==FeatureProfile.NotesWriteback)
        &&(!rule.Desktop||access.Kind==ClientKind.App&&access.DesktopLease);
    public static IReadOnlyList<string> Allowed(FeatureProfile profile,ClientAccess access)=>Rules.Where(pair=>Allows(pair.Value,profile,access)).Select(pair=>pair.Key).ToArray();
    public static bool IsShared(string method)=>Rules.TryGetValue(method,out var rule)&&rule.Shared;
    public static void Require(FeatureProfile profile,ClientAccess access,string method,bool paused=false)
    {
        if(!Rules.TryGetValue(method,out var rule)||!Allows(rule,profile,access))throw new ProtocolException(ErrorCode.Forbidden,"This method is not available to this client and library profile.");
        if(paused&&!rule.Recovery)throw new ProtocolException(ErrorCode.ReadOnly,"Library writes are paused for recovery.");
    }
}
