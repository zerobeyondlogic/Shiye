using System.Text;
using Xunit;
namespace Shiye.Tests;

public sealed class LibraryTests : IDisposable
{
    readonly StorePaths paths;
    public LibraryTests()
    {
        paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    }
    public void Dispose()
    {
        if(Directory.Exists(paths.Root) && Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    [Fact]
    public void DeduplicatesAndRestoresWithoutOverwritingAnnotations()
    {
        using var db=new Library(paths);
        var a=db.Add(new(["https://example.org/a","https://example.org/a?utm_source=test"]));
        Assert.Equal(a[0].Id,a[1].Id);
        Assert.True(a[1].Duplicate);
        db.Edit(a[0].Id,new(Title:"私人的标题",Tags:["硬件","硬件","Rust"],Note:"测试中文词组",Starred:true));
        db.Change(a[0].Id,e=>e.Trashed=DateTimeOffset.Now);
        var duplicate=Assert.Single(db.Add(new(Content:"https://example.org/a")));
        Assert.True(duplicate.Restored);
        Assert.Equal("私人的标题",db.Get(duplicate.Id).Title);
        Assert.True(db.Get(duplicate.Id).Starred);
        Assert.Equal(2,db.Get(duplicate.Id).Tags.Length);
        Assert.True(db.Search("中文 RUST").ContainsKey(a[0].Id));
        Assert.Empty(db.Search("###不存在"));
        Assert.Single(db.Cards());
    }

    [Fact]
    public void FailsInvalidBatchBeforeCreatingAnyRecords()
    {
        using var db=new Library(paths);
        Assert.Throws<InputException>(()=>db.Add(new(["https://example.org/","http://192.168.4.1"])));
        Assert.Empty(db.Cards());
        Assert.Throws<InvalidDataException>(()=>paths.Folder("../outside"));
        Assert.Throws<InvalidDataException>(()=>paths.Folder(@"D:\outside"));
        Assert.Throws<InvalidDataException>(()=>paths.Folder(".."));
    }

    [Fact]
    public void PersistsInputAndRecoversIntermediateStages()
    {
        string id;
        const string content="第一段\r\n\r\n第二段。提供新资料";
        using(var db=new Library(paths))
        {
            id=db.Add(new(Content:content))[0].Id;
            db.Change(id,e=>e.Status=Stage.Cloning);
            db.SetSettings(new(AutoClone:false,AutoAnalyze:false));
            Assert.Equal(content,File.ReadAllText(Path.Combine(paths.Folder(db.Get(id).Folder),"原始内容.txt")));
        }
        using var restored=new Library(paths);
        Assert.Equal(id,Assert.Single(restored.Pending()));
        Assert.False(restored.Settings.AutoAnalyze);
        Assert.Equal(content,restored.Get(id).Original);
        Assert.True(restored.Add(new(Content:"第一段 第二段。提供新资料"))[0].Duplicate);
    }

    [Fact]
    public void NewShareAddsToExistingRecord()
    {
        using var db=new Library(paths);
        var item=db.Add(new(Content:"https://twitter.com/Example/status/9876"))[0];
        db.Change(item.Id,e=>e.Status=Stage.Failed);
        var full=db.Add(new(Content:"同一帖子补充了一段完整的摘录。 https://x.com/Example/status/9876"))[0];
        Assert.True(full.Enriched);
        Assert.Equal(item.Id,full.Id);
        Assert.Equal(Stage.Queued,db.Get(item.Id).Status);
        Assert.Contains("完整的摘录",db.Get(item.Id).Original);
    }

    [Fact]
    public async Task RetryKeepsOldReportAndUserEdits()
    {
        using var db=new Library(paths);
        var analyzer=new Analyzer();
        var git=new Git();
        await using var queue=new Collector(db,new Web(),git,analyzer);
        queue.Start();
        var id=queue.Add(new(Content:"https://example.org/test",Note:"我的笔记",Tags:["自选"]))[0].Id;
        var item=await WaitFor(db,id);
        Assert.Equal(Stage.Ready,item.Status);
        Assert.Equal(1,git.Count);
        Assert.Contains("高精度采样",item.Report);
        Assert.Contains("自选",item.Tags);
        Assert.Contains("高精度采样",item.Folder);
        Assert.Single(db.Search("电容采样 深入分析"));
        Assert.DoesNotContain("我的笔记",item.Report);
        string report=Path.Combine(paths.Folder(item.Folder),"分析报告.md");
        Assert.Equal(item.Report,File.ReadAllText(report));
        var edited=db.Edit(id,new(Title:"我改的名字",Tags:["独立标签"],Starred:true));
        Assert.StartsWith("# 我改的名字",edited.Report);
        Assert.Equal(item.Report[item.Report.IndexOf('\n')..],edited.Report[edited.Report.IndexOf('\n')..]);
        Assert.Contains("我改的名字",edited.Folder);
        Assert.False(File.Exists(report));
        report=Path.Combine(paths.Folder(edited.Folder),"分析报告.md");
        Assert.Equal(edited.Report,File.ReadAllText(report));
        analyzer.Fail=true;
        queue.Retry(id,new());
        var failed=await WaitFor(db,id);
        Assert.Equal(Stage.Attention,failed.Status);
        Assert.Equal(edited.Report,failed.Report);
        Assert.Equal(edited.Report,File.ReadAllText(report));
        Assert.Contains("额度",failed.Issues[0]);
        analyzer.Fail=false;
        queue.Retry(id,new(Supplement:"新材料"));
        var recovered=await WaitFor(db,id);
        Assert.Equal("我改的名字",recovered.Title);
        Assert.Equal("独立标签",Assert.Single(recovered.Tags));
        Assert.True(recovered.Starred);
        Assert.Equal(Stage.Ready,recovered.Status);
    }

    [Fact]
    public async Task PlainTextDoesNotCallWebAndManualRetryCanOptIntoAnalysis()
    {
        using var db=new Library(paths);
        var web=new Web();
        var git=new Git();
        var analyzer=new Analyzer();
        db.SetSettings(new(AutoAnalyze:false,AutoClone:false));
        await using var queue=new Collector(db,web,git,analyzer);
        queue.Start();
        string id=queue.Add(new(Content:"没有地址也可以收藏，只是一段话。"))[0].Id;
        var item=await WaitFor(db,id);
        Assert.Equal(Stage.Saved,item.Status);
        Assert.Equal(0,analyzer.Count);
        Assert.Equal(0,web.Count);
        queue.Retry(id,new());
        var result=await WaitFor(db,id);
        Assert.Equal(1,analyzer.Count);
        Assert.Equal(0,git.Count);
        Assert.Equal(0,web.Count);
        Assert.Equal("text",result.Kind);
        Assert.False(File.Exists(Path.Combine(paths.Folder(result.Folder),"原始链接.txt")));
        Assert.DoesNotContain("[打开原始链接]",result.Report);
        Assert.Equal("text",result.ContentSource);
    }

    [Fact]
    public async Task CancelAndResumeAreDurable()
    {
        var wait=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var db=new Library(paths);
        var analyzer=new Analyzer{Wait=wait};
        string id;
        await using(var queue=new Collector(db,new Web(),new Git(),analyzer))
        {
            queue.Start();
            id=queue.Add(new(Content:"这是一条需要分析的测试记录。"))[0].Id;
            await wait.Task.WaitAsync(TimeSpan.FromSeconds(4));
            queue.Stop(id);
            Assert.Equal(Stage.Saved,db.Get(id).Status);
            analyzer.Wait=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Retry(id,new());
            await analyzer.Wait.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        Assert.Equal(id,Assert.Single(db.Pending()));
        await using var again=new Collector(db,new Web(),new Git(),new Analyzer());
        again.Start();
        Assert.Equal(Stage.Ready,(await WaitFor(db,id)).Status);
        Assert.Empty(db.Pending());
    }

    [Fact]
    public void ExportExcludesTrashAndEscapesTitles()
    {
        using var db=new Library(paths);
        string a=db.Add(new(Content:"https://example.org/doc"))[0].Id;
        db.Edit(a,new(Title:"<b>标题</b> & 内容"));
        string b=db.Add(new(Content:"文字也要导出"))[0].Id;
        db.Change(b,e=>e.Status=Stage.Saved);
        string c=db.Add(new(Content:"回收站内容不应出现"))[0].Id;
        db.Change(c,e=>e.Trashed=DateTimeOffset.Now);
        var folder=new Desktop(db,new Startup(false)).Export();
        var json=File.ReadAllText(Directory.GetFiles(folder,"*.json").Single());
        Assert.Contains("文字也要导出",json);
        Assert.DoesNotContain("回收站内容不应出现",json);
        var html=File.ReadAllText(Directory.GetFiles(folder,"*.html").Single());
        Assert.Contains("&lt;b&gt;",html);
        Assert.DoesNotContain("<b>",html);
        Assert.DoesNotContain("HREF=\"\"",html);
    }

    static async Task<Entry> WaitFor(Library db,string id)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while(Stage.Busy(db.Get(id).Status))await Task.Delay(15,timeout.Token);
        return db.Get(id);
    }

    sealed class Web : IPublicWeb
    {
        public int Count;
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            Count++;
            var html="""
                <title>电容采样</title><article>高精度电容采样项目，可以在多种低噪声场景使用，以下为本文的测试内容和适用范围。
                <a href="https://github.com/owner/device">项目源码</a></article>
                """;
            return Task.FromResult(new WebFile(new Uri(url),Encoding.UTF8.GetBytes(html),"text/html","utf-8"));
        }
    }
    sealed class Git : IGitStore
    {
        public int Count;
        public Task<SourceCapture> Clone(string url,string folder,Repository[] previous,CancellationToken ct)
        {
            Count++;
            return Task.FromResult(new SourceCapture(new(url,"owner/device","01234567890123456789","源码\\owner-device",Branch:"main"),"main.c 的测试节选"));
        }
    }
    sealed class Analyzer : IAnalyzer
    {
        public int Count;
        public bool Fail;
        public TaskCompletionSource? Wait;
        public async Task<Analysis> Analyze(Entry e,string sample,CancellationToken ct)
        {
            Count++;
            if(Wait!=null){Wait.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}
            if(Fail)throw new CaptureException("测试额度不足");
            return new("高精度采样：方案比较","article","采样电路设计思路",["采样"],"## 深入分析\n\n节选材料。","");
        }
    }
}
