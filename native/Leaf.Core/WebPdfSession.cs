namespace Leaf.Core;

public sealed class WebPdfSession(Catalog catalog):IDisposable
{
    readonly object _gate=new();PdfDocument? _document;string _token="",_bookId="";
    readonly object _coverGate=new();
    readonly Dictionary<string,(long Version,long Size,byte[]? Image)> _covers=new(StringComparer.OrdinalIgnoreCase);
    public object Open(string id,string? password=null,byte[]? source=null,string? revisionId=null,long? sourceVersion=null,IReadOnlyList<PdfPageManifest>? pages=null,string? notesReadOnlyReason=null)
    {
        var book=catalog.Get(id);var candidate=source is null?new PdfDocument(book.Path,password):new PdfDocument(source,book.Path,password);
        if(sourceVersion is not null&&candidate.FileVersion!=sourceVersion){candidate.Dispose();throw new Leaf.Shared.ProtocolException(Leaf.Shared.ErrorCode.SourceChanged,"The PDF changed while opening. Reopen its current version.");}
        lock(_gate)
        {
            _document?.Dispose();_document=candidate;_token=Guid.NewGuid().ToString("N");_bookId=id;
            return new {session=_token,bookId=id,revisionId,fileVersion=candidate.FileVersion.ToString(),fileSize=candidate.FileSize,numPages=candidate.PageCount,canPrint=candidate.CanPrint,readOnly=candidate.ReadOnly,readOnlyReason=candidate.ReadOnlyReason,notesReadOnlyReason,sizes=candidate.PageSizes().Select(size=>new {width=size.Width,height=size.Height}).ToArray(),pages,outline=candidate.Outline()};
        }
    }
    PdfDocument Current(string token)=>_document is not null&&token==_token?_document:throw new InvalidOperationException("This document has closed.");
    public List<Glyph> Text(string token,int page){lock(_gate)return Current(token).Text(page);}
    public byte[] Render(string token,int page,int width)
    {
        lock(_gate)
        {
            var image=Current(token).Render(page,Math.Clamp(width,100,5000),includeDetails:false);
            return Bitmap(image);
        }
    }
    public byte[]? Cover(string id)
    {
        // A separate document never replaces the active reading session. Serialize
        // cover work and bound its cache; do not hydrate cloud-only files to decorate a row.
        lock(_coverGate)
        {
            try
            {
                var book=catalog.Get(id);var file=new FileInfo(book.Path);
                if(book.Missing||!file.Exists||(file.Attributes&(FileAttributes.Offline|(FileAttributes)0x400000|(FileAttributes)0x40000))!=0)return null;
                long version=file.LastWriteTimeUtc.Ticks,size=file.Length;
                // PdfDocument currently loads the full file into memory.
                if(size>64L*1024*1024)return null;
                if(_covers.TryGetValue(file.FullName,out var cached)&&cached.Version==version&&cached.Size==size)return cached.Image;
                byte[]? image=null;
                try {using var document=new PdfDocument(file.FullName);if(document.PageCount>0)image=Bitmap(document.Render(1,240));}
                catch(Exception error)when(error is IOException or InvalidDataException or UnauthorizedAccessException or PdfPasswordRequiredException){ }
                if(_covers.Count>=64)_covers.Remove(_covers.Keys.First());
                _covers[file.FullName]=(version,size,image);return image;
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException){return null;}
        }
    }
    static byte[] Bitmap(PageImage image)
    {
        var bytes=GC.AllocateUninitializedArray<byte>(54+image.Pixels.Length);bytes.AsSpan(0,54).Clear();
        void Integer(int offset,int value)=>System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset,4),value);
        bytes[0]=(byte)'B';bytes[1]=(byte)'M';Integer(2,bytes.Length);Integer(10,54);Integer(14,40);Integer(18,image.Width);Integer(22,-image.Height);bytes[26]=1;bytes[28]=32;
        Integer(34,image.Pixels.Length);Integer(38,3780);Integer(42,3780);image.Pixels.CopyTo(bytes,54);return bytes;
    }
    public async Task RecycleBook(string id,Action<string> recycle)
    {
        var file=LibraryCleanup.Inspect(catalog.Get(id));
        var result=await LibraryCleanup.RecycleAsync(catalog,[file],recycle);
        if(result.Failed.FirstOrDefault() is { } failed)throw new IOException(failed.Reason);
        if(!result.Recycled.Contains(id))throw new IOException("The PDF was not moved to the Recycle Bin.");
        lock(_gate)if(_bookId==id){_document?.Dispose();_document=null;_bookId="";_token="";}
    }
    public void Dispose(){lock(_gate){_document?.Dispose();_document=null;}}
}
