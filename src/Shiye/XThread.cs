using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Shiye;

internal sealed record IndexedThread(string Body,string Url,PostRef[] Posts,int VisibleReplies,string? Poster,bool Cached=false,bool HasQuotes=false);
internal static partial class Social
{
    // The index is for discovering public status IDs. Links in another user's
    // replies have lower priority than the author's own project references.
    const string IndexOrigin="https://www.nitter.gq";
    const string Continuation="作者续帖", Quoted="引用帖", Reply="评论", Parent="上文";

    static string? StatusLink(string? raw, Uri page)
    {
        if(string.IsNullOrWhiteSpace(raw)||!Uri.TryCreate(page,raw,out var u))return null;
        if(u.IdnHost==page.IdnHost)u=new Uri("https://x.com"+u.AbsolutePath);
        if(u.Scheme is not ("http" or "https")||!u.IsDefaultPort||u.UserInfo!=""||XPost(u) is not {} post)return null;
        return $"https://x.com/{post.Name}/status/{post.Id}";
    }
    static string[] ReposInText(string text)=>Links.Extract(Intake.Expand(text))
        .Where(x=>!text.Contains(x+"…",StringComparison.Ordinal) && !x.EndsWith("..."))
        .Select(Links.RepositoryUrl).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();

    static string PlainContent(IElement? body,Uri page)
    {
        if(body==null)return "";
        foreach(var a in body.QuerySelectorAll("a[href]"))
        {
            string? href=a.GetAttribute("href");
            if(string.IsNullOrEmpty(href))continue;
            var absolute=StatusLink(href,page)??Links.RepositoryUrl(href);
            if(absolute==null && Uri.TryCreate(href,UriKind.Absolute,out var u) &&
               u.Scheme is "http" or "https" && a.TextContent.Contains('…'))
            {
                try{absolute=Links.PublicUri(href).AbsoluteUri;}catch(InputException){}
            }
            if(absolute!=null)a.TextContent=" "+absolute+" ";
        }
        foreach(var br in body.QuerySelectorAll("br"))br.Replace(body.Owner!.CreateTextNode("\n"));
        return body.TextContent.Replace("\r","").Trim().Clip(56000);
    }

    static string ProseKey(string s)=>Regex.Replace(Text.Fold(Regex.Replace(s,@"https?://\S+","",RegexOptions.IgnoreCase)),
        @"[^\p{L}\p{N}]","");

    static bool SameBeginning(string original,string rendered)
    {
        string expected=ProseKey(original).Clip(90),actual=ProseKey(rendered);
        return expected.Length==0 ? actual.Length>0 : actual.StartsWith(expected,StringComparison.Ordinal);
    }
    // An author's ellipsis is a reason to check for more text, never evidence that data is missing.
    static bool EndsWithEllipsis(string text)=>Regex.IsMatch(text,@"(?:…|\.\.\.)\s*(?:https?://\S+\s*)*$",RegexOptions.IgnoreCase);
    static bool ExtendsPost(string original,string rendered,int minPrefix=1)
    {
        var prefix=ProseKey(original);
        var more=ProseKey(rendered);
        return prefix.Length>=minPrefix && more.Length>prefix.Length && more.StartsWith(prefix,StringComparison.Ordinal);
    }

    static bool HasContinuationLink(string body,string id,IReadOnlyDictionary<string,string> resolved)
    {
        var end=Regex.Match(body,@"(?:…|\.\.\.)\s*(?<url>https?://\S+)\s*$",RegexOptions.IgnoreCase);
        return end.Success && resolved.TryGetValue(end.Groups["url"].Value,out var link) &&
            Uri.TryCreate(link,UriKind.Absolute,out var target) && XPost(target)?.Id==id;
    }

