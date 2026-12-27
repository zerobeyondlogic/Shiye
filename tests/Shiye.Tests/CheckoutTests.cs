using Xunit;

namespace Shiye.Tests;

public sealed class CheckoutTests
{
    static readonly string DocId=new('1',40), ModelId=new('2',40), LinkId=new('3',40);
    static readonly string Readme="100644 blob "+DocId+"\tREADME.md";
    static readonly string Model="100644 blob "+ModelId+"\tmodels/language[1].tzf.gz";
    static readonly string Sizes=DocId+" blob 1234\n"+ModelId+" missing\n";

    [Fact]
    public void PartialCheckoutExcludesOnlyTheMissingObjects()
    {
        var plan=GitStore.PlanCheckout([Readme,Model,"160000 commit "+LinkId+"\tthird_party/module"],Sizes,true);
        Assert.Equal(1,plan.Omitted);
        Assert.Equal(Readme+"\0",plan.Tree);
        Assert.Equal("/*\n!/models/language\\[1].tzf.gz\n",plan.Patterns);
        Assert.Throws<CaptureException>(()=>GitStore.PlanCheckout([Readme,Model],Sizes,false));
    }

    [Fact]
    public void RegularDownloadKeepsAllFilesAndChecksExpandedSize()
    {
        var plan=GitStore.PlanCheckout([Readme,Model],DocId+" blob 1200\n"+ModelId+" blob 8800000\n",false);
        Assert.Equal(0,plan.Omitted);
        Assert.Equal(Readme+"\0"+Model+"\0",plan.Tree);
        Assert.Throws<DownloadLimitException>(()=>GitStore.PlanCheckout(
            [Readme,"100644 blob "+DocId+"\tother.md"],DocId+" blob 480000000\n",false));
        Assert.Throws<CaptureException>(()=>GitStore.PlanCheckout([Model],Sizes,true));
        Assert.Throws<CaptureException>(()=>GitStore.PlanCheckout([Readme,Model],DocId+" blob 1200\n",true));
    }

    [Theory]
    [InlineData("other\n!/README.md")]
    [InlineData("../outside")]
    [InlineData("models\\wrong")]
    [InlineData("trailing ")]
    public void CannotInjectAdditionalSparseRules(string path)
    {
        Assert.Throws<CaptureException>(()=>GitStore.PlanCheckout([Readme,"100644 blob "+ModelId+"\t"+path],Sizes,true));
    }

    [Fact]
    public void PartialRepositoriesMustBeLabeled()
    {
        var repo=new Repository("https://github.com/example/doc","example/doc",DocId,"源码\\doc",Branch:"main",OmittedFiles:38);
        var entry=new Entry {Title="测试",Summary="测试摘要",Repos=[repo]};
        Assert.Contains("\"omittedFiles\":38",AnalysisEngine.Prompt(entry,""));
        Assert.Contains("跳过 38 个大文件",AnalysisEngine.Report(entry,new("测试","code","测试摘要",[],"## 测试",""),"源码节选"));
        Assert.Equal(0,Json.Decode<Repository>("""{"url":"https://github.com/example/doc","name":"example/doc"}""").OmittedFiles);
    }
}
