using System.Text.Json;
using System.Text.Json.Serialization;

namespace Leaf.Shared;

public static class Wire
{
    public const int ProtocolMajor=1,ProtocolMinor=0,ControlBytes=256*1024,ChunkBytes=192*1024,NativeEnvelopeBytes=384*1024,UnacknowledgedChunks=4;
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,
        Converters={new JsonStringEnumConverter(allowIntegerValues:false)}
    };
}
public enum FeatureProfile { AppOnly, Bookmarks, Library, NotesExport, NotesWriteback }
public enum ClientKind { App, Extension }
public enum ErrorCode { Conflict,NotFound,AlreadyExists,SourceChanged,ReadOnly,Disconnected,UpgradeRequired,ResyncRequired,ResourceLimit,Cancelled,InvalidRequest,Forbidden,LibraryMismatch }
public sealed record ApiError(ErrorCode Code,string Message,JsonElement? Details=null);
public sealed class ProtocolException(ErrorCode code,string message,JsonElement? details=null):Exception(message)
{
    public ErrorCode Code { get; }=code;
    public JsonElement? Details { get; }=details;
}
// Kind is supplied by the host's verified connection, never a request parameter.
public sealed record ClientAccess(string ClientId,ClientKind Kind,bool LegacyWriterLease);
// DocumentId is the existing books.id. No transient IDs or path-based aliases.
public sealed record RevisionRef(string DocumentId,string RevisionId,string Sha256,long ByteLength,int PageCount,string AnchorEpochRevisionId);
public sealed record Bookmark(string DocumentId,string BookmarkId,string RevisionId,int PageIndex,string Title,string Note,long Version,bool Deleted=false,bool NeedsReview=false);
public sealed record BookmarkSnapshot(IReadOnlyList<Bookmark> Items,string EventCursor,string SnapshotToken,DateTimeOffset ExpiresAt,int? NextPage);
// Both cursor and sequence are decimal strings on the JS boundary (not JSON numbers).
public sealed record ChangeEvent(string Sequence,string DocumentId,string EntityId,string Kind,long Version);
