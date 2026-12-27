using System.Text;
using System.Text.Json;

namespace Shiye;

internal sealed class Codex(StorePaths paths,UsageSink? meter=null) : IJsonModel
{
    public string Label => "Codex";
    public bool SupportsSearch => true;
    public bool SupportsImages => true;

    public async Task<string> Complete(string prompt, string format, CancellationToken ct, ModelTask task,
        (PostPhoto Photo,byte[] Bytes)[]? photos=null)
    {
        var run=await Run(prompt,format,ct,task,photos);
        if(meter!=null)foreach(var count in TokenCount.FromCodex(run.Output))meter(Label,task,count);
        return ReadResult(run);
    }

    public static string[] Options => [
        "exec", "--skip-git-repo-check", "--ignore-user-config", "--ephemeral", "--no-read-memories",
        "--no-subagents", "--web-search", "disabled", "--disable", "shell_tool", "--disable", "apps",
        "--disable", "plugins", "--disable", "hooks", "--disable", "computer_use", "--disable", "js_repl",
        "--disable", "browser_use", "--disable", "image_generation", "--disable", "unified_exec",
        "--disable", "view_image", "--disable", "shell_snapshot", "--disable", "multi_agent_v2",
        "-s", "read-only", "-c", "approval_policy=\"never\"", "--effort", "medium", "--color", "never", "--json"
    ];

    async Task<RunResult> Run(string prompt,string format,CancellationToken ct,ModelTask task,
        (PostPhoto Photo,byte[] Bytes)[]? photos=null)
    {
        bool search=task==ModelTask.Discussion,quick=task!=ModelTask.Report;
        var exe = ProcessTools.Codex ?? throw new CaptureException("未找到 Codex CLI。请在设置中选择 DeepSeek、兼容 API 或仅保存。");
        var folder = Path.Combine(paths.Work, "codex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string schema = Path.Combine(folder, "schema.json");
        var files = new List<string>();
        try
        {
            await File.WriteAllTextAsync(schema,format,ct);
            foreach (var (photo,bytes) in photos ?? [])
            {
                var file = Path.Combine(folder,"photo-"+(files.Count+1)+Path.GetExtension(photo.File));
                files.Add(file);
                await File.WriteAllBytesAsync(file,bytes,ct);
            }
            var flags=Options;
            if(search)flags[Array.IndexOf(flags,"--web-search")+1]="live";
            if(search||quick)flags[Array.IndexOf(flags,"--effort")+1]="low";
            ct.ThrowIfCancellationRequested();
            try
            {
                return await ProcessTools.Run(exe, [.. flags, .. files.SelectMany(file=>new[]{"--image",file}), "-C", folder, "--output-schema", schema, "-"],
                    folder, search?135:quick?100:420, ct, prompt);
            }
            catch (Exception ex) when(ex is CaptureException or OperationCanceledException)
            {
                // No completed JSONL is available after the CLI is stopped or times out.
                meter?.Invoke(Label,task,TokenCount.Unknown);
                throw;
            }
        }
        finally
        {
            try { foreach (var file in files) File.Delete(file); File.Delete(schema); Directory.Delete(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { paths.Warn("codex cleanup",ex); }
        }
    }

    internal static string ReadResult(RunResult run)
    {
        string? result = null;
        var error = new StringBuilder(run.Error);
        foreach (var line in run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var ev = JsonDocument.Parse(line);
                var root = ev.RootElement;
                if (!root.TryGetProperty("type", out var type)) continue;
                switch (type.GetString())
                {
                    case "item.completed":
                        if (root.TryGetProperty("item", out var item) && item.GetProperty("type").GetString() == "agent_message"
                            && item.TryGetProperty("text", out var text)) result = text.GetString();
                        break;
                    case "turn.failed":
                    case "error": error.AppendLine(line); break;
                }
            }
            catch (JsonException) { }
        }
        if (run.Code != 0 || result == null)
        {
            string log = error.ToString().ToLowerInvariant();
            if (log.Contains("usage_limit") || log.Contains("usage limit") || log.Contains("quota") || log.Contains("429"))
                throw new CaptureException("Codex 当前用量受限。原文和源码已保留，额度恢复后可重试。");
            if (log.Contains("401") || log.Contains("not logged") || log.Contains("authentication") || log.Contains("login required"))
                throw new CaptureException("Codex 尚未登录或授权已失效，请登录后重试。");
            if (log.Contains("unexpected argument") || log.Contains("unknown feature") || log.Contains("invalid value"))
                throw new CaptureException("当前 Codex CLI 不兼容，请更新 Codex 后重试。");
            throw new CaptureException("Codex 未成功返回分析报告，请检查网络和登录状态后重试。");
        }
        return result;
    }
}
