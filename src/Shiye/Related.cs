using System.Text.RegularExpressions;

namespace Shiye;

// A reference is an undirected relationship. The displayed title is read from the entry, never copied into the edge.
internal sealed record Reference(string Id,string Title,string Kind,string Reason,
    [property: System.Text.Json.Serialization.JsonIgnore] string Folder);
internal sealed record MatchFacts(string Summary,string[] Topics);
internal sealed record MatchChoice(int Index,string Reason);
internal sealed record MatchCard(string Id,string Title,string Summary,string Url,Repository[] Repos,
    string[]? ProjectUrls=null,string[]? AnalysisTags=null)
{
    public string[] Projects => Related.Projects(Url,ProjectUrls ?? Repos.Where(r=>r.Commit!=null).Select(r=>r.Url));
    public MatchFacts Facts => new(Social.ForModel(Text.Line(Summary,240)),
        Text.Tags((AnalysisTags ?? []).Concat(Projects.Select(p=>p.Split('/')[^1]))).Select(Social.ForModel).ToArray());
}

internal sealed record Connection(string Id,string Kind,string Reason);
internal sealed record LinkPlan(Connection[] Links,string[] Reviewed);

internal static class Related
{
    public static string[] Projects(string url,IEnumerable<string> sources) =>
        sources.Prepend(url).Select(Links.RepositoryUrl).OfType<string>()
            .Select(x=>x.StartsWith("https://github.com/",StringComparison.Ordinal) ? x.ToLowerInvariant() : x)
            .Distinct(StringComparer.Ordinal).ToArray();

    static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "and","for","from","with","the","this","use","using","github","com","https","html","http","app",
        "项目","实现","技术","一个","可以","通过","基于","使用","支持","进行","用于","开源","作者","提供","如何","系统",
        "工具","功能","方法","利用","分析","设计","方案","测试","数据","本地","开发","平台","硬件","软件","模型","自动"
    };

    // Shortlist locally. Han bigrams overlap across word boundaries; only a further comparison can confirm a match.
    static HashSet<string> Terms(MatchCard card)
    {
        var s = Text.Fold(card.Title+" "+card.Summary+" "+string.Join(' ',card.Facts.Topics));
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(s,@"[a-z0-9][a-z0-9+#]*(?:[-.][a-z0-9]+)*|[\u3400-\u9fff]+"))
        {
            var token = match.Value;
            if (token[0] >= '\u3400')
            {
                for (int i=1; i<token.Length; i++) words.Add(token.Substring(i-1,2));
            }
            else if (token.Length >= 2 && token.Any(char.IsAsciiLetter))
            {
                words.Add(token);
                if (token.IndexOf('-') is int split && split >= 4) words.Add(token[..split]);
            }
        }
        words.ExceptWith(Common);
        return words;
    }

    internal static async Task<LinkPlan> Plan(Library library,MatchCard current,IAnalyzer analyzer,CancellationToken ct)
    {
        var direct = new List<Connection>();
        var candidates = new List<(MatchCard Item,int Score)>();
        var projects = current.Projects;
        var terms = Terms(current);
        foreach (var old in library.Comparable(current.Id))
        {
            ct.ThrowIfCancellationRequested();
            var common = projects.Intersect(old.Projects,StringComparer.Ordinal).FirstOrDefault();
            if (common != null)
            {
                direct.Add(new(old.Id,"repository","同一仓库 · "+new Uri(common).AbsolutePath.Trim('/')));
                continue;
            }
            var matches = Terms(old).Where(terms.Contains).ToArray();
            // A shared project name, device model or multiple specific Chinese terms justify a look, never a link.
            int score = matches.Sum(x=>x.Length>=5 ? 3 : x.Length>=3 ? 2 : 1);
            if (score >= 2) candidates.Add((old,score));
        }
        var shortlist = candidates.OrderByDescending(x=>x.Score).Take(8).Select(x=>x.Item).ToArray();
        if (shortlist.Length == 0) return new(direct.ToArray(),[]);
        try
        {
            var choices = await analyzer.Compare(current.Facts,shortlist.Select(x=>x.Facts).ToArray(),ct);
            foreach (var choice in choices.Where(x=>x != null && x.Index>0 && x.Index<=shortlist.Length)
                .DistinctBy(x=>x.Index).Take(3))
            {
                var reason = Text.Line(choice.Reason,100);
                if (reason.Length is < 4 or > 64 || reason.Contains("://")) continue;
                direct.Add(new(shortlist[choice.Index-1].Id,"topic",reason));
            }
            return new(direct.ToArray(),shortlist.Select(x=>x.Id).ToArray());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            library.Paths.Warn("compare "+current.Id,ex);
            // An optional comparison must not discard the report, confirmed repositories or earlier references.
            return new(direct.ToArray(),[]);
        }
    }
}
