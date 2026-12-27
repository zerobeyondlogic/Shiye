using System.Text;
using Xunit;

namespace Shiye.Tests;

public sealed class PostLengthTests
{
    const string Link = "https://x.com/author/status/12345";
    const string Start = "测试这条公开帖子是否在末尾使用了省略号，并保留原文中完整的设备编号。";
    const string More = " <a href='https://t.co/tail'>https://t.co/tail</a>";
    const string Clip = " <a href='https://t.co/clip'>pic.twitter.com/clip</a>";
    sealed class Web(string html) : IPublicWeb
    {
        public string? Target,Full;
        public bool Note,Truncated;
        public string Owner="author";
        public int Lookups;
        public Task<Uri> ExpandShortLink(string url,CancellationToken ct) =>
            Task.FromResult(new Uri(Target??throw new CaptureException("短链未响应")));
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            string content;
            if (url.StartsWith("https://publish."))
                content=Json.Encode(new {url=Link,author_name="author",html=$"<blockquote><p>{html}</p></blockquote>"});
            else if (url.StartsWith("https://api.fxtwitter.com/"))
            {
                Lookups++;
                if (Full==null) throw new CaptureException("公开索引暂不可用");
                content=Json.Encode(new{tweet=new {id="12345",url=Link,text=Full,is_note_tweet=Note,truncated=Truncated,author=new{screen_name=Owner}}});
            }
            else throw new CaptureException("没有讨论索引");
            return Task.FromResult(new WebFile(new Uri(url),Encoding.UTF8.GetBytes(content),"application/json","utf-8"));
        }
    }
    [Theory]
    [InlineData("今日はここまで...")]
    [InlineData("后面再说…")]
    [InlineData("To be continued...")]
    [InlineData("还没结束……")]
    public async Task PunctuationAndPhotoAreNotTruncation(string body)
    {
        var web=new Web(body+Clip){ Full=body };
        var result=await Social.ReadX(web,new(Link),default);
        Assert.Equal(body,result.Body);
        Assert.Null(result.Warning);
        Assert.False(result.Discussion!.Expanded);
        Assert.Equal("https://t.co/clip",result.MediaLink);
        Assert.NotNull(result.PostMetadata);
        Assert.Equal(1,web.Lookups);
        web.Full=null;
        Assert.Null((await Social.ReadX(web,new(Link),default)).Warning);
        Assert.Null((await Social.ReadX(web,new(Link),default,false)).Warning);
        Assert.Equal(2,web.Lookups);
    }
    [Fact]
    public async Task OnlyALinkBackToThisPostSignalsAMissingContinuation()
    {
        var web=new Web(Start+"…"+More){Target=Link};
        Assert.Contains("截断",(await Social.ReadX(web,new(Link),default)).Warning);
        web.Target="https://example.org/essay";
        var ordinary=await Social.ReadX(web,new(Link),default);
        Assert.Null(ordinary.Warning);
        Assert.Contains(web.Target,ordinary.Body);
        web.Target="https://x.com/author/status/23567";
        Assert.Null((await Social.ReadX(web,new(Link),default,false)).Warning);
    }
    [Fact]
    public async Task ExplicitTruncationNeedsAMatchingPost()
    {
        var web=new Web(Start+"..."){Full=Start+"...",Truncated=true};
        Assert.Contains("截断",(await Social.ReadX(web,new(Link),default)).Warning);
        web.Owner="someone_else";
        Assert.Null((await Social.ReadX(web,new(Link),default)).Warning);
    }
    [Fact]
    public async Task AShortContinuationCanEndInPunctuation()
    {
        var web=new Web(Start+"…"+More){Target=Link,Full=Start+"最后几个字…",Note=true};
        var result=await Social.ReadX(web,new(Link),default);
        Assert.True(result.Discussion!.Expanded);
        Assert.Equal("FxTwitter",result.Discussion.TextSource);
        Assert.Null(result.Warning);
        Assert.Equal(web.Full,result.Body);
        web.Truncated=true;
        var partial=await Social.ReadX(web,new(Link),default);
        Assert.Contains("截断",partial.Warning);
        Assert.False(partial.Discussion!.Expanded);
    }
}
