using Leaf.Shared;

namespace Leaf.Core;

// Text limits count Unicode scalar values, matching browser Array.from and SQLite.
internal static class UnicodeText
{
    public static void Validate(string value,int maximum,bool required=false)
    {
        if(value is null||required&&string.IsNullOrWhiteSpace(value))throw new ProtocolException(ErrorCode.InvalidRequest,"Enter a name.");
        int count=0;
        for(int i=0;i<value.Length;i++,count++)
        {
            if(value[i]=='\0')throw new ProtocolException(ErrorCode.InvalidRequest,"Text cannot contain NUL.");
            if(char.IsSurrogate(value[i]))
            {
                if(i+1>=value.Length||!char.IsSurrogatePair(value[i],value[i+1]))throw new ProtocolException(ErrorCode.InvalidRequest,"Invalid Unicode text.");
                i++;
            }
        }
        if(count>maximum)throw new ProtocolException(ErrorCode.InvalidRequest,$"Text exceeds {maximum} characters.");
    }
}