    internal static IndexedThread? ParseThread(WebFile file,Page original)
    {
        var target=XPost(new Uri(original.Url));
        if(target==null||file.Address.GetLeftPart(UriPartial.Authority)!=IndexOrigin||file.Bytes.Length>2800000)return null;
        using var doc=new HtmlParser().ParseDocument(file.Decode());
        var main=doc.QuerySelector(".main-tweet .timeline-item")??doc.QuerySelector(".main-tweet");
        var current=StatusLink(main?.QuerySelector(".tweet-date a[href], a.tweet-link")?.GetAttribute("href"),file.Address);
        if(current==null||XPost(new Uri(current)) is not {} mainId || mainId.Id!=target.Value.Id ||
            !mainId.Name.Equals(target.Value.Name,StringComparison.OrdinalIgnoreCase))return null;
        var body=PlainContent(main!.QuerySelector(".tweet-content"),file.Address);
        if(!SameBeginning(original.Body,body))return null;
        var seen=new HashSet<string>{mainId.Id};
        var refs=new List<PostRef>();
        void Remember(string? raw,string relation,string text)
        {
            if(raw==null||XPost(new Uri(raw)) is not {} p || !seen.Add(p.Id))return;
            var repos=ReposInText(text);
            if(relation==Reply && repos.Length==0)return;
            refs.Add(new(raw,relation,p.Name,ForModel(text).Clip(3500),repos,false));
        }
        void Quotes(IElement box)
        {
            foreach(var q in box.QuerySelectorAll(".quote").Take(3))
            {
                var link=StatusLink(q.QuerySelector("a.quote-link")?.GetAttribute("href"),file.Address);
                string snippet=PlainContent(q.QuerySelector(".quote-text,.tweet-content"),file.Address);
                if(snippet.Length>0)Remember(link,Quoted,snippet);
            }
        }
        Quotes(main);
        var related=doc.QuerySelectorAll(".after-tweet .timeline-item, .replies .timeline-item, .before-tweet .timeline-item").Take(80).ToArray();
        foreach(var element in related)
        {
            var link=StatusLink(element.QuerySelector("a.tweet-link,.tweet-date a[href]")?.GetAttribute("href"),file.Address);
            if(link==null||XPost(new Uri(link)) is not {} reply)continue;
            bool same=reply.Name.Equals(mainId.Name,StringComparison.OrdinalIgnoreCase);
            var role=element.Closest(".before-tweet")!=null?Parent:same?Continuation:Reply;
            var content=PlainContent(element.QuerySelector(".tweet-content"),file.Address);
            if(content.Length>0)Remember(link,role,content);
            if(same)Quotes(element);
        }
        var image=main.QuerySelector(".attachments video[poster]")?.GetAttribute("poster")??
            main.QuerySelector(".attachments .still-image img[src]")?.GetAttribute("src");
        if(!Uri.TryCreate(image,UriKind.Absolute,out var media)||media.Scheme!="https"||media.IdnHost!="pbs.twimg.com")image=null;
        var ordered=refs.OrderBy(p=>p.Relation==Continuation&&p.Repositories.Length>0?0:p.Relation==Quoted?1:
            p.Relation==Continuation?2:p.Relation==Parent?3:4).Take(14).ToArray();
        var hasQuotes=main.QuerySelectorAll("a[href]").Any(a=>a.GetAttribute("href")?.EndsWith("/status/"+mainId.Id+"/quotes",StringComparison.Ordinal)==true);
        return new(body,file.Address.AbsoluteUri,ordered,related.Count(x=>x.Closest(".before-tweet")==null),image,HasQuotes:hasQuotes);
    }

    internal static PostRef[] IncomingQuotes(WebFile file,string target)
    {
        if (file.Address.GetLeftPart(UriPartial.Authority)!=IndexOrigin || file.Bytes.Length>2800000 ||
            !file.Address.AbsolutePath.EndsWith("/status/"+target+"/quotes",StringComparison.Ordinal))return [];
        using var doc=new HtmlParser().ParseDocument(file.Decode());
        var incoming=new List<PostRef>();
        foreach(var item in doc.QuerySelectorAll(".timeline-item").Take(40))
        {
            // Only consider a genuine backlink to this exact status, not other
            // posts, promoted links or navigation on the quotes page.
            bool mentions=item.QuerySelectorAll("a.quote-link[href],.tweet-content a[href]")
                .Select(a=>StatusLink(a.GetAttribute("href"),file.Address))
                .Any(u=>u!=null && XPost(new Uri(u))?.Id==target);
            if(!mentions)continue;
            var url=StatusLink(item.QuerySelector("a.tweet-link,.tweet-date a[href]")?.GetAttribute("href"),file.Address);
            if(url==null||XPost(new Uri(url)) is not {} author||author.Id==target)continue;
            var text=PlainContent(item.QuerySelector(".tweet-content"),file.Address);
            var links=ReposInText(text);
            if(links.Length>0)incoming.Add(new(url,"引用本帖",author.Name,ForModel(text).Clip(3500),links,false));
        }
        return incoming.DistinctBy(p=>p.Url).Take(4).ToArray();
    }

