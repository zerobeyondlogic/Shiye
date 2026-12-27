using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shiye;

internal static class Bilibili
{
    public const string Platform = "bilibili";
    public const string Pin = "UP 主置顶评论";
    const string Api = "https://api.bilibili.com";
    sealed record Video(long Aid,string Bvid,long OwnerId,string Author,string Title,string Description,string? Cover);

    public static string? VideoId(Uri uri)
    {
        if(uri.IdnHost is not ("www.bilibili.com" or "bilibili.com" or "m.bilibili.com"))return null;
        var m=Regex.Match(uri.AbsolutePath,@"^/video/([Bb][Vv][A-Za-z0-9]{10}|[Aa][Vv][0-9]{1,18})/?$");
        if(!m.Success)return null;
        string id=m.Groups[1].Value;
        return (id[0] is 'B' or 'b'?"BV":"av")+id[2..];
    }

    static JsonElement Field(JsonElement parent,string name) =>
        parent.ValueKind==JsonValueKind.Object&&parent.TryGetProperty(name,out var field)?field:default;

    static string String(JsonElement parent,string name) =>
        Field(parent,name) is {ValueKind:JsonValueKind.String} value?value.GetString()??"":"";

    static long Number(JsonElement parent,string name)
    {
        var field=Field(parent,name);
        if(field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out long n))return n;
        return long.TryParse(String(parent,name),out n)?n:0;
    }

    static async Task<JsonElement> Data(IPublicWeb web,string route,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var file=await web.Read(Api+route,false,timeout.Token);
        if(file.Address.Scheme!="https"||file.Address.IdnHost!="api.bilibili.com"||
            file.Address.AbsolutePath!=route.Split('?')[0])throw new CaptureException("B 站未返回公开数据。");
        using var doc=JsonDocument.Parse(file.Decode());
        var data=Field(doc.RootElement,"data");
        if(Field(doc.RootElement,"code").ValueKind!=JsonValueKind.Number||Number(doc.RootElement,"code")!=0||
           data.ValueKind!=JsonValueKind.Object)throw new CaptureException("B 站未返回公开数据。");
        return data.Clone();
    }

    static Video? Metadata(JsonElement data,string id)
    {
        var owner=Field(data,"owner");
        long aid=Number(data,"aid"),mid=Number(owner,"mid");
        string bvid=String(data,"bvid");
        if(aid<=0||mid<=0||!Regex.IsMatch(bvid,@"^BV[A-Za-z0-9]{10}$")||
            (id.StartsWith("BV",StringComparison.Ordinal)?id!=bvid:id!="av"+aid))return null;
        string pic=String(data,"pic");
        string? cover=Uri.TryCreate(pic,UriKind.Absolute,out var url)&&url.IsDefaultPort&&
            url.Scheme is "https" or "http"&&url.IdnHost.EndsWith(".hdslb.com",StringComparison.Ordinal)
            ?new UriBuilder(url){Scheme="https",Port=-1}.Uri.AbsoluteUri:null;
        return new(aid,bvid,mid,Text.Line(String(owner,"name"),100),Text.Line(String(data,"title"),220),
            String(data,"desc").Trim().Clip(60000),cover);
    }

    // Server-rendered pages sometimes already contain the same public video data.
    static Video? Embedded(WebFile html,string id)
    {
        string text=html.Decode();
        var marker=Regex.Match(text,@"window\.__INITIAL_STATE__\s*=\s*(?=\{)");
        if(!marker.Success)return null;
        var reader=new Utf8JsonReader(Encoding.UTF8.GetBytes(text[(marker.Index+marker.Length)..]));
        try
        {
            using var doc=JsonDocument.ParseValue(ref reader);
            return Metadata(Field(doc.RootElement,"videoData"),id);
        }
        catch(JsonException){return null;}
    }

    static IEnumerable<JsonElement> Pinned(JsonElement data)
    {
        yield return Field(Field(data,"upper"),"top");
        yield return Field(Field(data,"top"),"upper");
        if(Field(data,"top_replies") is {ValueKind:JsonValueKind.Array} pins)
            foreach(var pin in pins.EnumerateArray().Take(8))yield return pin;
        if(Field(data,"replies") is {ValueKind:JsonValueKind.Array} replies)
            foreach(var reply in replies.EnumerateArray().Take(20))
                if(Field(Field(reply,"reply_control"),"is_up_top").ValueKind==JsonValueKind.True)yield return reply;
    }

    static IEnumerable<string> CommentLinks(JsonElement content,string message)
    {
        foreach(var link in Links.Extract(Intake.Expand(message)))yield return link;
        // A visible label can stand in for a URL in Bilibili's rich text.
        if(Field(content,"jump_url") is not {ValueKind:JsonValueKind.Object} jumps)yield break;
        foreach(var jump in jumps.EnumerateObject().Take(30))
        {
            yield return jump.Name;
            foreach(var key in new[]{"url","jump_url","target_url"})yield return String(jump.Value,key);
        }
    }

    static async Task<PostRef[]> AuthorPins(IPublicWeb web,Video video,JsonElement data,CancellationToken ct)
    {
        var posts=new List<PostRef>();
        var seen=new HashSet<long>();
        int shortLinks=0;
        foreach(var reply in Pinned(data))
        {
            // The creator may pin a viewer's comment. Check the actual author and archive independently.
            var member=Field(reply,"member");
            long rid=Number(reply,"rpid"),mid=Number(reply,"mid"),memberId=Number(member,"mid");
            if(rid<=0||Number(reply,"oid")!=video.Aid||Number(reply,"type")!=1||
                (mid>0?mid:memberId)!=video.OwnerId||(memberId>0&&memberId!=video.OwnerId)||seen.Contains(rid))continue;
            var content=Field(reply,"content");
            string text=String(content,"message").Trim().Clip(14000);
            var repos=new List<string>();
            foreach(string url in CommentLinks(content,text).Where(u=>u.Length>0).Distinct().Take(50))
            {
                if(Links.RepositoryUrl(url) is {} repo)repos.Add(repo);
                else if(shortLinks<3&&Uri.TryCreate(url,UriKind.Absolute,out var shortUrl)&&shortUrl.IdnHost=="b23.tv")
                {
                    shortLinks++;
                    try
                    {
                        var target=await web.ExpandShortLink(url,ct);
                        if(Links.RepositoryUrl(target) is {} expanded)repos.Add(expanded);
                    }
                    catch(Exception ex) when(OptionalError(ex,ct)) { }
                }
            }
            if(text.Length==0&&repos.Count==0)continue;
            seen.Add(rid);
            posts.Add(new($"https://www.bilibili.com/video/{video.Bvid}/#reply{rid}",Pin,
                video.Author,text,repos.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray(),true));
        }
        return posts.ToArray();
    }

    static bool OptionalError(Exception e,CancellationToken ct) => !ct.IsCancellationRequested&&
        e is CaptureException or InputException or IOException or HttpRequestException or JsonException or OperationCanceledException;

    public static async Task<Page> Read(IPublicWeb web,Uri uri,CancellationToken ct,bool readPins,WebFile? html=null)
    {
        string id=VideoId(uri)??throw new InputException("无法识别 B 站视频编号。");
        string query=id.StartsWith("BV",StringComparison.Ordinal)?"bvid="+id:"aid="+id[2..];
        Video? video=html==null?null:Embedded(html,id);
        if(video==null)
        {
            try{video=Metadata(await Data(web,"/x/web-interface/view?"+query,ct),id);}
            catch(Exception ex)when(OptionalError(ex,ct)){ }
        }
        if(video==null)
        {
            html??=await web.Read(uri.AbsoluteUri,false,ct);
            if(VideoId(html.Address)==id)video=Embedded(html,id);
            if(video==null)
            {
                var fallback=Extract.Parse(html);
                return fallback with {Kind="video",Discussion=readPins?new(null,false,0,[],Platform:Platform,Unavailable:true):null};
            }
        }

        var candidates=Extract.Repositories(null,null,Intake.Expand(video.Description),video.Title);
        PublicDiscussion? discussion=null;
        if(readPins)
        {
            try
            {
                var data=await Data(web,$"/x/v2/reply?type=1&oid={video.Aid}&sort=2&pn=1&ps=20",ct);
                var posts=await AuthorPins(web,video,data,ct);
                discussion=new(null,false,posts.Length,posts,Platform:Platform);
            }
            catch(Exception ex)when(OptionalError(ex,ct))
            {
                // Keep the video and its description even if comments are unavailable.
                discussion=new(null,false,0,[],Platform:Platform,Unavailable:true);
            }
        }
        return new(video.Title,video.Description,video.Description.Clip(1000),video.Author,"video",
            uri.AbsoluteUri,candidates,video.Cover,Discussion:discussion);
    }
}
