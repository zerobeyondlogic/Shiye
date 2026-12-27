using Xunit;
namespace Shiye.Tests;

public sealed class Live
{
    [Fact]
    public async Task InspectPublicThread()
    {
        if(Environment.GetEnvironmentVariable("SHIYE_THREAD_URL") is not {} url) return;
        using var web=new PublicWeb();
        var cache=Environment.GetEnvironmentVariable("SHIYE_THREAD_CACHE");
        var result=await Social.ReadX(web,new Uri(url),CancellationToken.None,true,cache==null?null:new StorePaths(cache));
        Console.WriteLine(Json.Encode(new {result.Warning, length=result.Body.Length,result.Candidates, posts=result.Discussion?.Posts.Select(p=>new{p.Url,p.Relation,p.Verified,p.Repositories})}));
        Assert.True(result.Discussion?.Expanded);
        Assert.True(result.Candidates.Count(c=>c.Score>=90)>=3);
    }
    // Explicit opt-in only, because this test uses network, disk space and real Codex usage.
    [Fact]
    public async Task CollectPublicSources()
    {
        var root = Environment.GetEnvironmentVariable("SHIYE_LIVE");
        if (string.IsNullOrEmpty(root)) return;
        var paths = new StorePaths(Path.GetFullPath(root));
        using var db = new Library(paths);
        using var web = new PublicWeb();
        await using var collector = new Collector(db, web, new GitStore(paths), new AnalysisEngine(paths));
        collector.Start();
        string[] urls = ["https://github.com/markedjs/marked", "https://picocss.com/", "https://www.sqlite.org/index.html"];
        var added = collector.Add(new(urls));
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        while (db.Pending().Length > 0) await Task.Delay(1000, limit.Token);
        var results = added.Select(x => db.Get(x.Id)).ToArray();
        foreach (var e in results)
        {
            Console.WriteLine($"{e.Url} · {e.Status} · {e.Title} · {e.Report.Length} · {e.Repos.FirstOrDefault()?.Commit} · {string.Join(", ",e.Issues)}");
        }
        Assert.All(results, e => Assert.True(e.Report.Length > 180, e.Status + ": " + string.Join(", ",e.Issues)));
        Assert.All(results.Take(2), e => Assert.True(e.Repos.Any(r => r.Commit != null), "missing repo: " + e.Url));
        Assert.Contains(results[0].Id, db.Search("Markdown").Keys);
    }
}
