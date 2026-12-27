using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shiye;

internal sealed record Candidate(string Url, int Score);
internal sealed record ArticleImage(string ArticleUrl, string ImageUrl);
internal sealed record Page(string Title, string Body, string Description, string? Author, string Kind, string Url,
    Candidate[] Candidates, string? CoverUrl = null, string? Warning = null, PublicDiscussion? Discussion = null, string? MediaLink = null)
{
    // Transient. Reuse the metadata read for a truncated X post when saving its photos.
    public WebFile? PostMetadata { get; init; }
    public ArticleImage[] ArticleImages { get; init; } = [];
    public static Page None(Entry item, string? warning) =>
        new(item.SourceTitle ?? item.Title, item.Body, item.Description ?? "", item.Author, item.Kind,
            item.ResolvedUrl ?? item.Url, item.Candidates.Select(u => new Candidate(u, 2)).ToArray(), null, warning, item.Discussion);
}

internal static class Extract
{
    static readonly string[] Blocked = ["Just a moment...", "Attention Required! | Cloudflare", "Access Denied",
        "安全验证", "环境异常", "验证码", "请完成安全验证", "访问验证", "登录后查看", "人机验证", "Robot Check"];
    static readonly string[] Primary = ["#js_content", "#article_content", ".RichText.ztext", ".Post-RichText",
        "[itemprop=articleBody]", ".article-content", ".post-content", "article.markdown-body", "article", "main",
        "[role=main]", ".markdown-body", "body"];
    static readonly Regex CodeLabel = new(
        @"\b(github|gitlab|gitee|source(?: code)?|view source|code repository|project repo|repo|repository|code|download code)\b|源代码|源码|项目地址|开源地址|仓库|代码地址",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));

    public static Page Parse(WebFile file)
    {
        string raw = file.Decode();
        Uri uri = file.Address;
        string kind = Links.GuessKind(uri);
        if (file.MediaType is "text/plain" or "text/markdown" or "application/json"
            || (!raw.Contains('<') && !file.MediaType.Contains("html")))
        {
            string text = raw.Trim().Clip(140000);
            return new(Text.Line(text.Split('\n', 2)[0].TrimStart('#'), 100), text, "", null, kind,
                uri.AbsoluteUri, Repositories(uri, null, text, ""));
        }

        var parser = new HtmlParser(new HtmlParserOptions { IsScripting = false });
        using var doc = parser.ParseDocument(raw);
        string Meta(params string[] names)
        {
            foreach (var name in names)
            {
                var content = doc.QuerySelector($"meta[property='{name}'],meta[name='{name}']")?.GetAttribute("content");
                if (!string.IsNullOrWhiteSpace(content)) return content.Trim();
            }
            return "";
        }

        string title = Text.Line(Meta("og:title", "twitter:title", "citation_title"), 180);
        if (title.Length == 0) title = Text.Line(doc.Title ?? doc.QuerySelector("h1")?.TextContent, 180);
        string desc = Text.Line(Meta("og:description", "description", "twitter:description", "citation_abstract"), 1800);
        string author = Text.Line(Meta("author", "citation_author", "article:author"), 100);
        // Resolve against the final article URL, which can differ from the shared short link.
        var covers = new List<ArticleImage>();
        void AddCover(string? value)
        {
            if (covers.Count>=4 || string.IsNullOrWhiteSpace(value) || value.Length>4096 ||
                !Uri.TryCreate(uri,value.Trim(),out var image) ||
                image.AbsolutePath.EndsWith(".svg",StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                var url=Links.PublicUri(image.AbsoluteUri).AbsoluteUri;
                if (url!=uri.AbsoluteUri && !covers.Any(c=>c.ImageUrl==url)) covers.Add(new(uri.AbsoluteUri,url));
            }
            catch (InputException) { }
        }
        foreach (var key in new[]{"og:image:secure_url","og:image","og:image:url","twitter:image","twitter:image:src"})
            foreach (var tag in doc.QuerySelectorAll($"meta[property='{key}'],meta[name='{key}']").Take(4))
                AddCover(tag.GetAttribute("content"));
        AddCover(doc.QuerySelector("link[rel~=image_src]")?.GetAttribute("href"));
        string article = "";
        foreach (var json in doc.QuerySelectorAll("script[type='application/ld+json']").Take(10))
        {
            try
            {
                using var data = JsonDocument.Parse(json.TextContent.Clip(350000));
                foreach (var source in Objects(data.RootElement))
                {
                    string Field(string key) => source.TryGetProperty(key, out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
                    if (Field("articleBody").Length > article.Length) article = Field("articleBody");
                    if (title.Length == 0) title = Text.Line(Field("headline"), 180);
                    if (desc.Length == 0) desc = Text.Line(Field("description"), 1800);
                    if (Field("@type") == "VideoObject") kind = "video";
                    if (Field("@type") is "Article" or "NewsArticle" or "BlogPosting" or "TechArticle" or "WebPage")
                    {
                        if (source.TryGetProperty("image",out var image))
                        {
                            AddCover(Field("image"));
                            foreach (var img in Objects(image))
                                foreach (var field in new[]{"contentUrl","url"})
                                    if (img.TryGetProperty(field,out var u) && u.ValueKind==JsonValueKind.String) AddCover(u.GetString());
                            if (image.ValueKind==JsonValueKind.Array)
                                foreach(var img in image.EnumerateArray().Take(4))
                                    if(img.ValueKind==JsonValueKind.String) AddCover(img.GetString());
                        }
                        AddCover(Field("thumbnailUrl"));
                    }
                }
            }
            catch (JsonException) { }
        }
        foreach (var el in doc.QuerySelectorAll("script,style,noscript,svg,canvas,iframe,template,form,dialog,[hidden],.cookie-banner,.advertisement"))
            el.Remove();

        if (doc.QuerySelector("article img.wp-post-image,article img[itemprop=image],article img[fetchpriority=high],main img[fetchpriority=high]") is {} feature &&
            feature.Closest("nav,aside,footer,.avatar,.logo")==null)
            AddCover(feature.GetAttribute("data-src") ?? feature.GetAttribute("src"));
        string? coverUrl = covers.FirstOrDefault()?.ImageUrl;
        var root = Primary.Select(s => doc.QuerySelector(s)).FirstOrDefault(el => el != null && el.TextContent.Trim().Length > 35) ?? doc.Body;
        if (root is null) return new(title, article, desc, author, kind, uri.AbsoluteUri, [], coverUrl) { ArticleImages=covers.ToArray() };
        var anchors = new List<(Uri, string, bool)>();
        foreach (var a in doc.QuerySelectorAll("a[href]").Take(2500))
        {
            if (!Uri.TryCreate(uri, a.GetAttribute("href"), out var link)) continue;
            string label = Text.Line($"{a.TextContent} {a.GetAttribute("title")} {a.GetAttribute("aria-label")}", 120);
            if (link.Host is "github.com" or "gitlab.com" or "gitee.com" or "bitbucket.org" or "gitcode.com" or "codeberg.org" or "www.github.com")
                anchors.Add((link, label, root.Contains(a) && a.Closest("nav,footer,aside,header") is null));
        }
        foreach (var el in root.QuerySelectorAll("nav,footer,aside,button,.toc,.sidebar,.comments,[role=navigation],.social-share"))
            el.Remove();
        var buffer = new StringBuilder();
        AppendText(root, buffer, 0);
        var body = string.Join('\n', buffer.ToString().Replace("\r", "").Split('\n').Select(s => Text.Line(s, 7000))
            .Where(s => s.Length > 0)).Clip(140000);
        if (article.Length > body.Length) body = article.Trim().Clip(140000);
        if (Blocked.Any(s => title.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
            (body.Length < 1200 && (body.Contains("请在微信客户端打开") || body.Contains("Please enable cookies")
                || body.Contains("完成验证后即可继续访问"))))
            return new(uri.Host, "", "", null, kind, uri.AbsoluteUri, [], null, "页面要求登录或验证，请补充可见原文。");
        if (title.Length == 0) title = Text.Line(doc.QuerySelector("h1")?.TextContent, 180);
        if (title.Length == 0) title = uri.Host;
        if (kind == "video" && desc.Length > 0 && body.Length < 80) body = desc;
        if (Meta("citation_pdf_url").Length > 0) kind = "paper";
        return new(title, body, desc, author, kind, uri.AbsoluteUri,
            Repositories(uri, anchors, body + "\n" + desc, title), coverUrl) { ArticleImages=covers.ToArray() };
    }

    static IEnumerable<JsonElement> Objects(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray().Take(20))
                foreach (var sub in Objects(child)) yield return sub;
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            yield return element;
            if (element.TryGetProperty("@graph", out var graph))
                foreach (var sub in Objects(graph)) yield return sub;
        }
    }

    static void AppendText(INode node, StringBuilder b, int depth)
    {
        if (depth > 130 || b.Length > 250000) return;
        if (node is IText t) { b.Append(t.Data); return; }
        bool block = node.NodeName is "P" or "DIV" or "ARTICLE" or "SECTION" or "LI" or "H1" or "H2"
            or "H3" or "H4" or "H5" or "H6" or "TR" or "BR" or "BLOCKQUOTE" or "PRE" or "HR";
        if (block) b.AppendLine();
        foreach (var child in node.ChildNodes) AppendText(child, b, depth + 1);
        if (node.NodeName is "TH" or "TD") b.Append(' ');
        if (block) b.AppendLine();
    }

    public static Candidate[] Repositories(Uri? uri, IEnumerable<(Uri url, string label, bool main)>? anchors,
        string text, string title)
    {
        if (uri != null && Links.RepositoryUrl(uri) is { } direct) return [new(direct, 100)];
        Dictionary<string,int> scores = new(StringComparer.OrdinalIgnoreCase);
        void Consider(Uri candidate, string label, int basis)
        {
            string? repo = Links.RepositoryUrl(candidate);
            if (repo == null) return;
            var name = repo.Split('/')[^1];
            if (label.Contains("Edit this page", StringComparison.OrdinalIgnoreCase) || label.Contains("编辑此页")
                || label.Contains("powered by", StringComparison.OrdinalIgnoreCase) || label.Contains("Theme by", StringComparison.OrdinalIgnoreCase)) return;
            if (CodeLabel.IsMatch(label) && !label.StartsWith("http", StringComparison.OrdinalIgnoreCase)) basis += 7;
            if (name.Length >= 3 && (title.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                uri?.Host.Contains(name, StringComparison.OrdinalIgnoreCase) == true)) basis += 6;
            if (candidate.AbsolutePath.Contains("/issues/") || candidate.AbsolutePath.Contains("/pull/")) basis -= 4;
            if (basis > 0) scores[repo] = Math.Max(scores.GetValueOrDefault(repo), basis);
        }
        foreach (var (url,label,main) in anchors ?? []) Consider(url, label, main ? 4 : 0);
        foreach (string link in Links.Extract(text).Take(180))
        {
            if (Uri.TryCreate(link, UriKind.Absolute, out var u)) Consider(u, "", 5);
        }
        return scores.OrderByDescending(x => x.Value).Take(12).Select(x => new Candidate(x.Key, x.Value)).ToArray();
    }

    public static string? BestRepo(Candidate[] items)
    {
        if (items.Length == 0) return null;
        if (items[0].Score >= 100 || (items.Length == 1 && items[0].Score >= 4) ||
            (items.Length > 1 && items[0].Score >= 7 && items[0].Score - items[1].Score >= 3))
            return items[0].Url;
        return null;
    }
}