    static async Task<IndexedThread?> GetThread(IPublicWeb web,Page original,CancellationToken ct,StorePaths? paths)
    {
        var id=XPost(new Uri(original.Url))!.Value;
        string url=$"{IndexOrigin}/{id.Name}/status/{id.Id}";
        string? cache=paths==null?null:Path.Combine(paths.State,"公开讨论",id.Id+".html.txt");
        IndexedThread? current=null;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var file=await web.Read(url,false,timeout.Token);
            current=ParseThread(file,original);
            if(current!=null && cache!=null && current.Posts.Length>0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                StorePaths.NoReparse(Path.GetDirectoryName(cache)!);
                StorePaths.AtomicWrite(cache,file.Decode());
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is CaptureException or HttpRequestException or IOException or InputException or
            OperationCanceledException or InvalidOperationException or ArgumentException or UnauthorizedAccessException){}
        if(cache!=null && (current==null||current.Posts.Length==0) && File.Exists(cache))
        {
            try
            {
                StorePaths.NoReparse(Path.GetDirectoryName(cache)!);
                StorePaths.NoReparse(cache);
                if(new FileInfo(cache).Length<=2800000)
                {
                    var cached=ParseThread(new(new Uri(url),await File.ReadAllBytesAsync(cache,ct),"text/html","utf-8"),original);
                    if(cached!=null)return cached with {Cached=true};
                }
            }
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException){}
        }
        return current;
    }

    static async Task<Dictionary<string,string>> Destinations(IPublicWeb web,string body,CancellationToken ct)
    {
        var links=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(string raw in Links.Extract(body).Distinct().Take(8))
        {
            try
            {
                var u=Links.PublicUri(raw);
                if(u.IdnHost=="t.co")u=await web.ExpandShortLink(raw,ct);
                var url=Links.Normalize(u.AbsoluteUri).Url;
                if(u.IdnHost is not ("t.co" or "pic.twitter.com" or "pbs.twimg.com"))links[raw]=url;
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)when(ex is IOException or InputException or CaptureException or OperationCanceledException or HttpRequestException){}
        }
        return links;
    }

    internal static async Task<PostRef> VerifyPost(IPublicWeb web,PostRef part,CancellationToken ct)
    {
        try
        {
            var official=await ReadEmbed(web,new Uri(part.Url),ct);
            if(official==null || XPost(new Uri(official.Url)) is not {} id ||
                (!id.Name.Equals(part.Author,StringComparison.OrdinalIgnoreCase)&&part.Author!="i"))return part;
            var links=await Destinations(web,official.Body,ct);
            var verified=links.Values.Select(Links.RepositoryUrl).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(part.Repositories.Length>0&&verified.Length==0)return part;
            bool match=SameBeginning(official.Body,part.Text);
            var excerpt=match && part.Text.Length>0 ? part.Text : official.Body;
            return new(official.Url,part.Relation,id.Name,ForModel(excerpt).Clip(3500),verified,true,official.MediaLink);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is CaptureException or HttpRequestException or IOException or InputException or OperationCanceledException)
        { return part; }
    }

    static async Task<Page> ExpandDiscussion(IPublicWeb web,Page original,bool readThread,CancellationToken ct,StorePaths? paths,IAnalyzer? lookup)
    {
        var id=XPost(new Uri(original.Url))!.Value;
        var indexTask=readThread ? GetThread(web,original,ct,paths):Task.FromResult<IndexedThread?>(null);
        var destinations=await Destinations(web,original.Body,ct);
        var targets=destinations.Values.Distinct().ToArray();
        var index=await indexTask;
        var posts=(index?.Posts??[]).ToList();
        if(index is {HasQuotes:true} && !posts.Any(p=>p.Relation==Continuation && p.Repositories.Length>0)
            && !targets.Any(u=>Links.RepositoryUrl(u)!=null))
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                var quotes=await web.Read($"{IndexOrigin}/{id.Name}/status/{id.Id}/quotes",false,timeout.Token);
                posts.AddRange(IncomingQuotes(quotes,id.Id).Where(q=>!posts.Any(p=>p.Url==q.Url)));
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)when(ex is CaptureException or IOException or InputException or OperationCanceledException or HttpRequestException){}
        }
        var candidates=new List<Candidate>();
        var external=new List<string>();
        foreach(var url in targets)
        {
            var uri=new Uri(url);
            if(XPost(uri) is {} post)
            {
                if(readThread&&post.Id!=id.Id&&posts.All(p=>XPost(new Uri(p.Url))?.Id!=post.Id))
                    posts.Add(new(url,Quoted,post.Name,"",[],false));
            }
            else if(Links.RepositoryUrl(uri) is {} repo)candidates.Add(new(repo,97));
            else if(uri.Host is not ("x.com" or "twitter.com"))external.Add(url);
        }
        bool maybeLong=EndsWithEllipsis(original.Body);
        bool longer=index!=null && ExtendsPost(original.Body,index.Body);
        bool truncated=!longer && HasContinuationLink(original.Body,id.Id,destinations);
        string body=longer?index!.Body:original.Body;
        string? textSource=null;
        WebFile? metadata=null;
        if (readThread && maybeLong && (!longer || EndsWithEllipsis(body)))
        {
            try
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(9));
                var info=await web.Read($"https://api.fxtwitter.com/{id.Name}/status/{id.Id}",false,timeout.Token);
                var check=CheckPostText(info,original);
                if (check!=null)
                {
                    metadata=info;
                    if (!longer) truncated=check.Truncated;
                    if (check.Expansion is {} full && (!longer || ExtendsPost(body,full)))
                    {
                        body=full;
                        longer=true;
                        truncated=false;
                        textSource="FxTwitter";
                        // The public mirror is a source of leads, never independent proof of a repository.
                        foreach (var repo in ReposInText(full)) candidates.Add(new(repo,6));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is CaptureException or InputException or IOException or HttpRequestException or
                OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { }
        }
        if(index!=null)
        {
            foreach(string repo in ReposInText(index.Body))
                if(!candidates.Any(c=>c.Url.Equals(repo,StringComparison.OrdinalIgnoreCase)))candidates.Add(new(repo,6));
        }
        if(external.Count>0)body+="\n\n帖内链接（展开后）\n"+string.Join("\n",external.Select(ForModel));
        bool searched=false;
        if(readThread && lookup!=null && candidates.Count==0 && !posts.Any(p=>p.Relation==Continuation && p.Repositories.Length>0)
            && (truncated || maybeLong && original.MediaLink!=null || Regex.IsMatch(body,@"(?i)\b(?:repo|github|replies|source code|open.source|repository|firmware|microcontroller)\b|↓|评论|回复|开源|源码|仓库|项目地址|代码链接|(?:esp32|rust|modem|linux|arduino|android|python|software|hardware)\b"))
            && (index==null || !posts.Any(p=>p.Repositories.Length>0)))
        {
            try
            {
                searched=true;
                foreach(string value in (await lookup.FindReplies(original,ct)).Take(7))
                {
                    if(!Uri.TryCreate(value,UriKind.Absolute,out var u)||XPost(u) is not {} post||
                        post.Id==id.Id||posts.Any(p=>XPost(new Uri(p.Url))?.Id==post.Id))continue;
                    posts.Add(new($"https://x.com/{post.Name}/status/{post.Id}","检索到的相关帖",post.Name,"",[],false));
                }
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)when(ex is CaptureException or IOException or System.Text.Json.JsonException){}
        }
        var refs=posts.ToArray();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(28));
        var checks=Enumerable.Range(0,refs.Length).Where(i=>refs[i].Repositories.Length>0||refs[i].Relation is Quoted or Continuation||refs[i].Text.Length==0)
            .OrderByDescending(i=>refs[i].Repositories.Length>0).Take(9).ToArray();
        try
        {
            await Parallel.ForEachAsync(checks,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=budget.Token},
                async (i,token)=>refs[i]=await VerifyPost(web,refs[i],token));
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
        foreach(var part in refs)
        {
            int priority=!part.Verified?1:part.Relation==Continuation?92:part.Relation==Quoted?12:part.Relation==Parent?9:4;
            candidates.AddRange(part.Repositories.Select(r=>new Candidate(r,priority)));
        }
        var articleImages=new List<ArticleImage>();
        foreach(string url in external.Take(2))
        {
            try
            {
                var landing=await web.Read(url,false,ct);
                if(Links.RepositoryUrl(landing.Address) is {} repo)candidates.Add(new(repo,89));
                else if (landing.MediaType is "text/html" or "application/xhtml+xml" && XPost(landing.Address)==null)
                {
                    var article=Extract.Parse(landing);
                    if (Extract.BestRepo(article.Candidates) is {} linked) candidates.Add(new(linked,11));
                    if (article.Warning==null) articleImages.AddRange(article.ArticleImages);
                }
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex)when(ex is CaptureException or InputException or IOException or HttpRequestException or OperationCanceledException){}
        }
        var ranked=candidates.OrderByDescending(c=>c.Score).DistinctBy(c=>c.Url,StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        string? warning=null;
        if(truncated)warning="X 长文被截断，当前仅保留了可见部分。";
        else if(readThread && index==null && ranked.Length==0 && Regex.IsMatch(body,@"(?i)\b(?:repo|github|replies|thread|below)\b|↓|评论|回复|源码"))
            warning="未取得公开讨论，可能遗漏回复中的项目链接。";
        return original with { Body=body, Candidates=ranked, Warning=warning, CoverUrl=index?.Poster ?? original.CoverUrl,PostMetadata=metadata,
            ArticleImages=articleImages.DistinctBy(x=>x.ImageUrl).ToArray(),
            Discussion=new(index?.Url,longer,index?.VisibleReplies??0,refs.Where(x=>x.Text.Length>0||x.MediaLink!=null).ToArray(),index?.Cached==true,searched,textSource) };
    }
}
