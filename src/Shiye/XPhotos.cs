using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shiye;

internal static partial class Social
{
    // Only original public images and static video thumbnails, never avatars or video streams.
    internal static string? PhotoKey(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.UserInfo.Length > 0 ||
            u.IdnHost != "pbs.twimg.com" || !u.IsDefaultPort || u.Fragment.Length > 0) return null;
        var m = Regex.Match(u.AbsolutePath, @"^/(?:media/|(?:amplify_video|ext_tw_video|tweet_video)_thumb/(?:[0-9]{1,24}/(?:img/)?|))([a-zA-Z0-9_-]{1,80})(?:\.(?:jpg|jpeg|png|webp))?$");
        return m.Success ? m.Groups[1].Value : null;
    }

    internal static bool PhotoFile(string? file) =>
        file != null && Regex.IsMatch(file, @"\A配图-[a-zA-Z0-9_-]{1,80}\.(?:jpg|png|webp)\z");

    static bool MatchesPost(JsonElement root, (string Name,string Id) wanted, out JsonElement tweet)
    {
        if (!root.TryGetProperty("tweet", out tweet) || ReadString(tweet,"id") != wanted.Id ||
            !Uri.TryCreate(ReadString(tweet,"url"), UriKind.Absolute, out var canonical) ||
            XPost(canonical) is not {} actual || actual.Id != wanted.Id ||
            !actual.Name.Equals(wanted.Name,StringComparison.OrdinalIgnoreCase) ||
            !tweet.TryGetProperty("author",out var author) ||
            !ReadString(author,"screen_name").Equals(wanted.Name,StringComparison.OrdinalIgnoreCase) ||
            (author.TryGetProperty("protected",out var limited) && limited.ValueKind == JsonValueKind.True)) return false;
        return true;
    }

    static bool IsPostMetadata(WebFile file) =>
        file.Address.GetLeftPart(UriPartial.Authority) == "https://api.fxtwitter.com" && file.Bytes.Length <= 1800000;

    internal sealed record PostTextCheck(string? Expansion,bool Truncated);

    internal static PostTextCheck? CheckPostText(WebFile file,Page original)
    {
        if (!IsPostMetadata(file) || !EndsWithEllipsis(original.Body) || XPost(new Uri(original.Url)) is not {} wanted) return null;
        using var doc=JsonDocument.Parse(file.Bytes);
        if (!MatchesPost(doc.RootElement,wanted,out var tweet)) return null;
        var full=ReadString(tweet,"text").Trim();
        if (full.Length==0 || full.Length>120000) return null;
        bool truncated=tweet.TryGetProperty("truncated",out var flag) && flag.ValueKind==JsonValueKind.True;
        if (full==original.Body.Trim()) return new(null,truncated);
        // The continuation link can take more characters than the actual missing words. Compare prose, not bytes.
        if (!tweet.TryGetProperty("is_note_tweet",out var note) || note.ValueKind!=JsonValueKind.True ||
            !ExtendsPost(original.Body,full,24)) return null;
        return truncated ? new(null,true) : new(full,false);
    }

    internal static string[] PhotoUrls(WebFile file, string postUrl, string shortLink, string? parent = null)
    {
        if (!IsPostMetadata(file) || XPost(new Uri(postUrl)) is not {} wanted) return [];
        using var doc = JsonDocument.Parse(file.Bytes);
        if (!MatchesPost(doc.RootElement,wanted,out var tweet) ||
            (parent != null && ReadString(tweet,"replying_to_status") != parent)) return [];
        // Bind the lookup to the exact media short link X supplied in the public embed.
        if (!Regex.IsMatch(shortLink,@"^https://t\.co/[a-zA-Z0-9]+$") ||
            !tweet.TryGetProperty("raw_text",out var raw) || !tweet.TryGetProperty("media",out var media)) return [];
        if (raw.TryGetProperty("facets",out var facets) && facets.ValueKind == JsonValueKind.Array)
        {
            if (!facets.EnumerateArray().Any(f=>ReadString(f,"type")=="media" && ReadString(f,"original")==shortLink &&
                Uri.TryCreate(ReadString(f,"replacement"),UriKind.Absolute,out var link) && XPost(link)?.Id==wanted.Id)) return [];
        }
        else if (!Links.Extract(ReadString(raw,"text")).Contains(shortLink,StringComparer.Ordinal)) return [];
        if (media.TryGetProperty("all",out var all) && all.ValueKind == JsonValueKind.Array)
            return all.EnumerateArray().Select(p=>ReadString(p,"type") switch {
                    "photo"=>ReadString(p,"url"), "video" or "gif"=>ReadString(p,"thumbnail_url"), _=>"" })
                .Where(u=>PhotoKey(u)!=null)
                .Select(u=>new Uri(u).AbsolutePath)
                .Select(path=>"https://pbs.twimg.com"+path+(path.StartsWith("/media/")?"?name=orig":""))
                .DistinctBy(PhotoKey).Take(4).ToArray();
        if (!media.TryGetProperty("photos",out var photos) || photos.ValueKind != JsonValueKind.Array) return [];
        return photos.EnumerateArray().Where(p=>ReadString(p,"type")=="photo").Select(p=>ReadString(p,"url")).Where(u=>PhotoKey(u)!=null)
            .Select(u=>new Uri(u).AbsolutePath)
            .Select(path=>"https://pbs.twimg.com"+path+"?name=orig")
            .DistinctBy(PhotoKey).Take(4).ToArray();
    }

    internal static async Task<PostPhoto[]> SavePostPhotos(IPublicWeb web, Page page, PostPhoto[] previous,
        string folder, bool readReplies, CancellationToken ct)
    {
        if (!Uri.TryCreate(page.Url,UriKind.Absolute,out var url) || XPost(url) is not {} root) return previous;
        var sources = new List<(string Url,string Link,string Relation,string? RequiredParent)>();
        if (page.MediaLink is {} main) sources.Add((page.Url,main,"主帖",null));
        if (readReplies)
        {
            foreach (var p in page.Discussion?.Posts ?? [])
            {
                if (!p.Verified || p.MediaLink == null || p.Relation is not (Continuation or "检索到的相关帖") ||
                    !Uri.TryCreate(p.Url,UriKind.Absolute,out var target) || XPost(target) is not {} author ||
                    !author.Name.Equals(root.Name,StringComparison.OrdinalIgnoreCase) || author.Id == root.Id) continue;
                sources.Add((p.Url,p.MediaLink,Continuation,p.Relation == Continuation ? null : root.Id));
            }
        }
        var saved = previous.Where(p=>PhotoFile(p.File) && File.Exists(Path.Combine(folder,p.File))).ToList();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(24));
        foreach (var source in sources.DistinctBy(s=>s.Url).Take(5))
        {
            ct.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) break;
            try
            {
                var post = XPost(new Uri(source.Url))!.Value;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(9));
                var info = post.Id==root.Id && page.PostMetadata is {} loaded ? loaded :
                    await web.Read($"https://api.fxtwitter.com/{post.Name}/status/{post.Id}",false,timeout.Token);
                foreach (var photo in PhotoUrls(info,source.Url,source.Link,source.RequiredParent))
                {
                    var key = PhotoKey(photo);
                    if (saved.Any(p=>PhotoKey(p.Url)==key)) continue;
                    if (source.Relation != "主帖" && saved.Count(p=>p.Relation != "主帖") >= 6) break;
                    var file = await Attachments.Cover(web,photo,folder,budget.Token,true);
                    if (file == null && photo.EndsWith("?name=orig") && !budget.IsCancellationRequested)
                        file = await Attachments.Cover(web,photo.Replace("?name=orig","?name=large"),folder,budget.Token,true);
                    if (file != null)
                    {
                        var path = Path.Combine(folder,file);
                        StorePaths.NoReparse(path);
                        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path,ct)));
                        string? caption = photo.Contains("_thumb/") ? source.Relation+" · 视频封面" : null;
                        saved.Add(new(file,photo,source.Url,source.Relation,caption,digest));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is CaptureException or InputException or JsonException or InvalidOperationException
                or HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException) { /* Keep local images on a partial refresh. */ }
        }
        return saved.OrderBy(p=>p.Relation != "主帖").ToArray();
    }
}
