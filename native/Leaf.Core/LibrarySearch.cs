using System.Text;
using System.Text.RegularExpressions;

namespace Leaf.Core;

internal static class LibrarySearch
{
    // Keep the search contract aligned with shared/library-search.js. Taxonomy
    // names retain their separate, case-folded NFC identity rules.
    static readonly Regex Whitespace=new(@"[\s\uFEFF]+",RegexOptions.CultureInvariant);
    public static string Normalize(string? text)=>NameKey.FoldText((text??"").Normalize(NormalizationForm.FormKC));
    public static IEnumerable<string> Terms(string query)=>Whitespace.Split(Normalize(query)).Where(word=>word.Length>0);
    public static string Pattern(string term)=>"%"+term.Replace("!","!!").Replace("%","!%").Replace("_","!_")+"%";
}
