using System.Text.RegularExpressions;

namespace Shiye;

// The model handles meaning and attribution. Only strip unmistakable framing at a
// phrase boundary here. Sources, user edits, model numbers, code and URLs stay intact.
internal static partial class Editorial
{
    const string Hook = @"(?:(?:这次|真的|简直|又|太|完全|彻底|直接|简直是)?(?:刷新(?:了)?(?:我[的]?)?认知|颠覆(?:了)?(?:我[的]?)?认知|惊艳到我|太震撼|太离谱|太炸裂|太强|太牛|震惊|重磅(?:发布|消息)?|炸裂|爆炸性消息|好家伙|万万没想到|不敢相信|我的天[啊呐哪]?|绝了|家人们|兄弟们|朋友们|划重点|必看|速看)(?:了|啊|吧|啦)?|(?:this is )?(?:insane|mind[ -]?blowing|a game changer|unbelievable|wow|breaking news))";
    const string Call = @"(?:(?:强烈建议|建议|记得|赶快|赶紧|务必|一定要|欢迎|快来|请|先|快){0,3}(?:收藏(?:起来|备用|一下|再看)?|点赞(?:收藏)?|转发|关注(?:我|一下)?|转发收藏|点赞关注|一键三连)(?:哦|吧|啊|啦)?)";
    const string Icon = @"(?:🔥|🤯|😱|🚀|👇|👉|💥|‼️?|❗️?|✨|😍|👏)";

    [GeneratedRegex(@"^(?:(?:"+Hook+"|"+Call+@")(?:\s*[,，.!！?？:：。;；、…]+\s*|\s*$)|"+Icon+@"\s*)+",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,150)]
    private static partial Regex Intro();

    [GeneratedRegex(@"(?:[，,。!！；;…\s]+(?:"+Call+@")\s*[:：!！。.~～]*|"+Icon+@")\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,150)]
    private static partial Regex Tail();

    [GeneratedRegex(Hook+@"[！!：:]|(?:^|[，,。!！；;…\s])"+Call+@"(?:[！!。]|$)|"+Icon+@"|[！!]{2,}",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,150)]
    private static partial Regex Pitch();

    internal static bool HasPitch(string s) => Pitch().IsMatch(s);

    internal static string Phrase(string text)
    {
        var result=Intro().Replace(text.Trim(),"");
        while (Tail().Match(result) is { Success:true } match)
        {
            var rest=result[..match.Index].TrimEnd();
            if (rest.Length>0 && match.Value[0] is '。' or '！' or '!') rest+="。";
            result=rest;
        }
        return result;
    }

    internal static string Draft(string? text,int length,string fallback="")
    {
        string line=Phrase(Text.Line(text,500));
        return line.Length==0 || HasPitch(line) ? fallback : line.Clip(length);
    }

    internal static string Markdown(string body)
    {
        if (!HasPitch(body)) return body;
        var lines=body.Replace("\r\n","\n").Split('\n');
        string? fence=null;
        for (int i=0;i<lines.Length;i++)
        {
            var line=lines[i];
            var trimmed=line.TrimStart();
            if (fence!=null)
            {
                if (trimmed.StartsWith(fence,StringComparison.Ordinal)) fence=null;
                continue;
            }
            if (trimmed.StartsWith("```") || trimmed.StartsWith("~~~")) { fence=trimmed[..3];continue; }
            if (trimmed.Length==0 || line.StartsWith("    ") || line.StartsWith('\t') || trimmed.StartsWith('|') || !HasPitch(trimmed)) continue;
            int prefix=Regex.Match(line,@"^ *(?:(?:#{1,6}|[-*+>]|[0-9]+[.)]) +)?").Length;
            var content=Phrase(line[prefix..]);
            if (content!=line[prefix..].Trim()) lines[i]=content.Length==0 ? "" : line[..prefix]+content;
        }
        return string.Join('\n',lines).Trim();
    }
}
