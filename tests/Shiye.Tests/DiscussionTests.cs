using System.Text;
using Xunit;

namespace Shiye.Tests;
public sealed class DiscussionTests : IDisposable
{
    const string Root="https://x.com/maintainer/status/1000";
    const string A="https://github.com/owner/display";
    const string B="https://github.com/owner/recorder";
    const string Noise="https://github.com/person/unrelated";
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    public void Dispose()
    {
        if(Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }
    const string Body="A new pair of tools runs on a compact microcontroller. The first is for displays. The second is for data collection.";
    const string RawPage="""
      <div class="conversation"><div class="main-thread">
        <div class="main-tweet"><div class="timeline-item">
          <div class="tweet-date"><a href="/maintainer/status/1000#m">now</a></div>
          <div class="tweet-content">A new pair of tools runs on a compact microcontroller. The first is for displays. The second is for data collection. Complete project sources below.</div>
          <div class="quote"><a class="quote-link" href="/related/status/1100"></a><div class="quote-text">Context for the demo</div></div>
        </div></div>
        <div class="after-tweet">
          <div class="timeline-item"><a class="tweet-link" href="/maintainer/status/1001#m"></a>
            <div class="tweet-content">Display source <a href="https://github.com/owner/display">github.com/owner/disp…</a></div></div>
          <div class="timeline-item"><a class="tweet-link" href="/maintainer/status/1002#m"></a>
            <div class="tweet-content">Recorder source <a href="https://github.com/owner/recorder">github.com/owner/rec…</a></div></div>
        </div></div>
        <div class="replies">
          <div class="timeline-item"><a class="tweet-link" href="/visitor/status/1061#m"></a>
            <div class="tweet-content">Check mine <a href="https://github.com/person/unrelated">Other</a></div></div>
          <div class="timeline-item"><a class="tweet-link" href="/visitor/status/1062#m"></a>
            <div class="tweet-content">not useful</div></div>
        </div>
        <nav><a href="https://github.com/ignored/template">Source Code</a></nav>
      </div>
      """;

    static WebFile FileOf(string url,string html)=>new(new Uri(url),Encoding.UTF8.GetBytes(html),"text/html","UTF-8");

    sealed class Web:IPublicWeb
    {
        public bool IndexDown;
        public bool WrongAuthor;
        public int Requests;
        public string Html=RawPage;
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            Interlocked.Increment(ref Requests);
            if(url.StartsWith("https://www.nitter.gq/"))
            {
                if(IndexDown)throw new CaptureException("模拟断网");
                return Task.FromResult(FileOf(url,Html));
            }
            var decoded=Uri.UnescapeDataString(url);
            var (owner,id,content)=decoded switch
            {
                var v when v.Contains("/status/1000&")=>("maintainer","1000",Body+"… <a href='https://x.com/maintainer/status/1000'>Show more</a>"),
                var v when v.Contains("/status/1001&")=>(WrongAuthor?"other":"maintainer","1001","Display source <a href='https://t.co/dis'>x</a>"),
                var v when v.Contains("/status/1002&")=>("maintainer","1002","Recorder source <a href='https://t.co/rec'>y</a>"),
                var v when v.Contains("/status/1100&")=>("related","1100","Context for the demo"),
                var v when v.Contains("/status/1061&")=>("visitor","1061","Check mine <a href='https://t.co/other'>x</a>"),
                _=>throw new CaptureException("unknown request")
            };
            var json=Json.Encode(new{url=$"https://x.com/{owner}/status/{id}",author_name=owner,html=$"<blockquote><p>{content}</p></blockquote>"});
            return Task.FromResult(FileOf(url,json));
        }
        public Task<Uri> ExpandShortLink(string url,CancellationToken ct)=>
            Task.FromResult(new Uri(url switch{"https://t.co/dis"=>A,"https://t.co/rec"=>B,"https://t.co/other"=>Noise,_=>throw new InputException("invalid")}));
    }

