using System.Text;
using Xunit;

namespace Shiye.Tests;

public sealed class BilibiliTests : IDisposable
{
    const string Bv="BV1234567890";
    const string VideoUrl="https://www.bilibili.com/video/"+Bv+"/";
    const string Repository="https://github.com/example/paperbus";
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    public void Dispose()
    {
        if(Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    static object Pin(long mid=71,long oid=82,long member=71,string message="开源地址 "+Repository,
        object? jumps=null,long id=93,int type=1,bool marked=false)=>new{
            rpid=id,oid,type,mid,member=new{mid=member.ToString(),uname="作者"},
            reply_control=new {is_up_top=marked},content=new{message,jump_url=jumps}
        };

    sealed class Web:IPublicWeb
    {
        public object Replies=new{upper=new{top=Pin()},top_replies=new[]{Pin()},replies=new[]{Pin(700,member:700)}};
        public bool Offline,UseEmbedded;
        public int Requests;
        public string Description="用电子纸显示公交车到站时间。这是一条视频简介，项目物料和代码在作者置顶的评论里，可以从仓库阅读具体说明。";
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests++;
            var data=new{aid=82,bvid=Bv,owner=new{mid=71,name="作者"},title="公交站牌",desc=Description};
            WebFile File(string body,string mime="application/json",string? final=null)=>
                new(new Uri(final??url),Encoding.UTF8.GetBytes(body),mime,"utf-8");
            if(url is VideoUrl or "https://b23.tv/demo")
                return Task.FromResult(File("<script>window.__INITIAL_STATE__="+Json.Encode(new{videoData=data})+";other();</script>","text/html",VideoUrl));
            if(!UseEmbedded&&url.StartsWith("https://api.bilibili.com/x/web-interface/view?"))
                return Task.FromResult(File(Json.Encode(new{code=0,data})));
            if(url.StartsWith("https://api.bilibili.com/x/v2/reply?type=1&oid=82&"))
                return Task.FromResult(File(Offline?"""{"code":-1}""":Json.Encode(new{code=0,data=Replies})));
            throw new CaptureException("未读取页面");
        }
        public Task<Uri> ExpandShortLink(string url,CancellationToken ct)=>Task.FromResult(new Uri("https://gitee.com/examplelab/display"));
    }

    [Theory]
    [InlineData(VideoUrl,Bv)]
    [InlineData("https://m.bilibili.com/video/av123?p=1","av123")]
    [InlineData("https://bilibili.com/video/bv1234567890?x=1",Bv)]
    [InlineData("https://www.bilibili.com/ranking",null)]
    [InlineData("https://www.bilibili.com.example.org/video/BV1234567890/",null)]
    [InlineData("https://www.bilibili.com/video/BV1234567890/other",null)]
    public void RecognizesOnlyVideoPaths(string url,string? expected)=>Assert.Equal(expected,Bilibili.VideoId(new Uri(url)));

    [Fact]
    public async Task RejectsViewerPinsOtherArchivesAndOrdinaryReplies()
    {
        var web=new Web{Replies=new{
            upper=new{top=Pin(mid:72,member:72)},
            top=new{upper=Pin(oid:83)},
            top_replies=new[]{Pin(member:72),Pin(type:2),Pin(id:0)},
            replies=new[]{Pin()}
        }};
        var page=await Bilibili.Read(web,new Uri(VideoUrl),default,true);
        Assert.Empty(page.Discussion!.Posts);
        Assert.False(page.Discussion.Unavailable);
        Assert.Empty(page.Candidates);
        Assert.Equal(web.Description,page.Body);
        web.Replies=new{replies=new[]{Pin(marked:true)}};
        page=await Bilibili.Read(web,new Uri(VideoUrl),default,true);
        Assert.Equal(Repository,Assert.Single(Assert.Single(page.Discussion!.Posts).Repositories));
    }

    [Fact]
    public async Task CollectsRichTextAndShortLinksAndSupportsDisabling()
    {
        var web=new Web{UseEmbedded=true,Replies=new{top=new{upper=Pin(message:"项目主页 https://b23.tv/repository",
            jumps:new Dictionary<string,object>{{"查看代码",new {url=Repository+"/tree/main"}}})}}};
        var page=await Bilibili.Read(web,new Uri(VideoUrl),default,true);
        var pin=Assert.Single(page.Discussion!.Posts);
        Assert.Contains(Repository,pin.Repositories);
        Assert.Contains("https://gitee.com/examplelab/display",pin.Repositories);
        Assert.Equal(2,pin.Repositories.Length);
        Assert.True(pin.Verified);
        Assert.EndsWith("#reply93",pin.Url);
        Assert.Equal(3,web.Requests);
        web.Requests=0;web.UseEmbedded=false;
        var disabled=await Bilibili.Read(web,new Uri(VideoUrl),default,false);
        Assert.Null(disabled.Discussion);
        Assert.Equal(web.Description,disabled.Body);
        Assert.Equal(1,web.Requests);
        web.Offline=true;
        var offline=await Bilibili.Read(web,new Uri(VideoUrl),default,true);
        Assert.Equal(web.Description,offline.Body);
        Assert.True(offline.Discussion!.Unavailable);
        Assert.Null(offline.Warning);
    }

    [Fact]
    public async Task PinnedRepoFlowsToCloneAnalysisAndAttributionOnce()
    {
        using var db=new Library(paths);
        var web=new Web();
        var source=new Git();
        var model=new Model();
        await using var worker=new Collector(db,web,source,model);
        worker.Start();
        string id=worker.Add(new(Content:"https://b23.tv/demo"))[0].Id;
        async Task<Entry> Finished(){
            using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            while(Stage.Busy(db.Get(id).Status))await Task.Delay(15,ct.Token);
            return db.Detail(id);
        }
        var item=await Finished();
        Assert.Equal(Stage.Ready,item.Status);
        Assert.Equal("video",item.Kind);
        Assert.Equal(1,source.Count);
        Assert.Equal(Repository,Assert.Single(item.Repos).Url);
        Assert.Equal(Repository,Assert.Single(item.Candidates));
        Assert.Single(item.Discussion!.Posts);
        Assert.Contains("UP 主置顶评论",model.Prompt);
        Assert.Contains(Repository,model.Prompt);
        Assert.Contains("模型资料",model.Source);
        Assert.Contains("UP 主置顶评论",item.Report);
        Assert.Contains("#reply93",item.Report);
        Assert.DoesNotContain("经 X",item.Report);
        Assert.Contains(Repository,File.ReadAllText(Path.Combine(paths.Folder(item.Folder),"引用与回复.md")));
        web.Offline=true;
        worker.Retry(id,new());
        Assert.True((await Finished()).Discussion!.Cached);
        web.Offline=false;
        web.Replies=new{top_replies=Array.Empty<object>()};
        worker.Retry(id,new());
        Assert.Empty((await Finished()).Discussion!.Posts);
    }

    sealed class Git:IGitStore
    {
        public int Count;
        public Task<SourceCapture> Clone(string url,string folder,Repository[] previous,CancellationToken ct)
        {
            Count++;
            return Task.FromResult(new SourceCapture(new(url,"example/paperbus","c0ffee","源码\\paperbus"),"模型资料"));
        }
    }

    sealed class Model:IAnalyzer
    {
        public string Prompt="",Source="";
        public Task<Analysis> Analyze(Entry e,string source,CancellationToken ct)
        {
            Prompt=AnalysisEngine.Prompt(e,source);Source=source;
            return Task.FromResult(new Analysis("电子纸公交站牌","video","用电子纸显示到站时间。",["电子纸"],"## 说明\n\n项目资料。",Repository));
        }
    }
}
