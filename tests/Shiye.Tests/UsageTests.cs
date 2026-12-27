using System.Text.Json;
using Xunit;
namespace Shiye.Tests;

public sealed class UsageTests : IDisposable
{
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    public void Dispose()
    {
        if(Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    [Fact]
    public void ReadsOnlyCompletedTurnsAndDoesNotDoubleCountCachedOrReasoningTokens()
    {
        var stream="""
            {"type":"item.completed","item":{"type":"agent_message","text":"example"}}
            {"type":"turn.completed","usage":{"input_tokens":2048,"cached_input_tokens":1500,"output_tokens":240,"reasoning_output_tokens":120}}
            invalid
            {"type":"turn.completed","usage":{"input_tokens":600,"output_tokens":120}}
            """;
        var rows=TokenCount.FromCodex(stream).ToArray();
        Assert.Equal(2,rows.Length);
        Assert.Equal(new TokenCount(2048,240,1500,2288),rows[0]);
        Assert.Equal(new TokenCount(600,120,null,720),rows[1]);
        Assert.Equal(TokenCount.Unknown,Assert.Single(TokenCount.FromCodex("")));
        using var json=JsonDocument.Parse("""
            {"usage":{"prompt_tokens":3000,"completion_tokens":400,"total_tokens":3400,
            "prompt_tokens_details":{"cached_tokens":2780},"completion_tokens_details":{"reasoning_tokens":200}}}
            """);
        Assert.Equal(new TokenCount(3000,400,2780,3400),TokenCount.FromResponse(json.RootElement));
    }

    [Fact]
    public void TotalsPersistAcrossRestartAndIncludeRetriesButNotOtherApps()
    {
        string id;
        using(var db=new Library(paths))
        {
            id=db.Add(new(Content:"一个测试记录"))[0].Id;
            Assert.Equal(0,db.Detail(id).Usage!.Calls);
            var now=DateTimeOffset.Now;
            db.RecordUsage(id,"Codex",ModelTask.Report,new(80,20,10,100),now.AddDays(-35));
            db.RecordUsage(id,"Codex",ModelTask.Report,new(70,10,60,80),now.AddDays(-5));
            db.RecordUsage(id,"Codex",ModelTask.Repositories,new(45,5,null,50),now);
            db.RecordUsage(id,"DeepSeek · deepseek-flash",ModelTask.Report,new(10,5,0,15),now);
            db.RecordUsage(null,"兼容 API · local",ModelTask.Test,TokenCount.Unknown,now);
            db.RecordUsage(null,"兼容 API · local",ModelTask.Test,new(null,null,null,11),now);
            db.Change(id,e=>e.Trashed=now);
        }
        using var restored=new Library(paths);
        Assert.Equal(76,restored.Usage("today").Totals.Total);
        Assert.Equal(156,restored.Usage("month").Totals.Total);
        var all=restored.Usage("all");
        Assert.Equal(new UsageSummary(6,1,256,205,40,70),all.Totals);
        Assert.Equal(3,all.Services.Length);Assert.Equal(3,all.Tasks.Length);
        Assert.Equal(245,restored.Detail(id).Usage!.Total);
        Assert.Equal(4,restored.Detail(id).Usage!.Calls);
        Assert.Throws<InputException>(()=>restored.Usage("invalid"));
        Assert.Null(restored.Get(id).Usage);
    }
}
