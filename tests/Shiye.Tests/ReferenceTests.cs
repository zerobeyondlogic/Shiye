using Xunit;
namespace Shiye.Tests;

public sealed class ReferenceTests : IDisposable
{
    readonly StorePaths paths = new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    public void Dispose()
    {
        if(Directory.Exists(paths.Root) && Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    [Fact]
    public void OneSentenceLeadKeepsExtraDetailsAndTechnicalNumbers()
    {
        const string lead="用 ESP32-C5 检测 2.1 GHz 信号。";
        var message=Json.Encode(new Analysis("频谱观察","post",lead+" 频谱仍需校准。仅作展示。",["ESP32"],"## 读图\n\n原有细节。",""));
        var run=new RunResult(0,Json.Encode(new {type="item.completed",item=new{type="agent_message",text=message}}),"");
        var result=AnalysisEngine.Parse(Codex.ReadResult(run),[]);
        Assert.Equal(lead,result.Summary);
        Assert.Contains("频谱仍需校准。仅作展示。",result.Markdown);
        Assert.Contains("原有细节。",result.Markdown);
        var item=new Entry {Title=result.Title,Summary=result.Summary};
        var report=AnalysisEngine.Report(item,result,"帖子文字").Replace("\r\n","\n");
        Assert.StartsWith("# 频谱观察\n\n> "+lead+"\n\n",report);
        var prompt=AnalysisEngine.Prompt(item,"");
        Assert.Contains("用什么实现了什么",prompt);
        Assert.Contains("各项目分节第一段",prompt);
        Assert.DoesNotContain("60 到 110",prompt);
        Assert.DoesNotContain("摘要前 80",prompt);
    }

    const string Project="https://github.com/Example/Tool";
    const string Radio="用 ESP32-C5 接收 5G 基站信号。";
    const string Network="用 ESP32 实现 4G 基站及 5G 终端。";
    static Entry Add(Library db,string input,string summary,string? repo=null)
    {
        var id=db.Add(new(Content:input,Note:"private-note",Tags:["私人分类"]))[0].Id;
        return db.Change(id,e=>{
            e.Summary=summary;
            e.Title=summary;
            e.Report="原报告";
            e.Analyzed=DateTimeOffset.Now;
            e.Status=Stage.Ready;
            if(repo!=null)e.Repos=[new(repo,"Example/Tool","rev")];
        },true,true);
    }
    static MatchCard Profile(Entry e)=>new(e.Id,e.Title,e.Summary,e.Url,e.Repos,e.ProjectUrls,e.AnalysisTags);

    [Fact]
    public async Task SameProjectIsSymmetricAndTracksRenameTrashUndoAndRestart()
    {
        string a,b;
        using(var db = new Library(paths))
        {
            var original=Add(db,"介绍同一仓库的帖子","硬件文档",Project);
            a=original.Id;
            var code=Add(db,"https://github.com/example/tool/tree/main","软件源码");
            b=code.Id;
            var review = new Review();
            var plan=await Related.Plan(db,Profile(code),review,default);
            Assert.Equal(0,review.Calls);
            Assert.Equal("repository",Assert.Single(plan.Links).Kind);
            db.Change(b,e=>{},true,links:plan);
            db.Change(b,e=>{},true,links:plan);
            Assert.Equal(b,Assert.Single(db.Detail(a).References!).Id);
            Assert.Equal(a,Assert.Single(db.Detail(b).References!).Id);
            Assert.Equal(original.Updated,db.Get(a).Updated);
            Assert.Equal("原报告",db.Get(a).Report);
            string archive=Path.Combine(paths.Folder(code.Folder),"分析报告.md");
            Assert.Equal(db.Detail(b).Report,File.ReadAllText(archive));
            Assert.Contains("## 相关收藏",File.ReadAllText(archive));
            db.Edit(a,new(Title:"新名字"));
            Assert.Equal("新名字",Assert.Single(db.Detail(b).References!).Title);
            Assert.Contains(Uri.EscapeDataString(db.Get(a).Folder),File.ReadAllText(archive));
            db.Change(a,e=>e.Trashed=DateTimeOffset.Now,true);
            Assert.Empty(db.Detail(b).References!);
            Assert.Empty(db.Detail(a).References!);
            Assert.Empty(db.Comparable(b));
            Assert.Equal("原报告",File.ReadAllText(archive));
            db.Change(a,e=>e.Trashed=null,true);
            Assert.Single(db.Detail(b).References!);
            Assert.Contains("新名字",File.ReadAllText(archive));
            File.AppendAllText(archive,"用户自己加的注释");
            db.HideReference(a,b,true);
            Assert.EndsWith("用户自己加的注释",File.ReadAllText(archive));
            db.Change(b,e=>{},true,links:plan);
            Assert.Empty(db.Detail(b).References!);
        }
        using var reopened = new Library(paths);
        Assert.Empty(reopened.Detail(a).References!);
        reopened.HideReference(b,a,false);
        Assert.Single(reopened.Detail(a).References!);
        Assert.Single(reopened.Detail(b).References!);
        Assert.Null(reopened.Get(a).References);
    }

    [Fact]
    public async Task SimilarityNeedsJudgmentAndCannotLeakNotesOrOtherEntries()
    {
        using var db = new Library(paths);
        var old=Add(db,"old-raw",Network);
        db.Edit(old.Id,new(Title:"私人标题 ESP32"));
        var noise=Add(db,"unrelated-raw","用 ESP32 调节 LED 亮度。");
        var item=Add(db,"new-raw",Radio);
        var trash=Add(db,"trash-raw","ESP32-C5 基站记录");
        db.Change(trash.Id,e=>e.Trashed=DateTimeOffset.Now);
        db.Add(new(Content:"尚未分析 ESP32 5G 记录"));
        var review=new Review();
        var plan=await Related.Plan(db,Profile(item),review,default);
        Assert.Equal(old.Id,Assert.Single(plan.Links).Id);
        Assert.Equal(2,plan.Reviewed.Length);
        Assert.Equal(1,review.Calls);
        foreach(var secret in new[]{"私人标题","private-note","私人分类","-raw",old.Id,"ESP32-C5 基站记录","尚未分析"})
            Assert.DoesNotContain(secret,review.Input);
        db.Change(item.Id,e=>{},links:plan);
        Assert.Empty(db.Detail(noise.Id).References!);
        Assert.Equal(item.Id,Assert.Single(db.Detail(old.Id).References!).Id);
        review.Fail=true;
        var failed=await Related.Plan(db,Profile(item),review,default);
        db.Change(item.Id,e=>{},links:failed);
        Assert.Single(db.Detail(item.Id).References!);
        review.Fail=false; review.Reject=true;
        var reconsidered=await Related.Plan(db,Profile(item),review,default);
        db.Change(item.Id,e=>{},links:reconsidered);
        Assert.Empty(db.Detail(item.Id).References!);
        Assert.Empty(db.Detail(old.Id).References!);
    }

    [Fact]
    public async Task OneWorkerFinishesBatchInOrderWithLinksAndNoExtraAnalysis()
    {
        using var db = new Library(paths);
        var review = new Review();
        await using var worker = new Collector(db,new NoWeb(),new NoGit(),review);
        worker.Start();
        var first = worker.Add(new(Content:Network))[0].Id;
        var second = worker.Add(new(Content:Radio))[0].Id;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(7));
        while(db.Pending().Length>0)await Task.Delay(12,limit.Token);
        Assert.Equal(new[]{Network,Radio},review.Processed);
        Assert.Equal(1,review.Peak);
        Assert.Equal(second,Assert.Single(db.Detail(first).References!).Id);
        Assert.Equal(first,Assert.Single(db.Detail(second).References!).Id);
        Assert.Equal(1,review.Calls);
        db.SetSettings(db.Settings with{AutoLink=false});
        string third=worker.Add(new(Content:"ESP32-C5 检测基站信号的另一种方法"))[0].Id;
        while(db.Pending().Length>0)await Task.Delay(12,limit.Token);
        Assert.Equal(1,review.Calls);
        Assert.Empty(db.Detail(third).References!);
    }

    sealed class NoWeb : IPublicWeb
    {
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)=>throw new InvalidOperationException();
    }
    sealed class NoGit : IGitStore
    {
        public Task<SourceCapture> Clone(string url,string folder,Repository[] previous,CancellationToken ct)=>throw new InvalidOperationException();
    }
    sealed class Review : IAnalyzer
    {
        public int Calls,Peak;
        int active;
        public bool Fail,Reject;
        public List<string> Processed = [];
        public string Input="";
        public async Task<Analysis> Analyze(Entry e,string sample,CancellationToken ct)
        {
            Peak=Math.Max(Peak,Interlocked.Increment(ref active));
            await Task.Delay(15,ct);
            Processed.Add(e.Original);
            Interlocked.Decrement(ref active);
            return new(e.Original,"text",e.Original,["ESP32"],"## 内容\n\n正文。","");
        }
        public Task<MatchChoice[]> Compare(MatchFacts current,MatchFacts[] options,CancellationToken ct)
        {
            Calls++;
            Input=AnalysisEngine.ComparePrompt(current,options);
            if(Fail)throw new CaptureException("模拟关联判断超时");
            if(Reject)return Task.FromResult(Array.Empty<MatchChoice>());
            int index=Array.FindIndex(options,x=>x.Summary==Network)+1;
            return Task.FromResult<MatchChoice[]>([new(index,"ESP32 蜂窝通信实验"),new(index,"重复选择"),new(0,"无效序号"),new(900,"超出范围")]);
        }
    }
}
