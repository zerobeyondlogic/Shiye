using System.Net;
using Microsoft.Web.WebView2.Core;
using Xunit;

namespace Shiye.Tests;

public sealed class BackgroundBrowserTests
{
    static readonly Uri Page = new("https://www.shadertoy.com/view/Test01");

    [Theory]
    [InlineData("https://www.shadertoy.com/shadertoy", true)]
    [InlineData("https://www.shadertoy.com/other?token=secret", false)]
    [InlineData("https://www.shadertoy.com:8443/", false)]
    [InlineData("https://www.shadertoy.com.example.org/", false)]
    [InlineData("http://www.shadertoy.com/", false)]
    [InlineData("http://127.0.0.1:17361/", false)]
    [InlineData("file:///C:/Users/", false)]
    [InlineData("mailto:test@example.org", false)]
    public void RejectsNonPublicOrForeignRequests(string url, bool allowed)
        => Assert.Equal(allowed, BackgroundBrowser.SameOrigin(Page, url));

    [Fact]
    public void PinsTheHostWithoutPassingPageDataToTheBrowserCommandLine()
    {
        var args = BackgroundBrowser.BrowserArguments(Page, IPAddress.Parse("1.1.1.1"));
        Assert.Contains("MAP www.shadertoy.com 1.1.1.1, MAP * ~NOTFOUND", args);
        Assert.DoesNotContain("Test01", args);
        Assert.Throws<CaptureException>(() => BackgroundBrowser.BrowserArguments(Page, IPAddress.Loopback));
    }

    [Fact]
    public void StopsWritesAndForeignSubresources()
    {
        const CoreWebView2WebResourceContext ajax = CoreWebView2WebResourceContext.XmlHttpRequest;
        Assert.True(BackgroundBrowser.AllowRequest(Page, "https://www.shadertoy.com/shadertoy", "POST", ajax));
        Assert.False(BackgroundBrowser.AllowRequest(Page, "https://www.shadertoy.com/comment", "POST", ajax));
        Assert.False(BackgroundBrowser.AllowRequest(Page, "https://www.shadertoy.com/shadertoy", "DELETE", ajax));
        Assert.False(BackgroundBrowser.AllowRequest(Page, "https://localhost/shadertoy", "GET", ajax));
        Assert.False(BackgroundBrowser.AllowRequest(Page, "https://example.com/js", "GET", CoreWebView2WebResourceContext.Script));
        Assert.True(BackgroundBrowser.AllowRequest(Page, "https://www.shadertoy.com/js", "GET", CoreWebView2WebResourceContext.Script));
    }

    [Fact]
    public async Task CancelledWorkDoesNotStartAWebView()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BackgroundBrowser().Render(Page, new CancellationToken(true)));
    }

    sealed class Denied : IPublicWeb
    {
        public Task<WebFile> Read(string url, bool image, CancellationToken ct) =>
            throw PublicWeb.StatusFailure(new Uri(url), image, HttpStatusCode.Forbidden, "text/html");
    }

    // Opt in to a simulated HTTP denial followed by a real, invisible browser visit.
    // No storage, analyzer, desktop UI or user browser involved.
    [Fact]
    public async Task ReadPublicPageInInvisibleWebView()
    {
        if (Environment.GetEnvironmentVariable("SHIYE_RENDER_LIVE") != "1") return;
        var file = await PageFetch.Read(new Denied(), "https://example.org/", new BackgroundBrowser(), default);
        var page = Extract.Parse(file);
        Assert.Contains("Example Domain", page.Title);
        Assert.Contains("documentation examples", page.Body);
    }

    [Fact]
    public async Task PublicShaderReturnsCodeOrExplicitAccessDenial()
    {
        if (Environment.GetEnvironmentVariable("SHIYE_RENDER_LIVE") != "1") return;
        var id = Environment.GetEnvironmentVariable("SHIYE_RENDER_SHADER_ID");
        if (string.IsNullOrEmpty(id)) return;
        Assert.Matches("^[a-zA-Z0-9]{6}$", id);
        using var web = new PublicWeb();
        WebFile file;
        try { file = await PageFetch.Read(web, $"https://www.shadertoy.com/view/{id}", new BackgroundBrowser(), default); }
        catch (CaptureException error) when (error.Message.Contains("后台浏览器也被拒绝"))
        {
            Console.WriteLine("Live Shadertoy access denied in both clients. No verification page collected.");
            return;
        }
        var page = Extract.Parse(file);
        Assert.False(string.IsNullOrWhiteSpace(page.Title));
        Assert.False(string.IsNullOrWhiteSpace(page.Author));
        Assert.Contains("void mainImage", page.Body);
    }
}
