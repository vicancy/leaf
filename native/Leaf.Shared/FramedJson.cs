using System.Buffers.Binary;
using System.Text.Json;

namespace Leaf.Shared;

// One reader and one writer per direction. Cancellation or a malformed frame
// poisons the connection; never continue parsing a partially consumed frame.
public static class FramedJson
{
    public static async Task<JsonDocument?> ReadAsync(Stream stream,CancellationToken cancellation=default)
    {
        try
        {
            var header=new byte[4];int first=await stream.ReadAsync(header,cancellation);
            if(first==0)return null;
            if(first<4)await stream.ReadExactlyAsync(header.AsMemory(first),cancellation);
            uint length=BinaryPrimitives.ReadUInt32LittleEndian(header);
            if(length==0||length>Wire.NativeEnvelopeBytes)throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid envelope length.");
            var bytes=new byte[(int)length];await stream.ReadExactlyAsync(bytes,cancellation);
            var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=32});
            try{Validate(json.RootElement,bytes.Length);}catch{json.Dispose();throw;}
            return json;
        }
        catch{stream.Dispose();throw;}
    }
    public static async Task WriteAsync(Stream stream,object value,CancellationToken cancellation=default)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(value,Wire.Json);
        await WriteEncodedAsync(stream,bytes,cancellation);
    }
    public static async Task WriteEncodedAsync(Stream stream,byte[] bytes,CancellationToken cancellation=default)
    {
        using var json=JsonDocument.Parse(bytes);Validate(json.RootElement,bytes.Length);
        var frame=System.Buffers.ArrayPool<byte>.Shared.Rent(bytes.Length+4);BinaryPrimitives.WriteUInt32LittleEndian(frame,(uint)bytes.Length);bytes.CopyTo(frame,4);
        try{await stream.WriteAsync(frame.AsMemory(0,bytes.Length+4),cancellation);await stream.FlushAsync(cancellation);}
        catch{stream.Dispose();throw;}
        finally{System.Buffers.ArrayPool<byte>.Shared.Return(frame);}
    }
    static void Validate(JsonElement value,int bytes)
    {
        if(value.ValueKind!=JsonValueKind.Object)throw new ProtocolException(ErrorCode.InvalidRequest,"A frame must be an object.");
        bool chunk=value.TryGetProperty("method",out var method)&&method.ValueKind==JsonValueKind.String&&method.GetString()=="stream.chunk";
        if(bytes>(chunk?Wire.NativeEnvelopeBytes:Wire.ControlBytes))throw new ProtocolException(ErrorCode.ResourceLimit,"Frame exceeds its size limit.");
        if(chunk)
        {
            if(!value.TryGetProperty("payload",out var payload)||!payload.TryGetProperty("length",out var length)||!length.TryGetInt32(out int count)||count<1||count>Wire.ChunkBytes)
                throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid raw chunk size.");
            if(!payload.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.String||data.GetString()!.Length>((Wire.ChunkBytes+2)/3)*4)
                throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid encoded chunk size.");
            byte[] decoded;
            try{decoded=Convert.FromBase64String(data.GetString()!);}catch(FormatException){throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid chunk encoding.");}
            if(decoded.Length!=count)throw new ProtocolException(ErrorCode.InvalidRequest,"Chunk length does not match encoded bytes.");
        }
    }
}
