using System.Net;
using System.Text;
using Xunit;
namespace Shiye.Tests;

public sealed class IntakeTests
{
    [Fact]
    public void MissingSpacesBetweenProjectLinksAreRepairedWithoutRewritingOriginal()
    {
        const string source="项目主页：https://field-map.github.io/GitHub 仓库（Apache-2.0）：https://github.com/demo/Field-Map论文全文：https://arxiv.org/html/2501.00001v2";
        string[] expected=["https://field-map.github.io/","https://github.com/demo/Field-Map","https://arxiv.org/html/2501.00001v2"];
        Assert.Equal(expected,Links.Extract(source));
        Assert.Equal(expected,Links.SourceLinks(source));
        Assert.Equal(expected[1],Assert.Single(Extract.Repositories(null,null,source,"地图")).Url);
        var record=Assert.Single(Intake.Parse(new(Content:source)));
        Assert.Equal(source,record.Original);
        Assert.Equal(expected,record.Related);
        Assert.Equal(Links.SeparateLabels(source),Links.SeparateLabels(Links.SeparateLabels(source)));
        Assert.Equal(new[]{"https://demo.io/","https://github.com/lab/file"},Links.Extract("https://demo.io/GitHub: https://github.com/lab/file"));
    }

    [Theory]
    [InlineData("https://example.org/合法中文路径/论文全文")]
    [InlineData("https://field-map.github.io/GitHub")]
    [InlineData("https://example.org/guide/GitHub 仓库：https://github.com/acme/project")]
    [InlineData("https://github.com/demo/GitHub 仓库：https://github.com/demo/next")]
    [InlineData("https://github.com/demo/Decode: https://example.org/")]
    [InlineData("https://example.com/search?q=GitHub 仓库：https://github.com/x/y")]
    [InlineData("https://example.com/page?return=https://github.com/x/y")]
    [InlineData("https://example.com/演示项目文档")]
    public void GenuinePathsStayIntact(string text)=>Assert.Equal(text,Links.SeparateLabels(text));

    [Fact]
    public void SharedVideoWithProjectLinksKeepsItsVideoAsThePrimarySource()
    {
        const string video="https://www.bilibili.com/video/BV1234567890/";
        var input=video+" 介绍与资料 https://example.org/info";
        var item=Assert.Single(Intake.Parse(new(Content:input)));
        Assert.Equal(video,item.Link.Url);
        Assert.Equal("https://example.org/info",Assert.Single(item.Related));
        Assert.Equal("text",Assert.Single(Intake.Parse(new(Content:input,Mode:"text"))).Link.Kind);
        Assert.Equal(2,Intake.Parse(new(Content:input,Mode:"split")).Length);
    }

    [Theory]
    [InlineData("https://github.com/Owner/Project.git/?utm_source=foo", "https://github.com/owner/project")]
    [InlineData("https://github.com/Owner/Project/tree/branch1", "https://github.com/Owner/Project/tree/branch1")]
    [InlineData("https://example.org/?q=%E4%B8%AD%E6%96%87&utm_campaign=123#doc", "https://example.org/?q=%E4%B8%AD%E6%96%87")]
    [InlineData("https://x.com/somebody/status/8495231256?s=20", "x:8495231256")]
    [InlineData("https://twitter.com/i/web/status/8495231256/photo/1", "x:8495231256")]
    [InlineData("https://www.xiaohongshu.com/discovery/item/641710800000000001aa146a?xsec_token=abc", "xhs:641710800000000001aa146a")]
    public void CanonicalKeys(string input,string key)=>Assert.Equal(key,Links.Normalize(input).Key);

