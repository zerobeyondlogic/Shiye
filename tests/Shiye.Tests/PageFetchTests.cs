using System.Net;
using Xunit;

namespace Shiye.Tests;

public sealed class PageFetchTests
{
    const string Original = "https://example.org/go/42";
    const string Final = "https://www.shadertoy.com/view/Test01";

    static WebFile Html(Uri address) => new(address, "<article>Rendered</article>"u8.ToArray(), "text/html", "utf-8");
    static CaptureException Forbidden(string url = Final) =>
        PublicWeb.StatusFailure(new(url), false, HttpStatusCode.Forbidden, "text/html");

    sealed class Web(Exception? error = null) : IPublicWeb
    {
        public int Reads;
        public Task<WebFile> Read(string url, bool image, CancellationToken ct)
        {
            Reads++;
            Assert.False(image);
            if (error != null) throw error;
            return Task.FromResult(Html(new(url)));
        }
    }

    sealed class Browser(Func<Uri,WebFile?> render) : IPageRenderer
    {
        public readonly List<Uri> Visits = [];
        public Task<WebFile?> Render(Uri address, CancellationToken ct)
        {
            Visits.Add(address);
            return Task.FromResult(render(address));
        }
    }

    [Theory]
    [InlineData(Final)]
    [InlineData("https://arxiv.org/abs/1234.56789")]
    [InlineData("https://github.com/example/repo")]
    public async Task ForbiddenPageRendersTheFinalDestinationOnce(string final)
    {
        var web = new Web(Forbidden(final));
        var browser = new Browser(Html);
        var result = await PageFetch.Read(web, Original, browser, default);
        Assert.Equal(1, web.Reads);
        Assert.Equal(final, Assert.Single(browser.Visits).AbsoluteUri);
        Assert.Equal("Rendered", Extract.Parse(result).Body);
    }

    [Fact]
    public async Task DirectSuccessAndUnrelatedErrorsKeepTheirNormalBehaviour()
    {
        var browser = new Browser(Html);
        Assert.Equal(Original, (await PageFetch.Read(new Web(), Original, browser, default)).Address.AbsoluteUri);
        foreach (var error in new[] {
            new CaptureException("HTTP 403"),
            PublicWeb.StatusFailure(new(Final), false, HttpStatusCode.NotFound, "text/html"),
            PublicWeb.StatusFailure(new(Final), false, HttpStatusCode.Forbidden, "application/json"),
            PublicWeb.StatusFailure(new(Final), false, HttpStatusCode.Forbidden, "application/pdf"),
            PublicWeb.StatusFailure(new(Final), true, HttpStatusCode.Forbidden, "text/html")
        })
            Assert.Same(error, await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(new Web(error), Original, browser, default)));
        Assert.Empty(browser.Visits);
    }

    [Theory]
    [InlineData("https://example.org/file.PDF?download=true")]
    [InlineData("https://arxiv.org/pdf/1234.56789")]
    [InlineData("https://example.org/image.webp")]
    [InlineData("https://example.org/clip.mp4")]
    [InlineData("https://example.org/api/data")]
    [InlineData("https://api.example.org/query")]
    [InlineData("https://example.org/view?token=redacted")]
    [InlineData("https://127.0.0.1/internal")]
    [InlineData("https://x.com/user/status/1234")]
    [InlineData("https://www.bilibili.com/opus/1234")]
    [InlineData("https://www.bilibili.com/video/av1234")]
    [InlineData("https://www.xiaohongshu.com/explore/1234")]
    public async Task ChecksBothOriginalAndFinalAddress(string excluded)
    {
        var browser = new Browser(Html);
        await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(new Web(Forbidden()), excluded, browser, default));
        await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(new Web(Forbidden(excluded)), Original, browser, default));
        Assert.Empty(browser.Visits);
    }

    [Fact]
    public async Task BrowserFailurePreserves403WithoutDisclosingInternalDiagnostics()
    {
        var error = Forbidden();
        var web = new Web(error);
        Assert.Same(error, await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(web, Original, null, default)));
        foreach (var browser in new[] { new Browser(_ => null), new Browser(_ => throw new InvalidOperationException("diagnostics")) })
        {
            var failure = await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(web, Original, browser, default));
            Assert.StartsWith(error.Message, failure.Message);
            Assert.Contains("浏览器", failure.Message);
            Assert.DoesNotContain("diagnostics", failure.Message);
            Assert.Single(browser.Visits);
        }
    }

    [Fact]
    public async Task RejectedBrowserVisitDoesNotRetryOrReportSuccess()
    {
        var browser = new Browser(_ => throw new BrowserAccessDenied());
        var web = new Web(PublicWeb.StatusFailure(new Uri(Final), false, HttpStatusCode.Forbidden, "text/plain"));
        var failure = await Assert.ThrowsAsync<CaptureException>(() => PageFetch.Read(web, Original, browser, default));
        Assert.Contains("403", failure.Message);
        Assert.Contains("验证", failure.Message);
        Assert.Single(browser.Visits);
        Assert.Equal(1, web.Reads);
    }

    [Fact]
    public async Task CancellationWinsEvenIfTheBrowserReturnsNoResult()
    {
        using var stop = new CancellationTokenSource();
        var browser = new Browser(_ => { stop.Cancel(); return null; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PageFetch.Read(new Web(Forbidden()), Original, browser, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PageFetch.Read(new Web(Forbidden()), Original, browser, stop.Token));
        Assert.Single(browser.Visits);
    }
}
