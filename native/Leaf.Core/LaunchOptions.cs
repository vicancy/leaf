namespace Leaf.Core;

public sealed record LaunchOptions(string? DataDirectory,string? ScanRoot,string? PdfPath,bool Development=false)
{
    public string DefaultDataDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Leaf","Native");
    public static LaunchOptions Parse(string[] args)
    {
        string? data=null,root=null,pdf=null;bool development=false;
        for(int i=0;i<args.Length;i++)
        {
            if(args[i]=="--dev")development=true;
            else if(args[i] is "--data-dir" or "--scan-root")
            {
                var option=args[i];
                if(i+1==args.Length||args[i+1].StartsWith("--"))throw new ArgumentException($"Missing directory for {option}.");
                var value=Path.GetFullPath(args[++i]);if(option=="--data-dir")data=value;else root=value;
            }
            else if(!args[i].StartsWith('-')&&pdf is null&&Path.GetExtension(args[i]).Equals(".pdf",StringComparison.OrdinalIgnoreCase))pdf=Path.GetFullPath(args[i]);
            else throw new ArgumentException($"Unknown option or PDF path: {args[i]}. Use leaf --help.");
        }
        return new(data,root,pdf,development);
    }
}