    sealed class Git:IGitStore
    {
        public List<string> CloneCalls=[];
        public Task<SourceCapture> Clone(string url,string folder,Repository[] previous,CancellationToken ct)
        {
            CloneCalls.Add(url);
            var old=previous.FirstOrDefault(r=>r.Url==url);
            if(old!=null)return Task.FromResult(new SourceCapture(old,""));
            var name=new Uri(url).AbsolutePath.Trim('/');
            return Task.FromResult(new SourceCapture(new Repository(url,name,"81234","源码\\demo",Branch:"main"),"--- src/"+name+".c ---\nSAMPLE"));
        }
    }
    sealed class Review:IAnalyzer
    {
        public string? Used;
        public int SearchCount;
        public string[] Chosen=[A,B];
        public Task<string[]> FindReplies(Page page,CancellationToken ct)
        {
            SearchCount++;
            return Task.FromResult(new[]{"https://x.com/maintainer/status/1002","https://github.com/ignored/template","file:///local"});
        }
        public Task<string[]> ChooseRepositories(Entry e,string[] options,CancellationToken ct)=>Task.FromResult(Chosen);
        public Task<Analysis> Analyze(Entry item,string code,CancellationToken ct)
        {
            Used=code;
            return Task.FromResult(new Analysis("用单片机驱动屏幕和记录数据","post","两个项目分别展示输出和存储。",["硬件"],"## 参考资料\n\n芯片上实现的功能。",""));
        }
    }

    [Fact]
    public async Task ResolvesAuthorRepliesAndRetainsOnlyUsefulComments()
    {
        var page=await Social.ReadX(new Web(),new(Root),default);
        Assert.Contains("Complete project sources",page.Body);
        Assert.Equal(new[]{A,B},page.Candidates.Where(x=>x.Score>=85).Select(x=>x.Url));
        Assert.Contains(page.Candidates,c=>c.Url==Noise&&c.Score<10);
        Assert.Equal(4,page.Discussion!.Posts.Length);
        Assert.Contains(page.Discussion.Posts,p=>p.Relation=="引用帖"&&p.Verified);
        Assert.DoesNotContain(page.Candidates,c=>c.Url.Contains("template"));
    }

    [Fact]
    public async Task SwappedIdentityDoesNotGetTrusted()
    {
        var web=new Web{WrongAuthor=true};
        var page=await Social.ReadX(web,new(Root),default);
        Assert.DoesNotContain(page.Candidates,c=>c.Url==A&&c.Score>1);
        web.Html=RawPage.Replace("/status/1000#","/status/2000#");
        var swapped=await Social.ReadX(web,new(Root),default);
        Assert.Null(swapped.Discussion?.Index);
        Assert.DoesNotContain("Complete project sources",swapped.Body);
        Assert.NotNull(swapped.Warning);
    }

    [Fact]
    public async Task CacheAndToggleRequireMatchingPublicPost()
    {
        paths.Init();
        var web=new Web();
        var page=await Social.ReadX(web,new(Root),default,true,paths);
        Assert.False(page.Discussion?.Cached);
        web.IndexDown=true;
        var cached=await Social.ReadX(web,new(Root),default,true,paths);
        Assert.True(cached.Discussion?.Cached);
        Assert.Equal(2,cached.Candidates.Count(c=>c.Score>=90));
        web.Requests=0;
        var lookup=new Review();
        var reduced=await Social.ReadX(web,new(Root),default,false,paths,lookup);
        Assert.Empty(reduced.Candidates);
        Assert.Equal(1,web.Requests);
        Assert.Equal(0,lookup.SearchCount);
    }

    [Fact]
    public async Task SearchSuggestionsNeedVerificationAndCannotDirectlyAddRepos()
    {
        var web=new Web{IndexDown=true};
        var lookup=new Review();
        var page=await Social.ReadX(web,new(Root),default,true,null,lookup);
        Assert.Equal(1,lookup.SearchCount);
        Assert.Equal(B,Assert.Single(page.Candidates).Url);
        Assert.True(page.Discussion?.Searched);
    }

