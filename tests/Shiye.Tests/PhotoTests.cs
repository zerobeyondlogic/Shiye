using System.Text;
using Xunit;
namespace Shiye.Tests;

public sealed class PhotoTests : IDisposable
{
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    const string Root="https://x.com/demo/status/111";
    const string Reply="https://x.com/demo/status/112";
    const string Pic="https://pbs.twimg.com/media/PhotoA.jpg";
    const string Short="https://t.co/media123";
    public void Dispose()
    {
        if (Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }
    static string Embed(string id,string domain="twitter",string body="频谱截图")=>Json.Encode(new {
        url="https://x.com/demo/status/"+id,author_name="demo",
        html=$"<blockquote><p>{body} <a href='{Short}'>pic.{domain}.com/media123</a></p></blockquote>"});
    static WebFile TextFile(string url,string text)=>new(new Uri(url),Encoding.UTF8.GetBytes(text),"application/json","utf-8");
    static WebFile Metadata(string id="111",string name="demo",string media=Pic,bool protect=false,string? parent=null,
        string url="https://api.fxtwitter.com/demo/status/111",string facet=Short)
        =>TextFile(url,Json.Encode(new { tweet=new {
            id,url="https://x.com/demo/status/"+id, author=new{screen_name=name,@protected=protect,avatar_url="https://pbs.twimg.com/profile_images/1.png"},
            raw_text=new{text="原文",facets=new[]{new{type="media",original=facet,replacement="https://x.com/demo/status/"+id+"/photo/1"}}},
            replying_to_status=parent,
            media=new { all=new[]{new {type="photo",url=media},new {type="photo",url=media+"?name=large"},
                new {type="photo",url="http://127.0.0.1/secret.png"} }},
            quote=new {media=new{photos=new[]{new{type="photo",url="https://pbs.twimg.com/media/FromQuote.jpg"}}}}
        }}));

    [Theory]
    [InlineData("x")]
    [InlineData("twitter")]
    public void MediaShortLinkIsNotLostOrTreatedAsArticle(string domain)
    {
        var page=Social.ParseX(Embed("111",domain),new(Root));
        Assert.Equal(Short,page.MediaLink);
        Assert.Equal("频谱截图",page.Body);
        Assert.Empty(page.Candidates);
        Assert.Equal(Pic+"?name=orig",Assert.Single(Social.PhotoUrls(Metadata(),Root,Short)));
    }

    [Fact]
    public void ValidateStatusAuthorPhotoOriginAndFacet()
    {
        foreach (var file in new[]{Metadata("222"),Metadata(name:"other"),Metadata(protect:true),
            Metadata(media:"https://pbs.twimg.com/profile_images/1.jpg"),Metadata(url:"https://evil.example/"),
            Metadata(media:"https://pbs.twimg.com.evil.example/media/1.jpg"),Metadata(facet:"https://t.co/other"),
            Metadata(media:"http://pbs.twimg.com/media/1.jpg"),Metadata(media:"https://pbs.twimg.com/media/../../file.png")})
            Assert.Empty(Social.PhotoUrls(file,Root,Short));
        Assert.Empty(Social.PhotoUrls(Metadata("112",parent:"500"),Reply,Short,"111"));
        Assert.Single(Social.PhotoUrls(Metadata("112",parent:"111"),Reply,Short,"111"));
        Assert.False(Social.PhotoFile("../private.png"));
        Assert.False(Social.PhotoFile("配图-a.jpg.exe"));
        Assert.True(Social.PhotoFile("配图-Haf_1-XY.jpg"));
    }

    sealed class Web:IPublicWeb
    {
        public List<string> Requests=[];
        public bool Offline,Redirect;
        public Task<WebFile> Read(string url,bool image,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(url);
            if(Offline)throw new CaptureException("模拟离线");
            if(image)
            {
                var data=new byte[2048];data[0]=255;data[1]=216;data[2]=255;
                return Task.FromResult(new WebFile(new Uri(Redirect?"https://evil.example/image.jpg":url),data,"image/jpeg",null));
            }
            if(url.StartsWith("https://publish."))return Task.FromResult(TextFile(url,Embed("111",body:"")));
            if(url.EndsWith("/112"))return Task.FromResult(Metadata("112",parent:"111",media:"https://pbs.twimg.com/media/Second.png"));
            return Task.FromResult(Metadata());
        }
    }

    [Fact]
    public async Task GalleryKeepsVerifiedImagesOnlyAndNeverUploadsLocalReplacements()
    {
        paths.Init();
        var folder=Directory.CreateDirectory(paths.Folder("record")).FullName;
        var web=new Web();
        var post=await Social.ReadX(web,new(Root),default,false);
        Assert.Equal("",post.Body);
        Assert.Equal(Short,post.MediaLink);
        var reply=new PostRef(Reply,"作者续帖","demo","续帖",[],true,Short);
        var page=post with{Discussion=new(null,false,3,[reply,reply with{Url="https://x.com/other/status/113"},
            reply with{Url="https://x.com/demo/status/114",Verified=false},reply with{Url="https://x.com/demo/status/115",Relation="引用帖"}])};
        var photos=await Social.SavePostPhotos(web,page,[],folder,false,default);
        Assert.Equal("主帖",Assert.Single(photos).Relation);
        Assert.DoesNotContain(web.Requests,x=>x.EndsWith("/112"));
        photos=await Social.SavePostPhotos(web,page,photos,folder,true,default);
        Assert.Equal(new[]{"主帖","作者续帖"},photos.Select(x=>x.Relation));
        Assert.DoesNotContain(web.Requests,x=>x.EndsWith("/113")||x.EndsWith("/114")||x.EndsWith("/115"));
        var item=new Entry{Folder="record",Photos=photos,Summary="用天线记录频谱。",Title="频谱仪",Kind="post"};
        var codex=new AnalysisEngine(paths);
        Assert.Equal(2,codex.PublicPhotos(item).Count());
        var report=AnalysisEngine.Report(item,new("频谱仪","post",item.Summary,[],"## 正文\n\n分析。",""){PhotosRead=2},"配图");
        Assert.Contains("![主帖](<配图-PhotoA.jpg>)",report);
        Assert.Contains("![作者续帖](<配图-Second.jpg>)",report);
        Assert.True(report.IndexOf(item.Summary,StringComparison.Ordinal)<report.IndexOf("![主帖]",StringComparison.Ordinal));
        Assert.DoesNotContain("未取得公开帖文",report);
        await File.WriteAllBytesAsync(Path.Combine(folder,photos[0].File),new byte[2048]);
        Assert.Equal("作者续帖",Assert.Single(codex.PublicPhotos(item)).Photo.Relation);
        web.Offline=true;
        Assert.Equal(photos,await Social.SavePostPhotos(web,page,photos,folder,true,default));
        web.Offline=false;web.Redirect=true;
        Assert.Empty(await Social.SavePostPhotos(web,page,[],folder,false,default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Social.SavePostPhotos(web,page,[],folder,false,new CancellationToken(true)));
    }
}