    [Theory]
    [InlineData("https://github.com/sindresorhus/slugify/issues/1", "https://github.com/sindresorhus/slugify")]
    [InlineData("https://gitlab.com/group/team/code/-/blob/main/src/x.c", "https://gitlab.com/group/team/code")]
    [InlineData("https://codeberg.org/author/test.git", "https://codeberg.org/author/test")]
    [InlineData("https://gitee.com/user/repo/tree/branch", "https://gitee.com/user/repo")]
    [InlineData("https://github.com/topics/security",null)]
    [InlineData("https://github.com/a",null)]
    [InlineData("https://github.com/a/--help",null)]
    [InlineData("https://example.org/github.com/a/b",null)]
    [InlineData("https://github.com.attacker.net/a/b",null)]
    [InlineData("https://gitlab.com/group/repo/-/issues", "https://gitlab.com/group/repo")]
    public void RepositoryParsing(string input,string? expected)=>Assert.Equal(expected,Links.RepositoryUrl(input));

    [Theory]
    [InlineData("file:///C:/Windows")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.org/")]
    [InlineData("http://localhost/")]
    [InlineData("http://127.1")]
    [InlineData("http://2130706433/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:192.168.10.10]/")]
    [InlineData("http://10.0.0.8/")]
    [InlineData("https://192.168.1.1/a")]
    [InlineData("https://169.254.169.254/latest/")]
    [InlineData("https://10.0.0.1.nip.io:9090/")]
    [InlineData("https://u:p@example.org/")]
    [InlineData("https://example.com/?%74oken=redact")]
    [InlineData("https://example.com/?X-AmZ-Signature=redact")]
    public void NonPublicInputIsRejected(string url)=>Assert.Throws<InputException>(()=>Links.PublicUri(url));

    [Fact]
    public void PublicDnsAndTunRanges()
    {
        Assert.False(Links.PublicIp(IPAddress.Parse("198.18.0.8")));
        Assert.True(Links.PublicIp(IPAddress.Parse("198.18.0.8"),true));
        Assert.False(Links.PublicIp(IPAddress.Parse("192.168.1.2"),true));
        Assert.True(Links.PublicIp(IPAddress.Parse("1.1.1.1")));
        Assert.False(Links.PublicIp(IPAddress.Parse("fc00::1")));
    }

    [Fact]
    public void OriginalAndReferencesStayTogether()
    {
        string input="内容分析。参见 [文档](https://example.org/manual)\n以及开源实现 https://gitlab.com/demo/app。";
        var row=Assert.Single(Intake.Parse(new(Content:input)));
        Assert.Equal("text",row.Link.Kind);
        Assert.Empty(row.Link.Url);
        Assert.Equal(input,row.Original);
        Assert.Equal(new[]{"https://example.org/manual","https://gitlab.com/demo/app"},row.Related);
        Assert.Equal(2,Intake.Parse(new(Content:input,Mode:"split")).Length);
    }

    [Fact]
    public void UrlListAndSocialShareHaveDifferentGrouping()
    {
        var list=Intake.Parse(new(Content:"https://x.com/name/status/123\nhttps://www.example.com/docs/"));
        Assert.Equal(2,list.Length);
        var input="转一条分享 https://x.com/name/status/123，仓库 github.com/author/tool";
        var share=Assert.Single(Intake.Parse(new(Content:input)));
        Assert.Equal("post",share.Link.Kind);
        Assert.Equal(input,share.Original);
        Assert.Equal("https://github.com/author/tool",Assert.Single(share.Related));
        var red=Assert.Single(Intake.Parse(new(Content:"一款温湿度计！ http://xhslink.com/a/aAbBcC，复制本条消息，打开【小红书】查看笔记详情！")));
        Assert.Equal("https://xhslink.com/a/aAbBcC",red.Link.Url);
        Assert.Equal("post",red.Link.Kind);
        Assert.Contains("温湿度计",Intake.Caption(red.Original));
        Assert.DoesNotContain("复制本条消息",Intake.Caption(red.Original));
    }

    [Fact]
    public void ModelInputDoesNotIncludePrivateNotesOrShareSecrets()
    {
        var e=new Entry { Url="https://www.xiaohongshu.com/explore/test?xsec_token=secretvalue",
            Original="原文 https://example.com/?xsec_token=privatevalue&ok=1",Note="unique-personal-private-note",
            Supplement="公开补充内容",Body="真实内容"};
        string prompt=AnalysisEngine.Prompt(e,"");
        Assert.DoesNotContain("secretvalue",prompt);
        Assert.DoesNotContain("privatevalue",prompt);
        Assert.DoesNotContain(e.Note,prompt);
        Assert.Contains("公开补充内容",prompt);
        Assert.Contains("真实内容",prompt);
    }

    [Fact]
    public void PrefersOfficialRepositoryOverThemeAndNavigation()
    {
        var file=Html("https://tool.example.org","""
          <title>Tool — Welcome</title><nav><a href="https://github.com/brand/other">Sponsor</a></nav>
          <main><h1>Tool</h1><p>主文章。This is the primary text of a technical project.</p>
          <a href="https://github.com/demo/tool">Source code</a><script>alert('bad')</script></main>
          <footer><a href="https://github.com/other/template">Theme by</a></footer>
          """);
        var page=Extract.Parse(file);
        Assert.Contains("主文章",page.Body);
        Assert.DoesNotContain("alert",page.Body);
        Assert.Equal("https://github.com/demo/tool",Extract.BestRepo(page.Candidates));
        Assert.Single(page.Candidates);
        Assert.Null(Extract.BestRepo([new("a",7),new("b",7)]));
    }

    [Fact]
    public void XPostUsesTextAndAuthor()
    {
        string json=Json.Encode(new {author_name="Demo",html="""<blockquote><p>Hello<br>world! <a href="https://t.co/demo">example</a></p><a>date</a></blockquote>"""});
        var page=Social.ParseX(json,new Uri("https://x.com/demo/status/123"));
        Assert.Equal("Demo",page.Author);
        Assert.Contains("Hello\nworld!",page.Body);
        Assert.Contains("https://t.co/demo",page.Body);
        Assert.DoesNotContain("date",page.Body);
    }

    [Fact]
    public void RedPostReadsOnlyRequestedNoteAndNeverRunsScript()
    {
        var page=Social.ParseRed(Html("https://www.xiaohongshu.com/explore/641710800000000001aa146a","""
          <script>window.__INITIAL_STATE__={"cache":undefined,"note":{"noteDetailMap":{
          "another":{"note":{"title":"别的内容","desc":"错误内容"}},
          "641710800000000001aa146a":{"note":{"title":"测试分享","desc":"一些正文，含 undefined 字符串。","user":{"nickname":"测试作者"}}}
          }}}</script><button>去登录</button>
          """));
        Assert.Equal("测试分享",page.Title);
        Assert.Equal("测试作者",page.Author);
        Assert.Contains("undefined 字符串",page.Body);
        Assert.DoesNotContain("错误内容",page.Body);
    }

    [Theory]
    [InlineData("https://www.xiaohongshu.com/404","<title>小红书 - 你访问的页面不见了</title><div>其他内容</div>")]
    [InlineData("https://www.xiaohongshu.com/login","<title>小红书 - 你的生活兴趣社区</title><div>扫码登录</div>")]
    public void RedLoginMustNotBecomeAnArticle(string uri,string content)
        => Assert.Throws<CaptureException>(()=>Social.ParseRed(Html(uri,content)));

    [Fact]
    public void VeryLongTextClipsForAnalysisButPreservesOriginal()
    {
        var content="开头"+new string('长',140000)+"末尾";
        var row=Assert.Single(Intake.Parse(new(Content:content)));
        Assert.Equal(content,row.Original);
        var clip=Intake.Excerpt(content,48000);
        Assert.StartsWith("开头",clip);
        Assert.EndsWith("末尾",clip);
        Assert.True(clip.Length<49000);
        Assert.Throws<InputException>(()=>Intake.Parse(new(Content:new string('x',160001))));
    }

    static WebFile Html(string url,string body)=>new(new Uri(url),Encoding.UTF8.GetBytes(body),"text/html","utf-8");
}
