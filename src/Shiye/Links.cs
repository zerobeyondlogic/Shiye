using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Shiye;

internal sealed record Link(string Url, string Key, string Host, string Title, string Kind);

internal static partial class Links
{
    private static readonly HashSet<string> Tracking = new(StringComparer.OrdinalIgnoreCase)
    {
        "gclid","fbclid","msclkid","spm","spm_id_from","vd_source","mc_cid","mc_eid","igshid",
        "utm","share_source","share_medium","share_plat","share_session_id","share_tag","share_times"
    };
    private static readonly HashSet<string> PrivateParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "access_token","token","api_key","apikey","password","passwd","secret","auth_token","id_token",
        "x-amz-signature","x-goog-signature","sessionid","authkey","private_token","refresh_token"
    };
    private static readonly HashSet<string> GitHosts = new(StringComparer.OrdinalIgnoreCase)
        { "github.com", "gitlab.com", "gitee.com", "codeberg.org", "bitbucket.org", "gitcode.com" };
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "features","orgs","users","marketplace","topics","issues","pulls","login","signup","explore","new",
        "sponsors","about","settings","collections","events","security","site","pricing","contact","search",
        "notifications","discussions","apps","organizations","team","solutions","enterprise","trending",
        "readme","codespaces","account","groups","help","projects","dashboard","assets","-","sessions","blog"
    };
    [GeneratedRegex("https?://[^\\s<>\"'\\u3000\\u200b，。！；、【】（）“”‘’：｜]+", RegexOptions.IgnoreCase, 300)]
    private static partial Regex UrlPattern();
    [GeneratedRegex(@"^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPattern();

    // Only split a probable label when it introduces the next URL. Don't strip arbitrary CJK paths.
    [GeneratedRegex(@"(?<url>https?://[^\s<>""'\u200b，。！；、【】（）“”‘’：｜]{1,4096}?)(?<label>(?:GitHub|GitLab|Gitee|Codeberg|Bitbucket)(?:[ \t]*(?:项目|代码|开源)?(?:仓库|链接|地址|源码|Repo))?|(?:项目|官方|代码|开源|源码|演示|文档|模型|论文|视频|数据集)(?:主页|网站|官网|仓库|地址|全文|原文|下载|链接|代码|源码|页面)?|仓库|官网|主页|原文|全文|源码|Paper|Code|Demo|Website|Project Page)(?<gap>[ \t]*(?:[（(][^()（）\n]{1,48}[）)][ \t]*)?(?:[：:]\s*|[ \t]+))(?=https?://|(?:www\.)?(?:github|gitlab|gitee)\.com/|arxiv\.org/)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,500)]
    private static partial Regex JoinedLabels();

    public static string SeparateLabels(string text)
    {
        if(!text.Contains("://",StringComparison.Ordinal))return text;
        return JoinedLabels().Replace(text,m=>{
            string url=m.Groups["url"].Value;
            string label=m.Groups["label"].Value;
            if(!Uri.TryCreate(url,UriKind.Absolute,out var prefix)||!prefix.IdnHost.Contains('.')||
               prefix.Query.Length>0||prefix.Fragment.Length>0||prefix.UserInfo.Length>0)return m.Value;
            // A project or path might legitimately end in "GitHub" or "Code".
            if(char.IsAsciiLetter(label[0])&&prefix.AbsolutePath!="/")return m.Value;
            if(GitHosts.Contains(prefix.IdnHost)&&RepositoryUrl(prefix)==null)return m.Value;
            return url+"\n"+label+m.Groups["gap"].Value;
        });
    }

    public static string[] SourceLinks(string text)
    {
        var urls=new List<string>();
        foreach(var url in Extract(Intake.Expand(text)))
        {
            try
            {
                var link=Normalize(url);
                if(link.Url!=Social.ForModel(link.Url)||urls.Contains(link.Url))continue;
                urls.Add(link.Url);
                if(urls.Count>=16)break;
            }
            catch(InputException){ }
        }
        return urls.ToArray();
    }

    public static string[] Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return UrlPattern().Matches(SeparateLabels(text.Clip(150000))).Select(m =>
        {
            string s = m.Value.TrimEnd('.', ',', ';', '!', '?', ']', '}', '`', '…');
            while (s.EndsWith(')') && s.Count(c => c == ')') > s.Count(c => c == '(')) s = s[..^1];
            return s;
        }).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static Uri PublicUri(string? raw, bool checkParams = true)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 4096 || raw.Any(char.IsControl) ||
            !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || uri.IsLoopback || raw.Contains('\\'))
            throw new InputException("请使用无账号、无密码的公开 HTTP 或 HTTPS 链接（默认端口）。");
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(host, out var ip))
        {
            if (!PublicIp(ip)) throw new InputException("不能接收本机或内网地址。");
        }
        else if (!host.Contains('.') || host is "localhost" or "local" ||
                 new[] { ".localhost", ".local", ".internal", ".lan", ".home", ".localdomain", ".intranet" }
                    .Any(x => host.EndsWith(x, StringComparison.Ordinal)))
            throw new InputException("不能接收本机或内网地址。");
        if (checkParams && uri.Query.TrimStart('?').Split('&').Any(p => PrivateParams.Contains(ParamName(p))))
            throw new InputException("链接中可能包含凭据或临时签名，请移除敏感参数后收藏。");
        return uri;
    }

    private static string ParamName(string pair) => Uri.UnescapeDataString(pair.Split('=', 2)[0]);

    public static bool PublicIp(IPAddress address, bool namedHost = false)
    {
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var a = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            // Some desktop TUN proxies resolve public DNS into the benchmark range.
            if (a[0] == 198 && (a[1] is 18 or 19)) return namedHost;
            return a[0] is not (0 or 10 or 127) && a[0] < 224 &&
                   !(a[0] == 169 && a[1] == 254) && !(a[0] == 172 && a[1] is >= 16 and <= 31) &&
                   !(a[0] == 192 && a[1] is 168 or 0) && !(a[0] == 100 && a[1] is >= 64 and <= 127) &&
                   !(a[0] == 198 && a[1] == 51 && a[2] == 100) &&
                   !(a[0] == 203 && a[1] == 0 && a[2] == 113);
        }
        if ((a[0] & 0xe0) != 0x20) return false;
        if (a[0] == 0x20 && a[1] == 1 && a[2] == 0 && a[3] == 2) return namedHost;
        return !(a[0] == 0x20 && a[1] == 0x02) && !(a[0] == 0x20 && a[1] == 1 && a[2] == 0xd && a[3] == 0xb8);
    }

    public static Link Normalize(string? url)
    {
        var uri = PublicUri(url);
        var host = uri.IdnHost.ToLowerInvariant();
        var b = new UriBuilder(uri) { Host = host, Port = -1 };
        if (Social.XPost(uri) is { } x)
            return new($"https://x.com/{x.Name}/status/{x.Id}", "x:" + x.Id, "x.com", "X · @" + x.Name, "post");
        if (Social.IsRed(uri) && uri.Scheme == "http") b.Scheme = "https";
        string[] pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(q => !Tracking.Contains(ParamName(q)) && !ParamName(q).StartsWith("utm_", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        b.Query = string.Join('&', pairs);
        var repo = RepositoryUrl(uri);
        var clean = b.Uri.AbsoluteUri;
        // Preserve meaningful SPA fragments while deduplicating ordinary section links.
        if (!b.Fragment.StartsWith("#/") && !b.Fragment.StartsWith("#!")) b.Fragment = "";
        var key = b.Uri.AbsoluteUri;
        if (Social.RedId(uri) is { } noteId) key = "xhs:" + noteId;
        string kind = GuessKind(uri), title = host;
        if (Social.IsRed(uri)) title = "小红书笔记";
        if (repo is not null)
        {
            var r = new Uri(repo);
            title = r.AbsolutePath.Trim('/');
            if (uri.AbsolutePath.TrimEnd('/').Equals(r.AbsolutePath, StringComparison.OrdinalIgnoreCase)
                || uri.AbsolutePath.TrimEnd('/').Equals(r.AbsolutePath + ".git", StringComparison.OrdinalIgnoreCase))
            {
                key = r.Host == "github.com" ? repo.ToLowerInvariant() : repo;
                clean = repo;
            }
        }
        if (host is "youtu.be" or "youtube.com" or "www.youtube.com" or "m.youtube.com")
        {
            var video = host == "youtu.be" ? uri.AbsolutePath.Trim('/') :
                pairs.FirstOrDefault(p => p.StartsWith("v="))?[2..];
            if (video is not null && Regex.IsMatch(video, @"^[a-zA-Z0-9_-]{11}$"))
                key = "https://www.youtube.com/watch?v=" + video;
        }
        return new Link(clean, key, host.StartsWith("www.") ? host[4..] : host, title, kind);
    }

    public static string GuessKind(Uri uri)
    {
        if (Social.IsRed(uri) || Social.XPost(uri) != null || uri.Host is "weibo.com" or "m.weibo.cn" or "threads.net" or "www.threads.net") return "post";
        if (RepositoryUrl(uri) != null) return "code";
        if (uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || uri.Host is "arxiv.org" or "openreview.net" or "doi.org" or "papers.nips.cc") return "paper";
        if (new[] { "youtube.com","youtu.be","bilibili.com","b23.tv","vimeo.com","douyin.com","tiktok.com" }
            .Any(x => uri.Host == x || uri.Host.EndsWith("." + x, StringComparison.Ordinal))) return "video";
        return "article";
    }

    public static string? RepositoryUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
        return RepositoryUrl(uri);
    }

    public static string? RepositoryUrl(Uri uri)
    {
        if (uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo != "") return null;
        string host = uri.IdnHost.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host == "raw.githubusercontent.com") host = "github.com";
        if (!GitHosts.Contains(host)) return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 2 || Excluded.Contains(parts[0])) return null;
        int end = 2;
        if (host == "gitlab.com")
        {
            var split = Array.IndexOf(parts, "-");
            end = split > 1 ? split : parts.Length;
            if (end > 6) return null;
        }
        parts = parts[..end];
        if (parts[^1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)) parts[^1] = parts[^1][..^4];
        if (parts.Any(s => !SegmentPattern().IsMatch(s) || s.EndsWith('.') || s.Contains(".."))) return null;
        return "https://" + host + "/" + string.Join('/', parts);
    }

    public static string? RepoHint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return RepositoryUrl(PublicUri(raw)) ?? throw new InputException("请提供 GitHub、GitLab、Gitee、GitCode、Codeberg 或 Bitbucket 上的公开项目链接。");
    }
}
