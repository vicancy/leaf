using Leaf.Shared;
using System.Security.Cryptography;
using System.Text;

namespace Leaf.Core;

// Two bounded uploads across the service. Connection ownership prevents a
// reconnect or another tab from consuming an unfinished source snapshot.
public sealed class BookmarkUpload
{
    sealed record Upload(string Client,string Source,string LegacyId,string Hash,byte[] Bytes)
    {public int Written;public long LastUse=Environment.TickCount64;}
    readonly Dictionary<string,Upload> _uploads=new();readonly object _gate=new();
    public object Begin(string client,string source,string legacyId,int length,string hash)
    {
        if(length is <1 or >4*1024*1024||source.Length is <1 or >120||legacyId.Length is <1 or >2000||hash.Length!=64)throw new ProtocolException(ErrorCode.ResourceLimit,"Bookmark imports support source snapshots up to 4 MiB. The original browser data is retained.");
        lock(_gate)
        {
            foreach(var old in _uploads.Where(p=>Environment.TickCount64-p.Value.LastUse>120000).Select(p=>p.Key).ToArray())_uploads.Remove(old);
            if(_uploads.Count>=2||_uploads.Values.Any(u=>u.Client==client))throw new ProtocolException(ErrorCode.ResourceLimit,"Another bookmark import is still pending.");
            string id=Guid.NewGuid().ToString("N");_uploads[id]=new(client,source,legacyId,hash,new byte[length]);return new{uploadId=id};
        }
    }
    Upload Owned(string client,string id)
    {
        if(!_uploads.TryGetValue(id,out var upload)||upload.Client!=client)throw new ProtocolException(ErrorCode.Forbidden,"This import belongs to another connection.");
        if(Environment.TickCount64-upload.LastUse>120000){_uploads.Remove(id);throw new ProtocolException(ErrorCode.ResyncRequired,"The import upload expired. Preview the original source again.");}upload.LastUse=Environment.TickCount64;return upload;
    }
    public object Append(string client,string id,int offset,string data)
    {
        if(data.Length>90000)throw new ProtocolException(ErrorCode.ResourceLimit,"Import chunk is too large.");byte[] bytes=Convert.FromBase64String(data);
        lock(_gate){var upload=Owned(client,id);if(bytes.Length is <1 or >65536||offset!=upload.Written||offset+bytes.Length>upload.Bytes.Length)throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid import chunk range.");bytes.CopyTo(upload.Bytes,offset);upload.Written+=bytes.Length;return new{nextOffset=upload.Written};}
    }
    public (string Source,string LegacyId,string Raw) Finish(string client,string id)
    {
        lock(_gate)
        {
            var upload=Owned(client,id);if(upload.Written!=upload.Bytes.Length)throw new ProtocolException(ErrorCode.InvalidRequest,"The source snapshot is incomplete.");
            _uploads.Remove(id);if(!Convert.ToHexString(SHA256.HashData(upload.Bytes)).Equals(upload.Hash,StringComparison.OrdinalIgnoreCase))throw new ProtocolException(ErrorCode.InvalidRequest,"The source snapshot checksum did not match.");
            return(upload.Source,upload.LegacyId,new UTF8Encoding(false,true).GetString(upload.Bytes));
        }
    }
    public void Disconnect(string client){lock(_gate)foreach(var id in _uploads.Where(p=>p.Value.Client==client).Select(p=>p.Key).ToArray())_uploads.Remove(id);}
}
