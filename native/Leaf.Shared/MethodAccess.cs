namespace Leaf.Shared;

// One registry controls access, recovery mode and dispatch in the production daemon.
public static class MethodAccess
{
    sealed record Rule(FeatureProfile Minimum=FeatureProfile.AppOnly,FeatureProfile? Before=null,bool AppOnly=false,bool WriterOnly=false,FeatureProfile? SharedFrom=null,bool Recovery=false);
    static readonly IReadOnlyDictionary<string,Rule> Rules=CreateRules();
    static Dictionary<string,Rule> CreateRules()
    {
        var rules=new Dictionary<string,Rule>(StringComparer.Ordinal);
        void Add(Rule rule,params string[] methods){foreach(string method in methods)rules.Add(method,rule);}
        Add(new(Recovery:true),"daemon.status","request.cancel");
        Add(new(AppOnly:true,WriterOnly:true,Recovery:true),"daemon.pause","daemon.resume","daemon.stop","library.init","library.search","library.cover","settings.read");
        Add(new(Before:FeatureProfile.Bookmarks,AppOnly:true,WriterOnly:true,Recovery:true),"bookmarks.read");
        Add(new(Before:FeatureProfile.NotesExport,AppOnly:true,WriterOnly:true,Recovery:true),"draft.read","pdf.export");
        Add(new(AppOnly:true,WriterOnly:true,Recovery:true),"pdf.open","pdf.text","pdf.notes","pdf.render");
        Add(new(AppOnly:true,WriterOnly:true,SharedFrom:FeatureProfile.Library),"library.discovery");
        Add(new(AppOnly:true,WriterOnly:true),"file.open","library.recycle","settings.scope","settings.add-folder","settings.remove-folder","index.enable","index.refresh","cleanup.scan","cleanup.folder","cleanup.review","cleanup.recycle");
        Add(new(AppOnly:true,WriterOnly:true,Recovery:true),"cleanup.cancel");
        Add(new(FeatureProfile.NotesExport,AppOnly:true,WriterOnly:true),"copies.scan","copies.review","copies.apply");
        Add(new(FeatureProfile.NotesExport,AppOnly:true,WriterOnly:true,Recovery:true),"copies.history","copies.cancel");
        Add(new(Before:FeatureProfile.Library,AppOnly:true,WriterOnly:true),"library.commit","library.progress");
        Add(new(Before:FeatureProfile.Bookmarks,AppOnly:true,WriterOnly:true),"bookmarks.write");
        Add(new(Before:FeatureProfile.NotesExport,AppOnly:true,WriterOnly:true),"draft.write","pdf.save","pdf.save-copy");
        Add(new(FeatureProfile.Bookmarks,SharedFrom:FeatureProfile.Bookmarks,Recovery:true),"client.open","library.list","document.open","document.read","bookmark.list","operation.receipt","events.read","stream.ack","stream.cancel","session.close","migration.review","migration.raw");
        Add(new(FeatureProfile.Bookmarks,SharedFrom:FeatureProfile.Bookmarks),"bookmark.create","bookmark.update","bookmark.delete","bookmark.reanchor","document.associate","migration.resolve","migration.import","migration.upload.begin","migration.upload.chunk","migration.upload.finish","migration.upload.cancel");
        Add(new(FeatureProfile.Library,SharedFrom:FeatureProfile.Library,Recovery:true),"library.book","document.metadata","reading.release");
        Add(new(FeatureProfile.Library,SharedFrom:FeatureProfile.Library),"library.edit","document.patchMetadata","tag.create","tag.rename","tag.delete","shelf.create","shelf.rename","shelf.delete","membership.add","membership.remove","membership.move","reading.activate","reading.update","library.resolveImport");
        Add(new(FeatureProfile.NotesExport,SharedFrom:FeatureProfile.NotesExport,Recovery:true),"pdf.writeback-status","annotation.read","annotation.list","pdf.export-copy");
        Add(new(FeatureProfile.NotesExport,SharedFrom:FeatureProfile.NotesExport),"annotation.create","annotation.update","annotation.delete","annotation.reanchor");
        Add(new(FeatureProfile.NotesWriteback,SharedFrom:FeatureProfile.NotesWriteback),"pdf.retry");
        return rules;
    }
    static bool Allows(Rule rule,FeatureProfile profile,ClientAccess access)=>Enum.IsDefined(profile)&&Enum.IsDefined(access.Kind)
        &&profile>=rule.Minimum&&!(rule.Before is {} before&&profile>=before)
        &&(!rule.AppOnly||access.Kind==ClientKind.App)&&(!rule.WriterOnly||access.LegacyWriterLease);
    public static IReadOnlyList<string> Allowed(FeatureProfile profile,ClientAccess access)=>Rules.Where(pair=>Allows(pair.Value,profile,access)).Select(pair=>pair.Key).ToArray();
    public static bool IsShared(FeatureProfile profile,string method)=>Rules.TryGetValue(method,out var rule)&&rule.SharedFrom is {} minimum&&profile>=minimum;
    public static void Require(FeatureProfile profile,ClientAccess access,string method,bool paused=false)
    {
        if(!Rules.TryGetValue(method,out var rule)||!Allows(rule,profile,access))throw new ProtocolException(ErrorCode.Forbidden,"This method is not available to this client and library profile.");
        if(paused&&!rule.Recovery)throw new ProtocolException(ErrorCode.ReadOnly,"Library writes are paused for recovery.");
    }
}
