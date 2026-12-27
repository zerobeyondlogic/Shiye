using System.Text;
using Xunit;

namespace Shiye.Tests;

public sealed class EditorialTests
{
    [Theory]
    [InlineData("🔥彻底刷新认知了！用 C++ 处理 2.1 GHz 信号，建议先收藏！","用 C++ 处理 2.1 GHz 信号")]
    [InlineData("重磅发布：采样率为 128–1024 Hz。👇","采样率为 128–1024 Hz。")]
    [InlineData("Wow! A tool for measuring LTE latency.","A tool for measuring LTE latency.")]
    [InlineData("用 GPT-6.3 识别笔迹。赶紧收藏！","用 GPT-6.3 识别笔迹。")]
    [InlineData("ESP32 用于传感器数据转发","ESP32 用于传感器数据转发")]
    [InlineData("校准后准确率从 79.9% 降到 72.8%","校准后准确率从 79.9% 降到 72.8%")]
    [InlineData("关注点是未见用户的识别率","关注点是未见用户的识别率")]
    public void CleanFramingOnly(string raw,string expected) => Assert.Equal(expected,Editorial.Draft(raw,200));

    [Fact]
    public void OriginalSubmissionIsIntactAndCannotBeReplacedWithAHook()
    {
        const string raw="彻底刷新认知了！\n\n用传感器记录笔尖运动。建议先收藏！";
        var entry=Assert.Single(Intake.Parse(new(Content:raw)));
        Assert.Equal(raw,entry.Original);
        Assert.Equal("用传感器记录笔尖运动。",entry.Link.Title);
        var prompt=AnalysisEngine.Prompt(new(){Kind="text",Original=raw},"");
        Assert.Contains("彻底刷新认知了",prompt);
        Assert.Contains("中性语言",prompt);
        Assert.Contains("样本量",prompt);
        Assert.DoesNotContain("专门指出标题党",prompt);
    }

    [Fact]
    public void SummaryStartsWithTheMethodEvenIfTheModelEchoesAReaction()
    {
        const string code="```text\n震惊！\nif (!!flag) send();\n```";
        var analysis=new Analysis("🔥重磅发布：单片机电量监测","post","彻底刷新认知了！用单片机测量剩余电量。建议先收藏！",
            ["震惊","电量监测","ESP32"],"## 重磅：测试结果\n\n作者自测 45 次，准确率为 80%。\n\n建议先收藏！\n\n"+code,"")
            {Finding="太牛了！作者报告 45 次测试的准确率为 80%。"};
        string output=Json.Encode(new{type="item.completed",item=new{type="agent_message",text=Json.Encode(analysis)}});
        var result=AnalysisEngine.Parse(Codex.ReadResult(new RunResult(0,output,"")),[]);
        Assert.Equal("单片机电量监测",result.Title);
        Assert.Equal("用单片机测量剩余电量。",result.Summary);
        Assert.Equal("作者报告 45 次测试的准确率为 80%。",result.Finding);
        Assert.Equal(new[]{"电量监测","ESP32"},result.Tags);
        Assert.StartsWith("## 测试结果",result.Markdown);
        Assert.DoesNotContain("收藏",result.Markdown);
        Assert.Contains(code,result.Markdown);
        var e=new Entry { Title=result.Title, Summary=result.Summary, Kind="post",Url="https://x.com/abc/status/123",
            SourceTitle="彻底刷新认知了！",Author="abc",Host="x.com",Body="彻底刷新认知了！原帖"};
        Assert.DoesNotContain("刷新认知",AnalysisEngine.Report(e,result,"资料"));
        Assert.Contains("刷新认知",e.Body);
    }

    const string Url="https://x.com/editor/status/123456";
    [Fact]
    public void CompanionRepositoryDoesNotReplaceTheMainSubject()
    {
        const string title="PulseNote：将传感器读数转成波形图";
        var repo=new Repository("https://github.com/demo/logger-mcp","demo/logger-mcp","abc");
        Assert.Equal(title,AnalysisEngine.DescriptiveTitle(title,[repo]));
        Assert.StartsWith("logger-mcp：",AnalysisEngine.DescriptiveTitle("用 MCP 调用工具",[repo]));
    }
    const string Start="这篇帖子的开头有完整的设备名称和测试条件，包含足够多的文字来核对后续长文";
    const string Full=Start+"。最终完成了 45 次测试，记录了各次运行时间。";
    static Page Embed()=>Social.ParseX(Json.Encode(new{author_name="editor",html=$"<blockquote><p>{Start}…</p></blockquote>"}),new(Url));
    static WebFile Data(string text,string owner="editor",string id="123456",bool note=true,bool hidden=false)=>
        new(new Uri("https://api.fxtwitter.com/editor/status/123456"),
            Encoding.UTF8.GetBytes(Json.Encode(new {tweet=new{id,url=Url,text,is_note_tweet=note,author=new{screen_name=owner,@protected=hidden}}})),
            "application/json",null);

    [Fact]
    public void LongTextNeedsTheExactPostAuthorAndVisiblePrefix()
    {
        var page=Embed();
        Assert.Equal(Full,Social.CheckPostText(Data(Full),page)?.Expansion);
        Assert.Null(Social.CheckPostText(Data(Full,owner:"imposter"),page));
        Assert.Null(Social.CheckPostText(Data(Full,id:"123"),page));
        Assert.Null(Social.CheckPostText(Data(Full,note:false),page));
        Assert.Null(Social.CheckPostText(Data(Full,hidden:true),page));
        Assert.Null(Social.CheckPostText(Data(Full.Replace("后续长文","其他内容")),page));
        Assert.Equal(Full+"…",Social.CheckPostText(Data(Full+"…"),page)?.Expansion);
        Assert.Null(Social.CheckPostText(Data(Full),page with{Body="太强了…"}));
        Assert.Null(Social.CheckPostText(Data(Full),page with{Body=Start}));
    }

    [Fact]
    public async Task PublicLongPostRecoversTestConditionsAndDoesNotRequireReplyIndex()
    {
        var web=new Web();
        var full=await Social.ReadX(web,new(Url),default);
        Assert.Equal(Full,full.Body);
        Assert.True(full.Discussion?.Expanded);
        Assert.Equal("FxTwitter",full.Discussion?.TextSource);
        Assert.Null(full.Warning);
        web.Calls=0;
        var shortPost=await Social.ReadX(web,new(Url),default,false);
        Assert.Equal(1,web.Calls);
        Assert.DoesNotContain("45 次",shortPost.Body);
        Assert.Contains("截断",shortPost.Warning);
    }
    sealed class Web:IPublicWeb
    {
        public int Calls;
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            Calls++;
            if (url.StartsWith("https://publish."))return Task.FromResult(new WebFile(new(url),
                Encoding.UTF8.GetBytes(Json.Encode(new {url=Url,author_name="editor",html=$"<blockquote><p>{Start}… <a href='{Url}'>查看全文</a></p></blockquote>"})),"application/json",null));
            if (url.StartsWith("https://api.fxtwitter.com/"))return Task.FromResult(Data(Full));
            throw new CaptureException("公开讨论不可用");
        }
    }
}
