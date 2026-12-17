using Leaf.Core;
using Leaf.Shared;
using System.Text.Json;

// Seed through real commands, revision anchors and foreground reading leases.
internal static class LibraryTestData
{
    static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,Wire.Json);
    public static JsonElement Send(this Catalog catalog,string method,object payload)
    {
        var client=catalog.OpenSharedClient("App");
        var fields=Json(payload).EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.Clone());
        fields["operationId"]=Json(Guid.NewGuid().ToString("N"));
        fields["writerEpoch"]=Json(client.WriterEpoch);
        var receipt=method.StartsWith("bookmark.")?catalog.SharedBookmarkCommand(client,method,Json(fields)):catalog.LibraryCommand(client,method,Json(fields));
        if(!receipt.GetProperty("ok").GetBoolean())throw new Exception(receipt.ToString());
        return receipt.GetProperty("value");
    }
    public static void SetMetadata(this Catalog catalog,string id,string[] tags,string[] shelves,string status,bool favorite)
    {
        var library=catalog.WebSearch(new());
        foreach(string tag in tags)
        {
            string targetId=library.Tags.FirstOrDefault(t=>t.Name==tag)?.Id??catalog.Send("tag.create",new{name=tag}).GetProperty("id").GetString()!;
            catalog.Send("membership.add",new{documentId=id,kind="tag",targetId});
        }
        foreach(string shelf in shelves)
        {
            string targetId=library.Shelves.FirstOrDefault(t=>t.Name==shelf)?.Id??catalog.Send("shelf.create",new{name=shelf}).GetProperty("id").GetString()!;
            catalog.Send("membership.add",new{documentId=id,kind="shelf",targetId});
        }
        catalog.Send("document.patchMetadata",new{documentId=id,expectedVersion=catalog.WebGet(id).MetadataVersion,changes=new{status,favorite}});
    }
    public static void SetPage(this Catalog catalog,string documentId,int page)
    {
        var revision=catalog.CaptureRevision(documentId).Revision;
        var leaseId=Json(catalog.ActivateReading("reader",documentId,revision.RevisionId)).GetProperty("leaseId").GetString()!;
        var saved=Json(catalog.UpdateReading("reader",Json(new{documentId,leaseId,pageIndex=page-1,pageOffset=0,sequence=1})));
        if(!saved.GetProperty("accepted").GetBoolean())throw new Exception("Failed to set reading position");
        catalog.ReleaseReading("reader",documentId,leaseId);
    }
    public static void BookmarkPage(this Catalog catalog,string documentId,int page,string title,string note)
    {
        var revisionId=catalog.CaptureRevision(documentId).Revision.RevisionId;
        catalog.Send("bookmark.create",new{documentId,revisionId,pageIndex=page-1,title,note});
    }
}
