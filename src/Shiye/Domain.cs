using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shiye;

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Decode<T>(string value) => JsonSerializer.Deserialize<T>(value, Options)
        ?? throw new InvalidDataException("无法读取记录。");
}

internal sealed class InputException(string message) : Exception(message);
internal sealed class CaptureException(string message) : Exception(message)
{
    // Set only for HTTP 403 on a possible web page, after validating redirects.
    internal Uri? ForbiddenPage { get; init; }
}

internal static class Text
{
    public static string Clip(this string? text, int length)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Length <= length) return text;
        return text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    public static string Line(string? text, int length = 150) =>
        Regex.Replace(text ?? "", @"[\p{Cc}\p{Cf}\s]+", " ").Trim().Clip(length);

    public static string[] Tags(IEnumerable<string?> tags) => tags
        .Select(x => Line(x, 30).TrimStart('#').Trim()).Where(x => x.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray();

    public static string Fold(string text) => text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();

    public static string FileLabel(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(Line(title).Replace('/', '／').Replace(':','：').Where(c => !invalid.Contains(c)).ToArray())
            .Trim(' ', '.').Clip(52).Trim(' ', '.');
        return name.Length > 0 ? name : "未命名收藏";
    }
    public static string Md(string s) => Regex.Replace(s, @"([\\\[\]`*_<>])", @"\$1");
}

internal sealed record StorePaths(string Root)
{
    public string State => Path.Combine(Root, ".拾页");
    public string Db => Path.Combine(State, "index.sqlite3");
    public string Log => Path.Combine(State, "运行.log");
    public string Work => Path.Combine(State, "work");
    public string Browser => Path.Combine(State, "browser");

