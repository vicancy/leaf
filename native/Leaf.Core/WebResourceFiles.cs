namespace Leaf.Core;

public static class WebResourceFiles
{
    public static string? Resolve(Uri uri,string directory,string prefix="/")
    {
        if(uri.Scheme!="https"||uri.Host!="leaf.local"||!uri.IsDefaultPort)return null;
        var relative=Uri.UnescapeDataString(uri.AbsolutePath);
        if(!relative.StartsWith(prefix,StringComparison.Ordinal))return null;
        var root=Path.GetFullPath(directory);
        var path=Path.GetFullPath(Path.Combine(root,relative[prefix.Length..]));
        return path.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&File.Exists(path)?path:null;
    }
    public static string ContentType(string path)=>Path.GetExtension(path).ToLowerInvariant() switch
    {".html"=>"text/html",".js" or ".mjs"=>"text/javascript",".css"=>"text/css",".json"=>"application/json",".svg"=>"image/svg+xml",".png"=>"image/png",".jpg" or ".jpeg"=>"image/jpeg",".bmp"=>"image/bmp",".ico"=>"image/x-icon",".ttf"=>"font/ttf",".woff2"=>"font/woff2",".wasm"=>"application/wasm",_=>"application/octet-stream"};
}
