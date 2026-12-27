using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Shiye;

/// <summary>SQLite is authoritative. The per-entry files are portable, human-readable copies.</summary>
internal sealed partial class Library : IDisposable
{
    readonly SqliteConnection db;
    readonly Lock gate = new();
    public StorePaths Paths { get; }
    long revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long Revision => Interlocked.Read(ref revision);
    Preferences preferences;
    public Preferences Settings { get { lock (gate) return preferences; } }

    public Library(StorePaths paths, Func<Preferences>? defaults = null)
    {
        Paths = paths;
        paths.Init();
        db = new(new SqliteConnectionStringBuilder { DataSource = paths.Db, Pooling = false }.ToString());
        db.Open();
        using var init = Command("""
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;
            PRAGMA synchronous=FULL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS entries(
              id TEXT PRIMARY KEY, url_key TEXT NOT NULL UNIQUE, created INTEGER NOT NULL,
              card TEXT NOT NULL, payload TEXT NOT NULL, search TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS by_date ON entries(created DESC);
            CREATE TABLE IF NOT EXISTS collections(
              id TEXT PRIMARY KEY, name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE
            );
            CREATE TABLE IF NOT EXISTS collection_items(
              collection_id TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
              item_id TEXT NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
              PRIMARY KEY(collection_id,item_id)
            ) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS collections_by_item ON collection_items(item_id);
            CREATE TABLE IF NOT EXISTS model_usage(
              time_ms INTEGER NOT NULL, item_id TEXT, service TEXT NOT NULL, task TEXT NOT NULL,
              input INTEGER, output INTEGER, cached INTEGER, total INTEGER
            );
            CREATE INDEX IF NOT EXISTS usage_by_time ON model_usage(time_ms);
            CREATE INDEX IF NOT EXISTS usage_by_item ON model_usage(item_id);
            CREATE TABLE IF NOT EXISTS entry_links(
              a TEXT NOT NULL REFERENCES entries(id), b TEXT NOT NULL REFERENCES entries(id),
              kind TEXT NOT NULL, reason TEXT NOT NULL, hidden INTEGER NOT NULL DEFAULT 0,
              PRIMARY KEY(a,b), CHECK(a<b)
            ) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS links_by_b ON entry_links(b);
            CREATE TABLE IF NOT EXISTS state(k TEXT PRIMARY KEY, v TEXT NOT NULL);
            """);
        init.ExecuteNonQuery();
        using var cmd = Command("SELECT v FROM state WHERE k='settings'");
        preferences = cmd.ExecuteScalar() is string s ? Json.Decode<Preferences>(s) : defaults?.Invoke() ?? new();
    }

