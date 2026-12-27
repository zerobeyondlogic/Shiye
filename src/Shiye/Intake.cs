using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Shiye;

internal sealed record Submission(Link Link, string Original, string[] Related);
internal sealed record PreviewRequest(string? Content, string? Mode = null);

internal static partial class Intake
{
    public const int MaxText = 160000;

    [GeneratedRegex(@"(?<![a-zA-Z0-9_./@-])((?:(?:www|mobile|m)\.)?(?:(?:x|twitter|xiaohongshu|xhslink|github|gitlab|gitee|gitcode|youtube|bilibili|zhihu)\.com|xhslink\.com|b23\.tv|youtu\.be|arxiv\.org|codeberg\.org|bitbucket\.org|t\.co|mp\.weixin\.qq\.com)|www\.[a-z0-9.-]+\.[a-z]{2,})/", RegexOptions.IgnoreCase, 400)]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"(?:https?://[^\s<>""'，。！；、【】（）“”‘’：｜\u200b]+)|(?:复制(?:本条|此)?(?:消息|链接|文案)?[，, ]*打开【?小红书】?(?:App)?[，, ]*查看(?:笔记(?:详情)?)?[！!]?)", RegexOptions.IgnoreCase, 400)]
    private static partial Regex LinkOrBoilerplate();

    public static string Expand(string text) => BareUrl().Replace(text.Replace('\u200b',' '), "https://$1/");
    public static string Caption(string? original)
    {
        if (string.IsNullOrWhiteSpace(original)) return "";
        return LinkOrBoilerplate().Replace(Expand(original), " ").Trim(' ','\r','\n','\t','-',':','：','|','，','。','！','➡','【','】');
    }

    public static Submission[] Parse(AddRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
        {
            if (request.Urls is not { Length: > 0 and <= 100 }) throw new InputException("请粘贴一段文字、分享文案或链接。");
            return request.Urls.Select(x => new Submission(Links.Normalize(x), "", [])).ToArray();
        }
        string content = request.Content.Trim();
        if (content.Length > MaxText) throw new InputException("一次最多可保存 16 万个字符，请分段提交。");
        if (content.Contains('\0')) throw new InputException("请粘贴可读的文本内容。");
        var expanded = Expand(content);
        var raw = Links.Extract(expanded);
        bool split = request.Mode == "split";
        bool plain = request.Mode == "text";
        bool together = request.Mode == "one";
        if (raw.Length > 100) throw new InputException("一次最多识别 100 个链接，请分批收藏。");
        if (!plain && raw.Length == 0 && (split || Regex.IsMatch(content, "^(file|javascript|data|ftp|https?|ssh)[:：]", RegexOptions.IgnoreCase)))
            throw new InputException("没有找到有效的 HTTP 或 HTTPS 网址。");
        var links = raw.Select(Links.Normalize).DistinctBy(i => i.Key).ToArray();
        string caption = Caption(content);
        bool onlyLinks = !Regex.IsMatch(Regex.Replace(caption, @"(?m)^\s*(?:\d+[).、]|[-*])\s*", ""), @"[\p{L}\p{N}]");
        if (!plain && (split || onlyLinks && (links.Length == 1 || !together)) && links.Length > 0)
            return links.Select(x => new Submission(x, "", [])).ToArray();

        if (!plain && !together && links.Length > 1)
        {
            var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == links.Length && lines.All(line=>Regex.IsMatch(line, @"^(?:\d+[\.、:)）]|[-*•])\s*") &&
                Links.Extract(Expand(line)).Length == 1 && Caption(line).Length < 90))
                return lines.SelectMany(line => Parse(new AddRequest(Content:line, Mode:"one"))).ToArray();
        }

        // A post plus its referenced projects is one item. A paragraph with several
        // citations remains a text entry, so no arbitrary citation becomes its title.
        var main = !plain && (links.Length == 1 || together && links.Length > 0) ? links[0] :
            !plain && links.Count(i => i.Kind == "post") == 1 ? links.First(i => i.Kind == "post") : null;
        if(!plain && main==null && links.Length>1 && links.Count(l=>l.Kind=="video")==1 &&
            links[0].Kind=="video" && (links[0].Host=="b23.tv" || Bilibili.VideoId(new Uri(links[0].Url))!=null))
            main=links[0];
        if (main != null && (together || !(main.Kind == "code" && caption.Length > 350)))
            return [new(main, content, links.Where(i => i.Key != main.Key).Select(i => i.Url).ToArray())];

        var normalized = Regex.Replace(content.Normalize(), @"\s+", " ").Trim();
        string key = "text:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        string title = (caption.Length == 0 ? content : caption).Split('\n').Take(8)
            .Select(line=>Editorial.Draft(line.TrimStart('#',' '),46)).FirstOrDefault(line=>line.Length>0) ?? "文字摘录";
        return [new(new("", key, "文字摘录", title, "text"), content, links.Select(i=>i.Url).ToArray())];
    }

    public static object Preview(PreviewRequest req)
    {
        var parsed = Parse(new(Content:req.Content, Mode:req.Mode));
        return new { count = parsed.Length, types = parsed.Select(x => x.Link.Kind).Distinct(),
            links = parsed.Sum(x => (x.Link.Url.Length > 0 ? 1 : 0) + x.Related.Length),
            hasText = parsed.Any(x => x.Original.Length > 0), titles = parsed.Take(4).Select(x => x.Link.Title) };
    }

    public static string Excerpt(string input, int max)
    {
        if (input.Length <= max) return input;
        var parts = new List<string>();
        int span = max / 6;
        for (int i = 0; i < 6; i++)
        {
            int at = (input.Length - span) * i / 5;
            if (at > 0 && char.IsLowSurrogate(input[at])) at--;
            parts.Add(input[at..].Clip(span));
        }
        return string.Join("\n\n[…中间内容已节选…]\n\n", parts);
    }
}
