using Microsoft.Data.Sqlite;

namespace Shiye;

internal sealed partial class Library
{
    public Entry Detail(string id)
    {
        lock (gate)
        {
            var entry = Get(id);
            entry.Related = entry.LinkedUrls();
            entry.Usage = ItemUsage(id);
            entry.Collections = entry.Trashed == null ? CollectionsForItem(id) : [];
            entry.References = entry.Trashed == null ? References(id) : [];
            entry.Report = WithReferenceFooter(entry.Report,entry.References);
            return entry;
        }
    }

    Reference[] References(string id)
    {
        using var cmd = Command("""
            SELECT e.id, json_extract(e.card,'$.title'), l.kind, l.reason, json_extract(e.card,'$.folder')
            FROM entry_links l JOIN entries e ON e.id = CASE WHEN l.a=$p0 THEN l.b ELSE l.a END
            WHERE (l.a=$p0 OR l.b=$p0) AND l.hidden=0 AND json_extract(e.card,'$.trashed') IS NULL
            ORDER BY l.kind='repository' DESC, e.created DESC, e.id
            """,id);
        using var reader = cmd.ExecuteReader();
        var result = new List<Reference>();
        while (reader.Read()) result.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4)));
        return result.ToArray();
    }

    const string FooterStart="\n\n<!-- shiye-references -->\n";
    const string FooterEnd="\n<!-- /shiye-references -->\n";

    // Links in exported Markdown work offline and follow a renamed sibling folder. Keep them out of
    // the indexed report so a reference never becomes evidence for the next analysis or search.
    static string WithReferenceFooter(string raw,Reference[] refs)
    {
        if (raw.Length==0 || refs.Length==0) return raw;
        var links=refs.Select(r=>$"- [{Text.Md(r.Title)}](<../{Uri.EscapeDataString(r.Folder)}/分析报告.md>) · {Text.Md(r.Reason)}");
        return raw+FooterStart+"## 相关收藏\n\n"+string.Join('\n',links)+FooterEnd;
    }

    void RefreshReferenceFiles(IEnumerable<string> ids)
    {
        foreach (string id in ids.Distinct())
        {
            try
            {
                var item=Get(id);
                if (item.Report.Length==0) continue;
                var file=Path.Combine(Paths.Folder(item.Folder),"分析报告.md");
                StorePaths.NoReparse(file);
                if (!File.Exists(file) || new FileInfo(file).Length>4_000_000) continue;
                var existing=File.ReadAllText(file);
                // A backlink must never overwrite someone's hand-edited Markdown.
                if (existing!=item.Report && !(existing.StartsWith(item.Report+FooterStart,StringComparison.Ordinal) &&
                    existing.EndsWith(FooterEnd,StringComparison.Ordinal))) continue;
                var updated=WithReferenceFooter(item.Report,item.Trashed==null?References(id):[]);
                if (updated!=existing) StorePaths.AtomicWrite(file,updated);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InputException)
            { Paths.Warn("reference file "+id,ex); }
        }
    }

    internal MatchCard[] Comparable(string id)
    {
        lock (gate)
        {
            using var cmd = Command("""
                SELECT card FROM entries e WHERE id<>$p0
                  AND json_extract(card,'$.trashed') IS NULL AND json_extract(card,'$.analyzed') IS NOT NULL
                  AND NOT EXISTS(SELECT 1 FROM entry_links
                    WHERE a=min(e.id,$p0) AND b=max(e.id,$p0) AND hidden=1)
                ORDER BY created DESC,rowid DESC
                """,id);
            using var reader = cmd.ExecuteReader();
            var cards = new List<MatchCard>();
            while (reader.Read()) cards.Add(Json.Decode<MatchCard>(reader.GetString(0)));
            return cards.ToArray();
        }
    }

    void ApplyLinks(string id,LinkPlan plan,SqliteTransaction transaction)
    {
        // Do not overwrite exclusions, even if the user dismissed a match while the comparison was running.
        void Execute(string sql,params object[] args)
        {
            using var cmd = Command(sql,args);
            cmd.Transaction = transaction;
            cmd.ExecuteNonQuery();
        }
        Execute("""
            DELETE FROM entry_links WHERE (a=$p0 OR b=$p0) AND hidden=0 AND kind='repository'
              AND EXISTS(SELECT 1 FROM entries e WHERE e.id=CASE WHEN a=$p0 THEN b ELSE a END
                         AND json_extract(e.card,'$.trashed') IS NULL)
            """,id);
        foreach (string other in plan.Reviewed)
            Execute("""
                DELETE FROM entry_links WHERE a=min($p0,$p1) AND b=max($p0,$p1) AND hidden=0
                  AND EXISTS(SELECT 1 FROM entries WHERE id=$p1 AND json_extract(card,'$.trashed') IS NULL)
                """,id,other);
        foreach (var link in plan.Links.DistinctBy(x=>x.Id))
            Execute("""
                INSERT INTO entry_links(a,b,kind,reason)
                SELECT min($p0,$p1),max($p0,$p1),$p2,$p3
                FROM entries WHERE id=$p1 AND id<>$p0 AND json_extract(card,'$.trashed') IS NULL
                  AND json_extract(card,'$.analyzed') IS NOT NULL
                ON CONFLICT(a,b) DO UPDATE SET kind=excluded.kind,reason=excluded.reason WHERE hidden=0
                """,id,link.Id,link.Kind,link.Reason);
    }

    public void HideReference(string id,string other,bool hidden)
    {
        lock (gate)
        {
            using var cmd = Command("UPDATE entry_links SET hidden=$p2 WHERE a=min($p0,$p1) AND b=max($p0,$p1)",id,other,hidden?1:0);
            if (cmd.ExecuteNonQuery()==0) throw new InputException("没有这条关联。");
            RefreshReferenceFiles([id,other]);
            Interlocked.Increment(ref revision);
        }
    }
}
