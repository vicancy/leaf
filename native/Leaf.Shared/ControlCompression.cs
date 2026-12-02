using System.IO.Compression;

namespace Leaf.Shared;

// Keep large legacy arrays in bounded control messages without repeatedly
// parsing hundreds of KB of JSON at both ends of the local pipe.
public static class ControlCompression
{
    public static byte[]? Pack(byte[] bytes)
    {
        if(bytes.Length<32*1024||bytes.Length>DaemonWire.InlineBytes)return null;
        using var output=new MemoryStream();using(var stream=new DeflateStream(output,CompressionLevel.Fastest,true))stream.Write(bytes);
        return output.Length<bytes.Length/2?output.ToArray():null;
    }
    public static byte[] Unpack(byte[] bytes,int length)
    {
        if(length<1||length>Wire.ControlBytes)throw new ProtocolException(ErrorCode.ResourceLimit,"Invalid expanded control size.");
        using var source=new MemoryStream(bytes);using var stream=new DeflateStream(source,CompressionMode.Decompress);var output=new byte[length];
        stream.ReadExactly(output);if(stream.ReadByte()!=-1)throw new InvalidDataException("Invalid expanded control length.");return output;
    }
}