    public void Init()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Work);
        File.SetAttributes(State, File.GetAttributes(State) | FileAttributes.Hidden);
    }

    public string Folder(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
            throw new InvalidDataException("归档路径无效。");
        var dir = Path.Combine(Root, name);
        NoReparse(dir);
        return dir;
    }

    public static void NoReparse(string path)
    {
        if (Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("归档路径指向链接，已停止写入。");
    }

    public void Warn(string what, Exception e)
    {
        try
        {
            if (new FileInfo(Log) is { Exists: true, Length: > 1024 * 1024 })
                File.Move(Log, Log + ".old", true);
            File.AppendAllText(Log, $"{DateTimeOffset.Now:O} {what} {e.GetType().Name} {Text.Line(e.Message, 260)}\n");
        }
        catch { /* The log must never block recovery. */ }
    }

    public static void AtomicWrite(string path, string body)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
        try
        {
            File.WriteAllText(temp, body, new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal static class Stage
{
    public const string Queued = "queued", Fetching = "fetching", Cloning = "cloning",
        Analyzing = "analyzing", Ready = "ready", Attention = "attention", Failed = "failed", Saved = "saved";
    public static bool Busy(string status) => status is Queued or Fetching or Cloning or Analyzing;
}

internal sealed record Repository(string Url, string Name, string? Commit = null, string? Directory = null,
    string? Error = null, string? Branch = null, int OmittedFiles = 0);
internal sealed record PostRef(string Url, string Relation, string Author, string Text, string[] Repositories, bool Verified,
    string? MediaLink = null);
internal sealed record PostPhoto(string File, string Url, string PostUrl, string Relation, string? Caption = null, string? Digest = null);
internal sealed record PublicDiscussion(string? Index, bool Expanded, int VisibleReplies, PostRef[] Posts, bool Cached = false,
    bool Searched = false, string? TextSource = null, string? Platform = null, bool Unavailable = false);
internal sealed record SourceNote(string Url, string Commit, string Excerpt);

internal sealed class Entry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Url { get; set; } = "";
    public string Key { get; set; } = "";
    public string Host { get; set; } = "";
    public string Title { get; set; } = "";
    public bool TitleLocked { get; set; }
    public string Kind { get; set; } = "article";
    public string Summary { get; set; } = "";
    public string Finding { get; set; } = "";
    public string[] Tags { get; set; } = [];
    public bool TagsLocked { get; set; }
    public string Note { get; set; } = "";
    public bool Starred { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? Trashed { get; set; }
    public string Status { get; set; } = Stage.Queued;
    public string[] Issues { get; set; } = [];
    public string Folder { get; set; } = "";
    public string? SourceTitle { get; set; }
    public string? ResolvedUrl { get; set; }
    public string Body { get; set; } = "";
    public string Original { get; set; } = "";
    public string[] Related { get; set; } = [];
    public string[] SourceLinks { get; set; } = [];
    public string[] LinkedUrls() => Related.Concat(SourceLinks).Where(url=>url!=Url).Distinct().ToArray();
    public string? ContentSource { get; set; }
    public PublicDiscussion? Discussion { get; set; }
    public string Report { get; set; } = "";
    public DateTimeOffset? Analyzed { get; set; }
    public string? AnalysisBy { get; set; }
    public string Supplement { get; set; } = "";
    public string? RepositoryHint { get; set; }
    public Repository[] Repos { get; set; } = [];
    public string[] Candidates { get; set; } = [];
    public string? PdfFile { get; set; }
    public string? Cover { get; set; }
    public PostPhoto[] Photos { get; set; } = [];
    public string[]? ProjectUrls { get; set; }
    public string[]? AnalysisTags { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Reference[]? References { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public UsageSummary? Usage { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CollectionLabel[]? Collections { get; set; }
    public int Attempts { get; set; }
    public string? Author { get; set; }
    public string? Description { get; set; }
    public string? Evidence { get; set; }
    public string SourceSample { get; set; } = "";
    public SourceNote[] CodeNotes { get; set; } = [];
    public bool Manual { get; set; }

    public string ExpectedFolder => $"{Created:yyyy-MM-dd} {Text.FileLabel(Title)} [{Id[..8]}]";
    public string Searchable() => Text.Fold(string.Join('\n', new[] { Title, Host, Url, Summary, Finding,
        string.Join(' ', Tags), Note, Author, string.Join('\n', Repos.Select(r => r.Url)), Report, SourceTitle, Body, Original, Supplement, string.Join('\n',LinkedUrls()),
        string.Join('\n',(Discussion?.Posts ?? []).Select(p => $"{p.Author} {p.Url} {p.Text}")) }));
    public object Card() => new { Id, Url, Host, Title, Kind, Summary, Finding, Tags, Note, Starred, Created, Updated,
        Trashed, Status, Issues, Folder, Repos, Cover, PdfFile, Analyzed, AnalysisBy, Author, ProjectUrls, AnalysisTags, HasReport = Report.Length > 0 };
}

internal sealed record AddRequest(string[]? Urls = null, string? Note = null, string[]? Tags = null,
    string? Supplement = null, string? Repository = null, bool Starred = false, string? Content = null, string? Mode = null,
    string[]? CollectionIds = null);
internal sealed record EditRequest(string? Title = null, string[]? Tags = null, string? Note = null, bool? Starred = null);
internal sealed record RetryRequest(string? Supplement = null, string? Repository = null);
internal sealed record Added(string Id, string Url, bool Duplicate, bool Restored = false, bool Enriched = false);
internal sealed record Preferences(bool AutoClone = true, bool Notifications = true, bool CaptureCovers = true,
    bool AutoAnalyze = true, string? Theme = null, bool ReadXThread = true, bool AutoLink = true,
    string Provider = "codex", ApiProfile? DeepSeek = null, ApiProfile? Compatible = null, bool ReadBiliPins = true);
internal sealed record AppSettings(bool? AutoStart, bool? AutoClone, bool? Notifications, bool? CaptureCovers, bool? AutoAnalyze, string? Theme = null, bool? ReadXThread = null, bool? AutoLink = null, bool? ReadBiliPins = null);