    SqliteCommand Command(string sql, params object[] args)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < args.Length; i++) cmd.Parameters.AddWithValue("$p" + i, args[i]);
        return cmd;
    }

    public void SetSettings(Preferences value)
    {
        lock (gate)
        {
            using var cmd = Command("INSERT OR REPLACE INTO state(k,v) VALUES('settings',$p0)", Json.Encode(value));
            cmd.ExecuteNonQuery();
            preferences = value;
            Interlocked.Increment(ref revision);
        }
    }

    public void UpdateSettings(Func<Preferences,Preferences> change)
    {
        lock (gate) SetSettings(change(preferences));
    }

    public Entry? Find(string id)
    {
        lock (gate)
        {
            using var cmd = Command("SELECT payload FROM entries WHERE id=$p0", id);
            return cmd.ExecuteScalar() is string entry ? Json.Decode<Entry>(entry) : null;
        }
    }

    public Entry Get(string id) => Find(id) ?? throw new InputException("找不到这条收藏。");

    public List<JsonElement> Cards()
    {
        lock (gate)
        {
            using var cmd = Command("SELECT card FROM entries ORDER BY created DESC, rowid DESC");
            using var reader = cmd.ExecuteReader();
            var cards = new List<JsonElement>();
            while (reader.Read()) cards.Add(Json.Decode<JsonElement>(reader.GetString(0)));
            return cards;
        }
    }

    public Dictionary<string, string> Search(string? raw)
    {
        var terms = Text.Fold(Text.Line(raw, 200)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Distinct().Take(12).ToArray();
        if (terms.Length == 0) return [];
        lock (gate)
        {
            var conditions = string.Join(" AND ", terms.Select((_, i) => $"instr(search,$p{i})>0"));
            using var cmd = Command($"SELECT id, substr(search, max(1, instr(search,$p0)-35), 120) FROM entries WHERE {conditions}", terms);
            using var reader = cmd.ExecuteReader();
            var results = new Dictionary<string, string>();
            while (reader.Read()) results[reader.GetString(0)] = Text.Line(reader.GetString(1));
            return results;
        }
    }

    public string[] Pending()
    {
        lock (gate)
        {
            using var cmd = Command("""
                SELECT id FROM entries WHERE json_extract(card,'$.trashed') IS NULL
                  AND json_extract(card,'$.status') IN ('queued','fetching','cloning','analyzing')
                  ORDER BY created ASC, rowid ASC
                """);
            using var reader = cmd.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read()) ids.Add(reader.GetString(0));
            return ids.ToArray();
        }
    }

    public Added[] Add(AddRequest req)
    {
        Submission[] submissions = Intake.Parse(req);
        if (submissions.Length > 1 && (!string.IsNullOrWhiteSpace(req.Supplement) || !string.IsNullOrWhiteSpace(req.Repository)))
            throw new InputException("补充原文或指定仓库时，请一次只提交一个链接。");
        var repo = Links.RepoHint(req.Repository);
        var added = new List<Added>();
        lock (gate)
        {
            var collections = CheckedCollections(req.CollectionIds);
            foreach (var input in submissions)
            {
                var link = input.Link;
                using var lookup = Command("SELECT payload FROM entries WHERE url_key=$p0", link.Key);
                if (lookup.ExecuteScalar() is string stored)
                {
                    var existing = Json.Decode<Entry>(stored);
                    bool restored = existing.Trashed is not null;
                    bool enriched = link.Url.Length > 0 && input.Original.Length > 0 &&
                        !existing.Original.Contains(input.Original,StringComparison.Ordinal) &&
                        existing.Original.Length + input.Original.Length + 2 <= Intake.MaxText;
                    if (enriched)
                    {
                        existing.Original = (existing.Original + "\n\n" + input.Original).Trim();
                        existing.Related = existing.Related.Concat(input.Related).Distinct().ToArray();
                        if (existing.Status != Stage.Queued) existing.Status = Stage.Queued;
                        existing.Issues = [];
                    }
                    if (restored) existing.Trashed = null;
                    if (restored || enriched) Save(existing, true, collectionIds:collections);
                    else if (collections.Length > 0) ChangeMembership(new([existing.Id],collections));
                    added.Add(new(existing.Id, existing.Url, true, restored, enriched));
                    continue;
                }
                var entry = new Entry
                {
                    Url = link.Url, Key = link.Key, Host = link.Host, Title = link.Title, Kind = link.Kind,
                    Original = input.Original, Related = input.Related,
                    Note = req.Note?.Trim().Clip(16000) ?? "", Starred = req.Starred,
                    RepositoryHint = repo, Supplement = req.Supplement?.Trim().Clip(120000) ?? "",
                    Tags = Text.Tags(req.Tags ?? [])
                };
                entry.Folder = entry.ExpectedFolder;
                Save(entry, true, collectionIds:collections);
                added.Add(new(entry.Id, entry.Url, false));
            }
        }
        return added.ToArray();
    }

    public Entry Change(string id, Action<Entry> update, bool sync = false, bool rename = false, LinkPlan? links = null)
    {
        lock (gate)
        {
            var item = Get(id);
            update(item);
            if (rename) RenameFolder(item);
            Save(item, sync, links);
            return item;
        }
    }

    public Entry Edit(string id, EditRequest patch) => Change(id, e =>
    {
        if (patch.Title != null)
        {
            var title = Text.Line(patch.Title, 120);
            if (title.Length == 0) throw new InputException("标题不能为空。");
            if (title != e.Title)
            {
                // A label edit changes the visible name and its two portable copies
                // together. Never move a directory while the worker is writing to it.
                var heading="# "+Text.Md(e.Title);
                if (e.Report.StartsWith(heading+"\n",StringComparison.Ordinal) ||
                    e.Report.StartsWith(heading+"\r\n",StringComparison.Ordinal))
                    e.Report="# "+Text.Md(title)+e.Report[heading.Length..];
                e.Title = title;
                e.TitleLocked = true;
                if (!Stage.Busy(e.Status)) RenameFolder(e);
            }
        }
        if (patch.Tags != null)
        {
            var tags = Text.Tags(patch.Tags);
            if (!e.Tags.SequenceEqual(tags)) { e.Tags = tags; e.TagsLocked = true; }
        }
        if (patch.Note != null) e.Note = patch.Note.Trim().Clip(16000);
        if (patch.Starred.HasValue) e.Starred = patch.Starred.Value;
    }, true);

    void RenameFolder(Entry e)
    {
        if (e.Folder == e.ExpectedFolder) return;
        var destination = Paths.Folder(e.ExpectedFolder);
        try
        {
            var old = Paths.Folder(e.Folder);
            if (Directory.Exists(old)) Directory.Move(old, destination);
            else if (Directory.Exists(destination)) throw new IOException("该目录已存在。");
            e.Folder = e.ExpectedFolder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Paths.Warn("rename " + e.Id, ex);
            e.Issues = [.. e.Issues, "文件夹被占用，已保留原目录名。"];
        }
    }

    void Save(Entry e, bool sync, LinkPlan? links = null, string[]? collectionIds = null)
    {
        var neighbors = sync && e.Analyzed != null ? References(e.Id) : [];
        e.Updated = DateTimeOffset.Now;
        if (sync)
        {
            try { Mirror(e); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Paths.Warn("sync " + e.Id, ex);
                e.Issues = [.. e.Issues, "本地文件写入失败，内容仍保留在索引里。请检查可用空间及目录权限。"];
                if (e.Status == Stage.Ready) e.Status = Stage.Attention;
            }
        }
        using var transaction = links != null || collectionIds is {Length:>0} ? db.BeginTransaction() : null;
        using var cmd = Command("""
            INSERT INTO entries(id,url_key,created,card,payload,search)
              VALUES($p0,$p1,$p2,$p3,$p4,$p5)
            ON CONFLICT(id) DO UPDATE SET card=excluded.card,payload=excluded.payload,search=excluded.search
            """, e.Id, e.Key, e.Created.ToUnixTimeMilliseconds(), Json.Encode(e.Card()), Json.Encode(e), e.Searchable());
        cmd.Transaction = transaction;
        cmd.ExecuteNonQuery();
        if (transaction != null)
        {
            if(links != null) ApplyLinks(e.Id,links,transaction);
            if(collectionIds is {Length:>0}) AddMembers([e.Id],collectionIds,transaction);
            transaction.Commit();
        }
        if (sync && (neighbors.Length>0 || links is { Links.Length:>0 }))
            RefreshReferenceFiles([e.Id, ..neighbors.Select(r=>r.Id), ..(links?.Links ?? []).Select(r=>r.Id)]);
        Interlocked.Increment(ref revision);
    }

    void Mirror(Entry e)
    {
        var dir = Paths.Folder(e.Folder);
        Directory.CreateDirectory(dir);
        void Put(string file, string text) => StorePaths.AtomicWrite(Path.Combine(dir, file), text);
        if (e.Report.Length > 0) Put("分析报告.md", e.Report);
        if (e.Body.Length > 0) Put("原文摘录.txt", $"{e.SourceTitle}\n{e.ResolvedUrl ?? e.Url}\n\n{e.Body}\n");
        if(e.Discussion is {Posts.Length:>0} discussion)
        {
            var parts=discussion.Posts.Select(p=>$"## {p.Relation} @{p.Author}\n\n{p.Url}\n\n{p.Text}\n\n"+
                string.Concat(e.Photos.Where(x=>x.PostUrl==p.Url).Select(x=>$"![{Text.Md(x.Caption ?? x.Relation)}](<{x.File}>)\n\n"))+
                (p.Repositories.Length>0?(p.Verified?"链接已核对":"待核对链接")+"\n"+string.Join('\n',p.Repositories):""));
            var heading=discussion.Platform==Bilibili.Platform?"# UP 主置顶评论\n\n视频":"# 引用与回复\n\n主帖";
            Put("引用与回复.md",$"{heading} {e.Url}\n\n仅收录公开可见的相关内容。\n\n"+string.Join("\n\n---\n\n",parts)+"\n");
        }
        if (e.Original.Length > 0) Put("原始内容.txt", e.Original);
        if (e.Supplement.Length > 0 || File.Exists(Path.Combine(dir, "补充原文.txt"))) Put("补充原文.txt", e.Supplement);
        if (e.Note.Length > 0 || File.Exists(Path.Combine(dir, "我的笔记.md"))) Put("我的笔记.md", e.Note);
        var linked=e.LinkedUrls();
        if (e.Url.Length > 0 || linked.Length > 0) Put("原始链接.txt", string.Join('\n', new[] { e.Url }.Concat(linked).Where(u=>u.Length>0)) + "\n");
        Put("收藏.json", JsonSerializer.Serialize(new {
            e.Id, e.Url, e.Title, e.SourceTitle, e.ResolvedUrl, e.Kind, e.Author, e.Summary, e.Finding, e.Tags, e.Note, e.Starred,
            e.Created, e.Updated, e.Trashed, e.Status, e.Analyzed, e.AnalysisBy, e.Evidence, e.Issues, e.Repos, e.Candidates, e.PdfFile, e.Cover, e.Photos, Related=linked, e.ContentSource, e.Discussion
        }, Json.Pretty));
    }

    public void Dispose() { lock (gate) db.Dispose(); }
}
