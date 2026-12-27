using System.Text;
using Xunit;
namespace Shiye.Tests;

public sealed class ArticleCoverTests : IDisposable
{
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    const string Post="https://x.com/editor/status/1212";
    const string Landing="https://news.example.org/releases/chip";
    const string Image="https://news.example.org/images/feature.webp";
    const string Header="""
        <meta property="og:image" content="https://cdn.example.org/gone.png">
        <meta name="twitter:image" content="../images/feature.webp">
        <meta name="twitter:image:src" content="../images/feature.webp">
        """;
    public void Dispose()
    {
        if(Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }
    static WebFile Html(string markup)=>new(new(Landing),Encoding.UTF8.GetBytes(markup),"text/html","utf-8");

    [Fact]
    public void AcceptsOnlyPublicImagesAndResolvesAgainstTheArticle()
    {
        var page=Extract.Parse(Html("""
            <meta property="og:image:secure_url" content="http://localhost/internal">
            <meta property="og:image" content="https://site.example.org/icon.png?access_token=secret">
            <meta property="og:image:url" content="data:image/png;base64,abc">
            <meta name="twitter:image" content="//news.example.org/images/feature.webp">
            <link rel="image_src" href="/images/feature.webp">
            <nav><img src="/brand.png"></nav>
            """));
        var image=Assert.Single(page.ArticleImages);
        Assert.Equal(Landing,image.ArticleUrl);
        Assert.Equal(Image,image.ImageUrl);
        Assert.Equal(Image,page.CoverUrl);
    }

    [Theory]
    [InlineData("<script type='application/ld+json'>{\"@type\":\"Article\",\"image\":[\"../images/feature.webp\"]}</script>")]
    [InlineData("<script type='application/ld+json'>{\"@graph\":[{\"@type\":\"NewsArticle\",\"image\":{\"url\":\"/images/feature.webp\"}}]}</script>")]
    [InlineData("<article><img fetchpriority='high' src='/images/feature.webp'></article>")]
    public void FallsBackToStructuredArticleArt(string markup)
        => Assert.Equal(Image,Assert.Single(Extract.Parse(Html(markup)).ArticleImages).ImageUrl);

    [Fact]
    public void NoLogoOrVerificationScreenAsPreview()
    {
        Assert.Empty(Extract.Parse(Html("<header><img src='/logo.png'></header><article>Story text</article>")).ArticleImages);
        Assert.Empty(Extract.Parse(Html("<title>Just a moment...</title>"+Header)).ArticleImages);
    }

    sealed class Web(bool native=false):IPublicWeb
    {
        public List<string> Images=[];
        public bool FailAll;
        public int ArticleReads;
        public Task<Uri> ExpandShortLink(string url,CancellationToken ct)=>Task.FromResult(new Uri("https://news.example.org/go/42"));
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(image)
            {
                Images.Add(url);
                if(FailAll || url.Contains("gone.png"))throw new CaptureException("Image unavailable");
                byte[] bytes=new byte[2800];
                "RIFF"u8.CopyTo(bytes.AsSpan());
                "WEBP"u8.CopyTo(bytes.AsSpan(8));
                return Task.FromResult(new WebFile(new(url),bytes,"image/webp",null));
            }
            if(url.StartsWith("https://publish."))
            {
                string pic=native?"<a href='https://t.co/photo'>pic.twitter.com/photo</a>":"";
                var data=Json.Encode(new{url=Post,author_name="editor",html="<blockquote><p>New RISC-V processor for smartwatches and other small devices. <a href='https://t.co/story'>Story</a>"+pic+"</p></blockquote>"});
                return Task.FromResult(new WebFile(new(url),Encoding.UTF8.GetBytes(data),"application/json","utf-8"));
            }
            if(url.StartsWith("https://api.fxtwitter.com/"))
            {
                var data=Json.Encode(new{tweet=new{id="1212",url=Post,author=new{screen_name="editor"},
                    raw_text=new{text="https://t.co/photo"},media=new{photos=new[]{new{type="photo",url="https://pbs.twimg.com/media/native.jpg"}}}}});
                return Task.FromResult(new WebFile(new(url),Encoding.UTF8.GetBytes(data),"application/json","utf-8"));
            }
            if(url!="https://news.example.org/go/42")throw new CaptureException("Unexpected page");
            ArticleReads++;
            return Task.FromResult(Html(Header+"<title>Device notes</title><article>Read about the new processor and see the reference <a href='https://github.com/editor/device'>project source code</a>.</article>"));
        }
    }

    [Theory]
    [InlineData(false,true,false)]
    [InlineData(false,true,true)]
    [InlineData(true,true,false)]
    [InlineData(false,false,false)]
    public async Task CaptureUsesArticleOnlyForMissingMedia(bool native,bool enabled,bool fail)
    {
        using var db=new Library(paths);
        db.SetSettings(new(AutoClone:false,AutoAnalyze:false,CaptureCovers:enabled,ReadXThread:false));
        var web=new Web(native){FailAll=fail};
        await using var worker=new Collector(db,web,new GitStore(paths),new AnalysisEngine(paths));
        worker.Start();
        var id=Assert.Single(worker.Add(new(Content:Post))).Id;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(db.Pending().Length>0)await Task.Delay(15,limit.Token);
        var saved=db.Get(id);
        Assert.Equal(Stage.Saved,saved.Status);
        Assert.Equal(Post,saved.Url);
        Assert.Equal(1,web.ArticleReads);
        Assert.Contains("https://github.com/editor/device",saved.Candidates);
        Assert.Contains("smartwatches",saved.Body);
        if(!enabled||fail)
        {
            Assert.Null(saved.Cover);
            Assert.Empty(saved.Photos);
            if(!enabled)Assert.Empty(web.Images);
            return;
        }
        var photo=Assert.Single(saved.Photos);
        Assert.Equal(photo.File,saved.Cover);
        Assert.True(File.Exists(Path.Combine(paths.Folder(saved.Folder),photo.File)));
        if(native)
        {
            Assert.Equal("主帖",photo.Relation);
            Assert.DoesNotContain(Image,web.Images);
        }
        else
        {
            Assert.Equal("文章封面",photo.Relation);
            Assert.Equal(Landing,photo.PostUrl);
            Assert.Equal(Image,photo.Url);
            Assert.Equal(new[]{"https://cdn.example.org/gone.png",Image},web.Images);
            Assert.Contains("](<"+Landing+">)",AnalysisEngine.PhotoBlock(saved));
            Assert.Empty(new AnalysisEngine(paths).PublicPhotos(saved));
        }
        // A second submission never downloads a new copy or duplicates the gallery.
        Assert.True(Assert.Single(worker.Add(new(Content:Post))).Duplicate);
        Assert.Single(db.Cards());
        Assert.Single(db.Detail(id).Photos);
        Assert.Equal(1,web.ArticleReads);
    }
}
