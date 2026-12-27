using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;
namespace Shiye.Tests;

public sealed class ProviderTests : IDisposable
{
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    readonly string secret="test-"+Guid.NewGuid().ToString("N");
    public void Dispose()
    {
        if(Directory.Exists(paths.Root) && Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    [Fact]
    public void ProtectsCredentialsPerProviderAndEndpointAndKeepsLegacyPreferences()
    {
        using(var db=new Library(paths))
        {
            var legacy=Json.Decode<Preferences>("""{"notifications":false,"autoAnalyze":true}""");
            Assert.Equal("codex",legacy.Provider);
            var p=Providers.Configure(legacy,new("deepseek",ApiKey:secret));
            Assert.Equal("deepseek-flash",p.DeepSeek!.Model);
            Assert.Equal(secret,Providers.Key("deepseek",p.DeepSeek));
            Assert.DoesNotContain(secret,Json.Encode(p));
            Assert.DoesNotContain(secret,Json.Encode(Providers.Describe(p)));
            Assert.DoesNotContain(p.DeepSeek.ProtectedKey!,Json.Encode(Providers.Describe(p)));
            Assert.Throws<CaptureException>(()=>Providers.Key("compatible",p.DeepSeek));
            Assert.Throws<CaptureException>(()=>Providers.Key("deepseek",p.DeepSeek with { BaseUrl="https://nowhere.invalid" }));
            var q=Providers.Configure(p,new("compatible","https://example.org/v1/chat/completions/","model:1",ApiKey:secret));
            Assert.Equal("https://example.org/v1",q.Compatible!.BaseUrl);
            Assert.Throws<InputException>(()=>Providers.Configure(q,new("compatible","https://example.org/other","model:1")));
            var local=Providers.Configure(q,new("compatible","http://127.0.0.1:9999/v1","local/model"));
            Assert.Null(local.Compatible!.ProtectedKey);
            db.SetSettings(q);
        }
        using var again=new Library(paths);
        var saved=again.Settings;
        Assert.Equal(secret,Providers.Key("compatible",saved.Compatible!));
        var switched=Providers.Configure(saved,new("deepseek",Model:"deepseek-v4-pro"));
        Assert.Equal(secret,Providers.Key("deepseek",switched.DeepSeek!));
        Assert.Throws<InputException>(()=>Providers.Configure(saved,new("deepseek",Model:"deepseek-v4-pro",Images:true)));
        Assert.False(switched.Notifications);
        var removed=Providers.Forget(switched,"deepseek");
        Assert.Equal("local",removed.Provider);Assert.Null(removed.DeepSeek);Assert.NotNull(removed.Compatible);
        Assert.Null(Providers.ForJob(paths,removed));
    }

    [Theory]
    [InlineData("http://example.com/v1")]
    [InlineData("https://user@host.test")]
    [InlineData("https://host.test/v1?apikey=fake")]
    [InlineData("https://host.test/v1#fragment")]
    [InlineData("file:///C:/tmp")]
    [InlineData("http://127.0.0.1.example.com/v1")]
    [InlineData("javascript:example")]
    public void RejectsUnsafeEndpoints(string url)
        =>Assert.Throws<InputException>(()=>Providers.Configure(new(),new("compatible",url,"test",ApiKey:secret)));

    [Fact]
    public async Task DeepSeekRouteBuildsStructuredJsonWithoutPrivateNotesAndUsesApiMeter()
    {
        using var db=new Library(paths);
        var p=Providers.Configure(new(),new("deepseek",ApiKey:secret));
        var item=new Entry{Body="公开的显示屏资料",Note="仅存本机的笔记",Kind="article",Candidates=["https://github.com/example/reader"]};
        var reply=Json.Encode(new Analysis("节能显示屏","article","用电子纸显示状态。",["电子纸"],"## 说明\n\n测试。","https://github.com/unknown/other"){ Finding="更新后断电仍能显示。" });
        var handler=new Stub(Response(reply,19,5,3));
        using var http=new HttpClient(handler);
        var engine=new AnalysisEngine(paths,Providers.Client(p,http,db.Meter(item.Id)));
        Assert.False(engine.SupportsSearch);
        var result=await engine.Analyze(item,"",default);
        Assert.Equal("更新后断电仍能显示。",result.Finding);
        Assert.Equal("",result.Repository);
        Assert.Equal("https://api.deepseek.com/chat/completions",handler.Url);
        Assert.Equal("Bearer "+secret,handler.Auth);
        Assert.DoesNotContain(secret,handler.Body);
        Assert.DoesNotContain(item.Note,handler.Body);
        Assert.Contains("公开的显示屏资料",handler.Body);
        using var json=JsonDocument.Parse(handler.Body);
        Assert.Equal("json_object",json.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("disabled",json.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("deepseek-flash",json.RootElement.GetProperty("model").GetString());
        var usage=db.Usage("today");
        Assert.Equal(24,usage.Totals.Total);Assert.Equal(3,usage.Totals.Cached);
        Assert.Equal("Report",Assert.Single(usage.Tasks).Name);
        Assert.Equal("DeepSeek · deepseek-flash",Assert.Single(usage.Services).Name);
    }

    [Fact]
    public async Task CompatibleModelSupportsOptionalImagesAndUnreportedUsage()
    {
        using var db=new Library(paths);
        var p=Providers.Configure(new(),new("compatible","http://localhost:8080/v1","local-test",Images:true));
        var stub=new Stub(Json.Encode(new {choices=new[]{new{message=new{content="```json\n{\"ok\":true}\n```"}}}}));
        using var http=new HttpClient(stub);
        var client=Providers.Client(p,http,db.Meter(null));
        await client.Probe(default);
        Assert.Equal("http://localhost:8080/v1/chat/completions",stub.Url);
        Assert.Null(stub.Auth);
        Assert.DoesNotContain("thinking",stub.Body);
        Assert.Equal(1,db.Usage(null).Totals.Missing);
        Assert.Null(db.Usage("all").Totals.Total);
        await client.Complete("describe","{}",default,ModelTask.Report,[(new("配图-abc.jpg","", "","主帖"),new byte[]{1,2,3})]);
        Assert.Contains("image_url",stub.Body);Assert.Contains("data:image/jpeg;base64,AQID",stub.Body);
        var text=Providers.Client(p with{Compatible=p.Compatible! with{Images=false}},http);
        await text.Complete("describe","{}",default,ModelTask.Report,[(new("配图-abc.jpg","","","主帖"),new byte[]{1,2,3})]);
        Assert.DoesNotContain("image_url",stub.Body);
    }

    [Fact]
    public async Task OptionalLookupsRejectMalformedResultsAndCountReturnedUsage()
    {
        using var db=new Library(paths);
        var prefs=Providers.Configure(new(),new("compatible","http://localhost:8888/v1","example"));
        using var bad=new HttpClient(new Stub(Response("{}",10,1,0)));
        var engine=new AnalysisEngine(paths,Providers.Client(prefs,bad,db.Meter(null)));
        string[] urls=["https://github.com/demo/reader"];
        await Assert.ThrowsAsync<CaptureException>(()=>engine.ChooseRepositories(new Entry(),urls,default));
        var facts=new MatchFacts("电子纸到站屏",["电子纸"]);
        await Assert.ThrowsAsync<CaptureException>(()=>engine.Compare(facts,[facts],default));
        using var good=new HttpClient(new Stub(Response(Json.Encode(new { urls=new[]{urls[0],"https://example.org/fake"} }),9,2,0)));
        engine=new AnalysisEngine(paths,Providers.Client(prefs,good,db.Meter(null)));
        Assert.Equal(urls,await engine.ChooseRepositories(new Entry(),urls,default));
        var totals=db.Usage("all");
        Assert.Equal(33,totals.Totals.Total);
        Assert.Equal(22,totals.Tasks.Single(t=>t.Name=="Repositories").Usage.Total);
        Assert.Equal(11,totals.Tasks.Single(t=>t.Name=="References").Usage.Total);
    }

    [Fact]
    public async Task ErrorMessagesNeverEchoApiErrorsOrResponseBodies()
    {
        var p=Providers.Configure(new(),new("deepseek",ApiKey:secret));
        foreach(var code in new[]{302,400,401,402,403,404,413,429,500,503})
        {
            using var http=new HttpClient(new Stub(secret,(HttpStatusCode)code));
            var err=await Assert.ThrowsAsync<CaptureException>(()=>Providers.Client(p,http).Probe(default));
            Assert.DoesNotContain(secret,err.Message);
        }
        using var db=new Library(paths);
        using var bad=new HttpClient(new Stub(Response("not valid JSON",7,9,4)));
        await Assert.ThrowsAsync<CaptureException>(()=>Providers.Client(p,bad,db.Meter(null)).Probe(default));
        Assert.Equal(16,db.Usage("today").Totals.Total);
        using var echo=new HttpClient(new Stub(Response(Json.Encode(new{ok=true,token=secret}),1,2,0)));
        await Assert.ThrowsAsync<CaptureException>(()=>Providers.Client(p,echo).Probe(default));
    }

    static string Response(string content,int input,int output,int cache) => Json.Encode(new {
        choices=new[]{new {finish_reason="stop",message=new {content}}},
        usage=new {prompt_tokens=input,completion_tokens=output,prompt_cache_hit_tokens=cache,total_tokens=input+output} });

    sealed class Stub(string reply,HttpStatusCode status=HttpStatusCode.OK):HttpMessageHandler
    {
        public string? Auth, Url;
        public string Body="";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Auth=request.Headers.Authorization?.ToString();
            Url=request.RequestUri!.AbsoluteUri;
            Body=await request.Content!.ReadAsStringAsync(ct);
            return new(status){Content=new StringContent(reply,Encoding.UTF8,"application/json")};
        }
    }
}
