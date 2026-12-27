using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace Shiye;

internal static partial class Social
{
    public static bool IsRed(Uri uri) =>
        uri.IdnHost is "xhslink.com" or "www.xhslink.com" or "xiaohongshu.com" or "www.xiaohongshu.com" or "m.xiaohongshu.com";
    public static string? RedId(Uri uri)
    {
        if (!IsRed(uri)) return null;
        var m = Regex.Match(uri.AbsolutePath, @"^/(?:explore|discovery/item|search_result)/([0-9a-fA-F]{24})(?:/|$)");
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    public static (string Name, string Id)? XPost(Uri uri)
    {
        if (uri.IdnHost is not ("x.com" or "twitter.com" or "www.x.com" or "www.twitter.com" or "mobile.twitter.com" or "mobile.x.com")) return null;
        var m = Regex.Match(uri.AbsolutePath, @"^/([a-zA-Z0-9_]{1,30})/(?:web/)?status(?:es)?/([0-9]{1,22})(?:/|$)");
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    public static string ForModel(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return Regex.Replace(value, @"(?i)([?&](?:xsec_token|xsec_source|share_id|share_from_user_hidden|share_user_id|appuid|app_platform|xhsshare|access_token|api_key|apikey|token|authkey|key|signature|sessionid)=)[^\s&#<>""'，。；]*", "$1[已隐藏]",
            RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    public static async Task<Page> ReadX(IPublicWeb web, Uri uri, CancellationToken ct, bool readThread = true,
        StorePaths? paths=null, IAnalyzer? lookup=null)
    {
        if (XPost(uri) == null) throw new CaptureException("无法识别 X 帖子编号。");
        var root = await ReadEmbed(web,uri,ct);
        if (root != null && (root.Body.Length>0 || root.MediaLink != null))
            return await ExpandDiscussion(web,root,readThread,ct,paths,lookup);
        try
        {
            var metadata = Extract.Parse(await web.Read(uri.AbsoluteUri, false, ct));
            if (metadata.Description.Length >= 30 && !metadata.Description.Contains("what’s happening",StringComparison.OrdinalIgnoreCase)
                && !metadata.Description.Contains("happening in the world",StringComparison.OrdinalIgnoreCase)
                && metadata.Title != "X" && metadata.Title.Contains('@'))
                return await ExpandDiscussion(web,metadata with { Kind="post",Body=metadata.Description,
                    Candidates=Extract.Repositories(uri,null,metadata.Description,metadata.Title),Url=uri.AbsoluteUri },readThread,ct,paths,lookup);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (CaptureException) { }
        throw new CaptureException("X 没有返回公开帖文。请粘贴帖子正文或选中的文字后重试。");
    }

    static async Task<Page?> ReadEmbed(IPublicWeb web,Uri uri,CancellationToken ct)
    {
        if (XPost(uri) is not { } post) return null;
        var source = $"https://twitter.com/{post.Name}/status/{post.Id}";
        foreach(string host in new[]{"publish.x.com","publish.twitter.com"})
        {
          try
          {
            string url=$"https://{host}/oembed?url="+Uri.EscapeDataString(source)+"&omit_script=true&dnt=true";
            var oembed=await web.Read(url,false,ct);
            if(oembed.Address.IdnHost is not ("publish.x.com" or "publish.twitter.com"))return null;
            using var data=JsonDocument.Parse(oembed.Bytes);
            var canonical=ReadString(data.RootElement,"url");
            if(!Uri.TryCreate(canonical,UriKind.Absolute,out var original)||XPost(original) is not { } actual||actual.Id!=post.Id)
                return null;
            return ParseX(oembed.Decode(),new Uri($"https://x.com/{actual.Name}/status/{actual.Id}"));
          }
          catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
          catch (Exception ex) when(ex is JsonException or CaptureException or InvalidOperationException or KeyNotFoundException
            or HttpRequestException or IOException or InputException) { }
        }
        return null;
    }

    internal static Page ParseX(string json, Uri original)
    {
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        string html = root.GetProperty("html").GetString() ?? "";
        using var doc = new HtmlParser().ParseDocument(html);
        foreach (var br in doc.QuerySelectorAll("br")) br.Replace(doc.CreateTextNode("\n"));
        var paragraph = doc.QuerySelector("blockquote.twitter-tweet p") ?? doc.QuerySelector("blockquote p");
        if (paragraph == null) throw new CaptureException("X 没有返回正文。");
        string? mediaLink = null;
        foreach (var a in paragraph.QuerySelectorAll("a[href]"))
        {
            var href = a.GetAttribute("href") ?? "";
            if (Regex.IsMatch(a.TextContent.Trim(), @"^pic\.(?:twitter|x)\.com/[a-zA-Z0-9]+$", RegexOptions.IgnoreCase)
                && Regex.IsMatch(href, @"^https://t\.co/[a-zA-Z0-9]+$"))
            {
                mediaLink = href;
                a.TextContent = "";
            }
            else if (href.StartsWith("https://t.co/",StringComparison.OrdinalIgnoreCase) ||
                     Links.RepositoryUrl(href)!=null || (Uri.TryCreate(href,UriKind.Absolute,out var u)&&XPost(u)!=null))
                a.TextContent = " " + href + " ";
        }
        var body = paragraph.TextContent.Trim().Clip(60000);
        string author = Text.Line(root.GetProperty("author_name").GetString(), 100);
        string title = Text.Line($"{author} 在 X 的帖子", 100);
        return new(title,body,"",author,"post",original.AbsoluteUri,
            Extract.Repositories(original, null, body, title), MediaLink: mediaLink);
    }

    static string ReadString(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name,out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() ?? "" : "";

    internal static Page ParseRed(WebFile file)
    {
        if (!IsRed(file.Address) || file.Address.AbsolutePath.StartsWith("/login") || file.Address.AbsolutePath.Contains("/captcha"))
            throw new CaptureException("小红书要求登录或验证。已保留分享内容，可补充笔记正文。");
        using var doc = new HtmlParser().ParseDocument(file.Decode());
        string Meta(string name) => doc.QuerySelector($"meta[property='{name}'], meta[name='{name}']")?.GetAttribute("content")?.Trim() ?? "";
        string title = Meta("og:title");
        if (title.Length == 0) title = doc.Title ?? "";
        string desc = Meta("description");
        if (desc.Length == 0) desc = Meta("og:description");
        string author = Meta("author");
        string cover = Meta("og:image");
        bool hasNote = false;
        foreach (var script in doc.QuerySelectorAll("script:not([src])"))
        {
            var raw = script.TextContent;
            int start = raw.IndexOf("__INITIAL_STATE__", StringComparison.Ordinal);
            if (start < 0) continue;
            int brace = raw.IndexOf('{', start);
            int end = raw.LastIndexOf('}');
            if (brace < 0 || end < brace) continue;
            try
            {
                using var state = JsonDocument.Parse(ReplaceUndefined(raw[brace..(end+1)]), new JsonDocumentOptions { MaxDepth = 96 });
                if (!state.RootElement.TryGetProperty("note", out var store) ||
                    !store.TryGetProperty("noteDetailMap",out var map) || map.ValueKind != JsonValueKind.Object) continue;
                var id = RedId(file.Address) ?? ReadString(store,"currentNoteId");
                foreach (var pair in map.EnumerateObject())
                {
                    if (id.Length > 0 && !pair.Name.Equals(id,StringComparison.OrdinalIgnoreCase)) continue;
                    if (pair.Value.ValueKind != JsonValueKind.Object || !pair.Value.TryGetProperty("note",out var note)
                        || note.ValueKind != JsonValueKind.Object) continue;
                    var content = ReadString(note,"desc");
                    if (content.Length == 0 && ReadString(note,"title").Length == 0) continue;
                    hasNote = true;
                    if (content.Length > 0) desc = content;
                    if (ReadString(note,"title").Length > 0) title = ReadString(note,"title");
                    if (note.TryGetProperty("user",out var user)) author = ReadString(user,"nickname");
                    if (cover.Length == 0 && note.TryGetProperty("imageList",out var pics)
                        && pics.ValueKind == JsonValueKind.Array && pics.GetArrayLength() > 0) cover = ReadString(pics[0],"urlDefault");
                    break;
                }
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
        if (!hasNote)
        {
            var el = doc.QuerySelector("#detail-desc,.note-content .desc,[data-testid=note-desc]");
            if (el != null && el.TextContent.Trim().Length > desc.Length) desc = el.TextContent.Trim();
            if (desc.Length < 8 || title.Contains("你的生活兴趣社区") || title.Contains("安全验证")
                || title.Contains("页面不见了") || title.Contains("登录") || desc.Contains("扫码登录") ||
                desc.Contains("小红书是一个生活方式平台") || desc.Contains("此内容无法展示"))
                throw new CaptureException("未取得小红书笔记正文，可能需要登录或分享链接已失效。请补充笔记原文。");
        }
        title = Text.Line(Regex.Replace(title, @"\s*[-|_]\s*小红书.*$",""), 150);
        if (title.Length == 0) title = "小红书笔记";
        string body = desc.Trim().Clip(120000);
        return new(title,body,"",Text.Line(author,100),"post",file.Address.AbsoluteUri,
            Extract.Repositories(file.Address,null,body,title), cover.StartsWith("https://") ? cover : null,
            hasNote ? null : "仅提取到公开的笔记描述，未确认是否完整。");
    }

    static string ReplaceUndefined(string js)
    {
        // Parse the site's serialized data without executing scripts.
        var b = new StringBuilder(js.Length);
        bool inString = false;
        for (int i = 0; i < js.Length; i++)
        {
            if (js[i] == '\\' && inString && i+1 < js.Length) { b.Append(js[i]).Append(js[++i]); continue; }
            if (js[i] == '"') inString = !inString;
            if (!inString && js.AsSpan(i).StartsWith("undefined")) { b.Append("null"); i+=8; }
            else b.Append(js[i]);
        }
        return b.ToString();
    }
}
