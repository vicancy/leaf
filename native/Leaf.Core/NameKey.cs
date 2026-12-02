using System.Text;
using System.Text.Json;
using Leaf.Shared;

namespace Leaf.Core;

public static class NameKey
{
    // Unicode 15.1 tables are versioned with the store, independent of OS/browser casing.
    static readonly JsonElement Data=JsonDocument.Parse(typeof(NameKey).Assembly.GetManifestResourceStream("Leaf.Core.Unicode15.1.json")!).RootElement;
    static readonly Dictionary<int,int[]> Fold=Map("fold"),Decomposition=Map("decompose");
    static readonly Dictionary<int,int> Classes=Data.GetProperty("classes").EnumerateObject().ToDictionary(p=>int.Parse(p.Name),p=>p.Value.GetInt32());
    static readonly Dictionary<(int,int),int> Composition=Data.GetProperty("compose").EnumerateObject().ToDictionary(p=>{var k=p.Name.Split(',');return(int.Parse(k[0]),int.Parse(k[1]));},p=>p.Value.GetInt32());
    static Dictionary<int,int[]> Map(string key)=>Data.GetProperty(key).EnumerateObject().ToDictionary(p=>int.Parse(p.Name),p=>p.Value.EnumerateArray().Select(x=>x.GetInt32()).ToArray());
    static bool White(int c)=>c is >=9 and <=13 or 32 or 133 or 160 or 5760 or >=8192 and <=8202 or 8232 or 8233 or 8239 or 8287 or 12288;
    public static string Display(string name)
    {
        if(name is null)throw new ProtocolException(ErrorCode.InvalidRequest,"Enter a name.");var values=name.EnumerateRunes().Select(r=>r.Value).ToList();while(values.Count>0&&White(values[0]))values.RemoveAt(0);while(values.Count>0&&White(values[^1]))values.RemoveAt(values.Count-1);
        if(values.Count==0)throw new ProtocolException(ErrorCode.InvalidRequest,"Enter a name.");string display=Text(values);UnicodeText.Validate(name.Trim(),1000,true);UnicodeText.Validate(display,60,true);return display;
    }
    public static string Create(string name)=>FoldText(Display(name));
    internal static string FoldText(string text)=>Text(Nfc(Nfc(text.EnumerateRunes().Select(r=>r.Value)).SelectMany(c=>Fold.GetValueOrDefault(c)??[c])));
    static string Text(IEnumerable<int> input)=>string.Concat(input.Select(char.ConvertFromUtf32));
    static int Class(int c)=>Classes.GetValueOrDefault(c);
    static IEnumerable<int> Nfc(IEnumerable<int> input)
    {
        var chars=new List<int>();void Expand(int c){int s=c-0xAC00;if(s>=0&&s<11172){chars.Add(0x1100+s/588);chars.Add(0x1161+s%588/28);if(s%28>0)chars.Add(0x11A7+s%28);}else if(Decomposition.TryGetValue(c,out var values)){foreach(int v in values)Expand(v);}else chars.Add(c);}
        foreach(int c in input)Expand(c);
        for(int i=1;i<chars.Count;i++){int current=Class(chars[i]);if(current==0)continue;int j=i;while(j>0&&Class(chars[j-1])>current){(chars[j],chars[j-1])=(chars[j-1],chars[j]);j--;}}
        if(chars.Count==0)return chars;var result=new List<int>{chars[0]};int starter=0,last=Class(chars[0]);
        foreach(int c in chars.Skip(1))
        {
            int cls=Class(c),first=result[starter],composed=0;
            if(first is >=0x1100 and <0x1113&&c is >=0x1161 and <0x1176)composed=0xAC00+((first-0x1100)*21+c-0x1161)*28;
            else if(first>=0xAC00&&first<0xD7A4&&(first-0xAC00)%28==0&&c is >0x11A7 and <0x11C3)composed=first+c-0x11A7;
            else Composition.TryGetValue((first,c),out composed);
            if(composed!=0&&(last==0||last<cls))result[starter]=composed;
            else{if(cls==0)starter=result.Count;result.Add(c);last=cls;}
        }
        return result;
    }
}