    [Fact]
    public async Task AllSourcesAreUsedBeforeAnalysisAndReusedOnRetry()
    {
        using var db=new Library(paths);
        var git=new Git();
        var review=new Review();
        await using var worker=new Collector(db,new Web(),git,review);
        worker.Start();
        var id=worker.Add(new(Content:Root))[0].Id;
        var item=await Done(db,id);
        Assert.Equal(Stage.Ready,item.Status);
        Assert.Equal(new[]{A,B},git.CloneCalls);
        Assert.Contains("owner/display.c",review.Used);
        Assert.Contains("owner/recorder.c",review.Used);
        Assert.Contains("https://x.com/maintainer/status/1002",item.Report);
        Assert.DoesNotContain(Noise,item.Report);
        Assert.True(File.Exists(Path.Combine(paths.Folder(item.Folder),"引用与回复.md")));
        Assert.Contains(id,db.Search("recorder").Keys);
        string firstSample=review.Used!;
        db.Edit(id,new(Title:"保留手工标题"));
        worker.Retry(id,new());
        var retry=await Done(db,id);
        Assert.Equal(firstSample,review.Used);
        Assert.Equal("保留手工标题",retry.Title);
        Assert.Equal(2,retry.CodeNotes.Length);
    }

    [Fact]
    public void IncomingQuotesRequireExactBacklink()
    {
        const string html="""
          <div class="timeline-item"><a class="tweet-link" href="/someone/status/412"></a>
            <div class="tweet-content"><a href="https://github.com/owner/recorder">recorder</a></div>
            <a class="quote-link" href="/maintainer/status/1000"></a></div>
          <div class="timeline-item"><a class="tweet-link" href="/other/status/900"></a>
            <div class="tweet-content"><a href="https://github.com/person/unrelated">unrelated</a></div>
            <a class="quote-link" href="/maintainer/status/10001"></a></div>
          """;
        var page=FileOf("https://www.nitter.gq/maintainer/status/1000/quotes",html);
        var item=Assert.Single(Social.IncomingQuotes(page,"1000"));
        Assert.Equal(B,Assert.Single(item.Repositories));
        Assert.False(item.Verified);
        Assert.Empty(Social.IncomingQuotes(page,"999"));
    }
    [Fact]
    public async Task CommentOnlyProjectIsSelectedBeforeReport()
    {
        var web=new Web{Html=RawPage.Replace("/maintainer/status/1001","/visitor/status/1001")
            .Replace("/maintainer/status/1002","/visitor/status/1002")};
        using var db=new Library(paths);
        var git=new Git();var review=new Review{Chosen=[Noise,"https://github.com/unknown/unseen"]};
        await using var worker=new Collector(db,web,git,review);
        worker.Start();
        var row=await Done(db,worker.Add(new(Content:Root))[0].Id);
        Assert.Equal(Noise,Assert.Single(git.CloneCalls));
        Assert.Contains("person/unrelated",review.Used);
        Assert.Contains("评论 @visitor",row.Report);
        Assert.Contains("unrelated",row.Title);
    }

    [Fact]
    public void StaticRedirectParsingRespectsSourceAndPrivateAddressChecks()
    {
        Assert.Equal(A,PublicWeb.ParseRedirect($"<noscript><META http-equiv='refresh' content='0;URL={A}'></noscript>").AbsoluteUri);
        Assert.Throws<InputException>(()=>PublicWeb.ParseRedirect("<meta http-equiv=refresh content='0;URL=http://127.0.0.1/secret'>"));
        Assert.Throws<CaptureException>(()=>PublicWeb.ParseRedirect("<script>alert('x')</script>"));
    }
    [Fact]
    public void ShortLinksInAdjacentAnchorsAreSeparated()
    {
        var page=Social.ParseX(Json.Encode(new{author_name="Someone",html="<blockquote><p>A<a href='https://t.co/a'>a</a><a href='https://t.co/b'>b</a></p></blockquote>"}),new(Root));
        Assert.Equal(new[]{"https://t.co/a","https://t.co/b"},Links.Extract(page.Body));
    }

    static async Task<Entry> Done(Library db,string id)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while(Stage.Busy(db.Get(id).Status))await Task.Delay(12,timeout.Token);
        return db.Get(id);
    }
}
