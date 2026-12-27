using System.Diagnostics;
using Microsoft.Win32;

namespace Shiye;

internal sealed class Startup(bool enabled)
{
    const string RegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RegName = "ShiyeFavorites";
    static string Command => $"\"{Environment.ProcessPath}\" --background";
    public bool Available => enabled;
    public bool Active
    {
        get
        {
            if (!enabled) return false;
            using var key = Registry.CurrentUser.OpenSubKey(RegPath);
            return string.Equals(key?.GetValue(RegName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            if (!enabled) throw new InputException("测试实例不修改开机设置。");
            using var key = Registry.CurrentUser.CreateSubKey(RegPath);
            if (value) key.SetValue(RegName, Command, RegistryValueKind.String);
            else if (Active) key.DeleteValue(RegName, false);
        }
    }
}

internal sealed class Desktop(Library db, Startup startup)
{
    public Startup Startup => startup;
    public event Action<string>? WindowRequested;
    public void Show(string route = "") => WindowRequested?.Invoke(route);
    public static void Shell(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    public string Locate(string? id, string? action, int index = 0)
    {
        if (string.IsNullOrEmpty(id)) return db.Paths.Root;
        var e = db.Get(id);
        string path = db.Paths.Folder(e.Folder);
        if (action == "repo")
        {
            if (index < 0 || index >= e.Repos.Length || e.Repos[index].Directory is not { } rel)
                throw new InputException("这条记录没有本地源码。");
            if (!rel.StartsWith("源码\\", StringComparison.Ordinal) || Path.GetFileName(rel) != rel[3..])
                throw new InputException("源码目录异常。");
            StorePaths.NoReparse(Path.Combine(path, "源码"));
            path = Path.Combine(path, rel);
            StorePaths.NoReparse(path);
        }
        if (!Directory.Exists(path)) throw new InputException("未找到本地目录，可能已被移动。");
        return path;
    }

    public void Open(string? id, string? action, int index = 0) => Shell(Locate(id, action, index));

    public string Export()
    {
        var dest = Path.Combine(db.Paths.Root, "导出");
        StorePaths.NoReparse(dest);
        Directory.CreateDirectory(dest);
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var snapshot = db.Snapshot();
        var items = snapshot.Items.Where(x => x.GetProperty("trashed").ValueKind == System.Text.Json.JsonValueKind.Null)
            .Select(c => db.Detail(c.GetProperty("id").GetString()!)).ToArray();
        var b = new System.Text.StringBuilder("""
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <META HTTP-EQUIV="Content-Type" CONTENT="text/html; charset=UTF-8">
            <TITLE>拾页收藏</TITLE>
            <H1>拾页收藏</H1>
            <DL><p>
            """);
        b.AppendLine();
        void Bookmark(Entry i)
        {
            if (i.Url.Length == 0) return;
            b.AppendLine($"    <DT><A HREF=\"{System.Net.WebUtility.HtmlEncode(i.Url)}\" ADD_DATE=\"{i.Created.ToUnixTimeSeconds()}\">{System.Net.WebUtility.HtmlEncode(i.Title)}</A>");
        }
        var byId=items.ToDictionary(e=>e.Id);
        foreach(var collection in snapshot.Collections)
        {
            b.AppendLine($"    <DT><H3>{System.Net.WebUtility.HtmlEncode(collection.Name)}</H3>");
            b.AppendLine("    <DL><p>");
            foreach(var id in collection.ItemIds)
                if(byId.TryGetValue(id,out var item)) Bookmark(item);
            b.AppendLine("    </DL><p>");
        }
        foreach(var item in items.Where(e=>e.Collections is not {Length:>0})) Bookmark(item);
        b.AppendLine("</DL><p>");
        StorePaths.AtomicWrite(Path.Combine(dest, name + "-书签.html"), b.ToString());
        StorePaths.AtomicWrite(Path.Combine(dest, name + "-收藏.json"), System.Text.Json.JsonSerializer.Serialize(
            items.Select(e => new { e.Id, e.Url, e.Title, e.Author, e.Tags, e.Created, e.Starred, e.Kind, e.Summary, e.Finding,
                e.Note, e.Folder, e.Repos, e.Analyzed, e.AnalysisBy, e.Status, e.Report, e.Original, e.Related, e.Supplement, e.Photos, e.References, e.Collections }), Json.Pretty));
        return dest;
    }

    DateTime lastChecked = DateTime.MinValue;
    string codex = "unknown";
    readonly SemaphoreSlim probeLock = new(1);

    public async Task<string> CheckCodex(bool force, CancellationToken ct)
    {
        await probeLock.WaitAsync(ct);
        try
        {
            if (!force && DateTime.UtcNow - lastChecked < TimeSpan.FromMinutes(4)) return codex;
            var path = ProcessTools.Codex;
            if (path == null) codex = "missing";
            else
            {
                try
                {
                    var r = await ProcessTools.Run(path, ["login", "status"], db.Paths.Work, 12, ct);
                    codex = r.Code == 0 ? "connected" : "signedOut";
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { codex = "unknown"; db.Paths.Warn("codex probe", ex); }
            }
            lastChecked = DateTime.UtcNow;
            return codex;
        }
        finally { probeLock.Release(); }
    }
}
