using Xunit;

namespace Shiye.Tests;

public sealed class RenderedPageTests
{
    static readonly Uri Article = new("https://news.example.org/project/start");
    static readonly Uri Shader = new("https://www.shadertoy.com/view/Test01");

    [Fact]
    public void RenderedArticleKeepsMetadataAndRepositoryLinks()
    {
        const string html = """
            <title>公开项目说明</title>
            <meta name="author" content="示例作者">
            <meta property="og:image" content="../image.webp">
            <nav>登录</nav><article>这里是脚本渲染完成后的项目说明，提供完整的接线说明和工作原理，可以参考
            <a href="https://github.com/example/device">项目源码</a>。</article>
            """;
        var file = Assert.IsType<WebFile>(RenderedPage.Parse(Article, Json.Encode(new { html })));
        var page = Extract.Parse(file);
        Assert.Equal(Article.AbsoluteUri, page.Url);
        Assert.Equal("公开项目说明", page.Title);
        Assert.Equal("示例作者", page.Author);
        Assert.Equal("https://news.example.org/image.webp", page.CoverUrl);
        Assert.Equal("https://github.com/example/device", Assert.Single(page.Candidates).Url);
        Assert.DoesNotContain("登录", page.Body);
    }

    [Theory]
    [InlineData("<title>Loading</title><nav>Home</nav>")]
    [InlineData("<title>Just a moment...</title><article>Page protection in progress. Check back again in a few seconds.</article>")]
    [InlineData("<title>403 Forbidden</title>This website uses an automated service to protect itself from online threats.")]
    [InlineData("<title>Sign in | News</title>Create an account to get the latest information and manage your personalization options.")]
    [InlineData("<title>News</title>Before continuing, please verify that you are human. This process will only take a few seconds.")]
    [InlineData("<title>文档站</title>请先登录，你可以选择通过手机号或邮箱地址登录，登录成功后可以继续浏览或收藏这篇文章。")]
    public void RejectsEmptyShellsAndInterstitials(string html)
        => Assert.Null(RenderedPage.Parse(Article, Json.Encode(new { html })));

    [Fact]
    public void ShaderKeepsAllPassesAndLiteralCodeInsteadOfEditorChrome()
    {
        const string code = "void mainImage(out vec4 c, vec2 p) {\n\n    if (p.x < 5. && p.y > 2.) c=vec4(0.);\n    // </script><div>literal</div>\n}";
        var json = Json.Encode(new
        {
            title = "A <wave> & water", author = "A \"user\"", description = "Demo <from> GPU",
            cover = "/media/shaders/Test01.jpg",
            passes = new[] { new { name = "Common", code = "const float pi = 3.14;" }, new { name = "Image", code } }
        });
        var file = Assert.IsType<WebFile>(RenderedPage.Parse(Shader, json));
        var page = Extract.Parse(file);
        Assert.Equal("A <wave> & water", page.Title);
        Assert.Equal("A \"user\"", page.Author);
        Assert.Equal("Demo <from> GPU", page.Description);
        Assert.Equal("https://www.shadertoy.com/media/shaders/Test01.jpg", page.CoverUrl);
        Assert.Contains("GLSL · Common\nconst float pi = 3.14;", page.Body);
        Assert.EndsWith("GLSL · Image\n" + code, page.Body);
        Assert.DoesNotContain("</script><div>", file.Decode());
        Assert.Null(RenderedPage.Parse(Article, json));
    }

    [Fact]
    public void IncompleteShaderKeepsPollingAndIdentifiesTheMissingPass()
    {
        var json = Json.Encode(new
        {
            title = "Shader", passes = new[] { new { name = "Buffer A", code = "" },
                new { name = "Image", code = "void mainImage(out vec4 c, vec2 p) { c=vec4(0.); }" } }
        });
        var file = RenderedPage.Parse(Shader, json, out var body, out var complete);
        Assert.NotNull(file);
        Assert.False(complete);
        Assert.Contains("Buffer A\n未读取到此通道的源码", body);
    }

    [Fact]
    public void WaitsForShaderSourceEvenWhenEditorShellIsVisible()
    {
        var json = Json.Encode(new
        {
            html = "<title>Visual shader</title>Compile, pause, browse, reset, login. Support and feedback, community forum.",
            title = "Visual shader", passes = new[] { new { name = "Image", code = "" } }
        });
        Assert.Null(RenderedPage.Parse(Shader, json));
        Assert.Null(RenderedPage.Parse(Shader, "null"));
        Assert.Null(RenderedPage.Parse(Shader, """{"passes":[12]}"""));
    }
}
