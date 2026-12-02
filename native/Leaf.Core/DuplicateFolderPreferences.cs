using System.Text.Json;

namespace Leaf.Core;

public sealed record DuplicateRecyclePlan(CleanupFile Keep,List<CleanupFile> Selected,string? FinalName=null,List<CleanupFile>? Retained=null)
{
    public string Description=>$"Keep:\n{Keep.Description}\n\nRecycle:\n"+string.Join("\n\n",Selected.Select(f=>f.Description));
}

public sealed class DuplicateFolderPreferences
{
    const string Setting="duplicateFolderPreferences";
    public sealed record Rule(List<string> Folders,string KeepFolder);
    readonly Dictionary<string,Rule> _rules=new(StringComparer.OrdinalIgnoreCase);

    static string Normalize(string folder)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    static string Key(IEnumerable<string> folders)=>string.Join('\0',folders.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
    public static List<string> Folders(DuplicateGroup group)=>group.Files.Select(f=>Normalize(f.Book.Folder)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    public static bool SameFolders(DuplicateGroup left,DuplicateGroup right)=>Key(Folders(left)).Equals(Key(Folders(right)),StringComparison.OrdinalIgnoreCase);
    public static List<List<DuplicateGroup>> Combinations(IEnumerable<DuplicateGroup> groups)=>groups.GroupBy(g=>Key(Folders(g)),StringComparer.OrdinalIgnoreCase).Select(g=>g.ToList()).ToList();

    public static DuplicateFolderPreferences Load(Catalog catalog)
    {
        var preferences=new DuplicateFolderPreferences();
        if(catalog.Setting(Setting) is not { } json)return preferences;
        try
        {
            foreach(var rule in JsonSerializer.Deserialize<List<Rule>>(json)??[])
            {
                if(rule?.Folders is null||string.IsNullOrWhiteSpace(rule.KeepFolder)||!Path.IsPathFullyQualified(rule.KeepFolder)||
                    rule.Folders.Any(f=>string.IsNullOrWhiteSpace(f)||!Path.IsPathFullyQualified(f)))continue;
                var folders=rule.Folders.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var keep=Normalize(rule.KeepFolder);
                if(folders.Count>1&&folders.Contains(keep,StringComparer.OrdinalIgnoreCase))preferences._rules[Key(folders)]=new(folders,keep);
            }
        }
        catch(Exception e)when(e is JsonException or ArgumentException){return new();}
        return preferences;
    }

    public void Save(Catalog catalog)=>catalog.SetSetting(Setting,JsonSerializer.Serialize(_rules.Values));
    public string? PreferredFolder(DuplicateGroup group)=>_rules.GetValueOrDefault(Key(Folders(group)))?.KeepFolder;
    public void Set(DuplicateGroup group,string? keepFolder)
    {
        var folders=Folders(group);var key=Key(folders);
        if(keepFolder is null){_rules.Remove(key);return;}
        var keep=Normalize(keepFolder);
        if(folders.Count<2||!folders.Contains(keep,StringComparer.OrdinalIgnoreCase))throw new ArgumentException("Choose one of this group's folders to keep.");
        _rules[key]=new(folders,keep);
    }

    public DuplicateRecyclePlan? Plan(DuplicateGroup group)
    {
        if(PreferredFolder(group) is not { } folder)return null;
        var kept=group.Files.Where(f=>Normalize(f.Book.Folder).Equals(folder,StringComparison.OrdinalIgnoreCase)).ToList();
        var selected=group.Files.Except(kept).ToList();
        // If the preferred folder itself has several copies, keep them all for manual review.
        return kept.Count>0&&selected.Count>0?new(kept[0],selected):null;
    }

    public static string? FolderToRemember(DuplicateGroup group,IReadOnlyList<CleanupFile> selected)
    {
        if(selected.Count==0||selected.Any(f=>!group.Files.Contains(f)))return null;
        var remaining=group.Files.Except(selected).ToList();
        var folders=remaining.Select(f=>Normalize(f.Book.Folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return folders.Count==1&&selected.All(f=>!Normalize(f.Book.Folder).Equals(folders[0],StringComparison.OrdinalIgnoreCase))?folders[0]:null;
    }
}
