namespace Shiye;

internal interface IPageRenderer
{
    Task<WebFile?> Render(Uri address, CancellationToken ct);
}

internal sealed class BrowserAccessDenied : Exception;

internal static class PageFetch
{
    // Only the main bookmark goes through this method. API, attachment and other
    // auxiliary reads keep using IPublicWeb directly and never launch a browser.
    public static async Task<WebFile> Read(IPublicWeb web, string url, IPageRenderer? renderer, CancellationToken ct)
    {
        try { return await web.Read(url, false, ct); }
        catch (CaptureException error) when (renderer != null && error.ForbiddenPage is { } address)
        {
            ct.ThrowIfCancellationRequested();
            if (!Eligible(url) || !Eligible(address.AbsoluteUri)) throw;
            WebFile? rendered = null;
            try { rendered = await renderer.Render(address, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (BrowserAccessDenied)
            {
                ct.ThrowIfCancellationRequested();
                throw new CaptureException("网站返回 HTTP 403，后台浏览器也被拒绝访问或需要验证。可在「补充原文」中粘贴页面内容。");
            }
            catch (Exception) { /* Browser diagnostics may contain private URLs. */ }
            ct.ThrowIfCancellationRequested();
            return rendered ?? throw new CaptureException(error.Message + "后台浏览器重试后仍未取得可读内容。");
        }
    }

    static bool Eligible(string url)
    {
        Uri uri;
        try { uri = Links.PublicUri(url); }
        catch (InputException) { return false; }
        var host = uri.IdnHost.TrimEnd('.');
        bool Site(string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        if (uri.HostNameType != UriHostNameType.Dns ||
            Site("x.com") || Site("twitter.com") || Site("bilibili.com") || Site("b23.tv") ||
            Site("xiaohongshu.com") || Site("xhslink.com") ||
            host.StartsWith("api.", StringComparison.Ordinal) || Social.ForModel(url) != url) return false;
        var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/').ToLowerInvariant();
        if (path == "/api" || path.Contains("/api/") || host == "arxiv.org" && path.StartsWith("/pdf/")) return false;
        return Path.GetExtension(path) is not (".pdf" or ".json" or ".xml" or ".rss" or ".zip" or ".gz" or
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".svg" or ".webp" or ".avif" or ".bmp" or ".ico" or
            ".mp3" or ".ogg" or ".wav" or ".m4a" or ".flac" or ".mp4" or ".webm" or ".mov" or ".m3u8" or ".m4s");
    }
}
