using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Shiye;

internal record RunResult(int Code, string Output, string Error);
internal sealed class DownloadLimitException : Exception;

internal static class ProcessTools
{
    static string? FromPath(string name)
    {
        foreach (string path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string dir = path.Trim(' ', '"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            string file = Path.Combine(dir, name);
            if (File.Exists(file)) return file;
        }
        return null;
    }

    public static string? Git => FromPath("git.exe") ??
        new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd", "git.exe") }
            .FirstOrDefault(File.Exists);

    static string? codexPath;
    public static string? Codex
    {
        get
        {
            if (File.Exists(codexPath)) return codexPath;
            var fromPath = FromPath("codex.exe");
            if (fromPath != null) return codexPath = fromPath;
            // The Store installation path changes on every update and isn't normally on Explorer's PATH.
            try
            {
                using var packages = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                var names = packages?.GetSubKeyNames()
                    .Where(n => n.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) && n.Contains("_x64__"))
                    .OrderByDescending(n => Version.TryParse(n.Split('_')[1], out var v) ? v : new Version()) ?? Enumerable.Empty<string>();
                foreach (var name in names)
                {
                    using var key = packages?.OpenSubKey(name);
                    string dir = key?.GetValue("PackageRootFolder") as string ??
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps", name);
                    var file = Path.Combine(dir, "app", "resources", "codex.exe");
                    if (File.Exists(file)) return codexPath = file;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
            var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@openai", "codex");
            foreach (var vendor in new[] { Path.Combine(npm, "vendor"), Path.Combine(npm, "node_modules", "@openai", "codex-win32-x64", "vendor") })
            {
                var file = Path.Combine(vendor, "x86_64-pc-windows-msvc", "codex", "codex.exe");
                if (File.Exists(file)) return codexPath = file;
            }
            try
            {
                var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                using var ps = new Process { StartInfo = new(shell)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    Arguments = "-NoProfile -NonInteractive -Command \"(Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1).InstallLocation\""
                } };
                ps.Start();
                if (!ps.WaitForExit(6500)) ps.Kill(true);
                else if (ps.ExitCode == 0)
                {
                    string folder = ps.StandardOutput.ReadToEnd().Trim();
                    if (Path.IsPathFullyQualified(folder))
                    {
                        var file = Path.Combine(folder, "app", "resources", "codex.exe");
                        if (File.Exists(file)) return codexPath = file;
                    }
                }
            }
            catch { }
            return null;
        }
    }

    public static async Task<RunResult> Run(string exe, IEnumerable<string> args, string dir, int timeoutSeconds,
        CancellationToken ct, string? stdin = null, bool git = false, Func<bool>? overLimit = null, int maxOutput = 1400000)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        foreach (var key in start.Environment.Keys.ToArray())
            if ((key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase) && key != "CODEX_HOME")
                || (git && key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase))) start.Environment.Remove(key);

        if (git)
        {
            start.Environment["GIT_TERMINAL_PROMPT"] = "0";
            start.Environment["GCM_INTERACTIVE"] = "never";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
            start.Environment["GIT_ALLOW_PROTOCOL"] = "https";
            start.Environment["GIT_LFS_SKIP_SMUDGE"] = "1";
            start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        }
        using var process = new Process { StartInfo = start };
        process.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var kill = timeout.Token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        async Task<string> Read(StreamReader input, int max)
        {
            var buffer = new char[8192];
            StringBuilder output = new();
            while (true)
            {
                int count = await input.ReadAsync(buffer, timeout.Token);
                if (count <= 0) break;
                output.Append(buffer, 0, Math.Min(count, max - output.Length));
            }
            return output.ToString();
        }
        try
        {
            var stdout = Read(process.StandardOutput, maxOutput);
            var stderr = Read(process.StandardError, 12000);
            try
            {
                if (!string.IsNullOrEmpty(stdin)) await process.StandardInput.WriteAsync(stdin.AsMemory(), timeout.Token);
                process.StandardInput.Close();
            }
            catch (IOException) { }
            var finished = process.WaitForExitAsync(timeout.Token);
            if (overLimit != null)
            {
                while (await Task.WhenAny(finished, Task.Delay(350, timeout.Token)) != finished)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    if (overLimit())
                    {
                        timeout.Cancel();
                        throw new DownloadLimitException();
                    }
                }
            }
            await finished;
            var result = new RunResult(process.ExitCode, await stdout, await stderr);
            timeout.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CaptureException("处理超时，请稍后重试。"); }
        finally
        {
            try
            {
                if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(CancellationToken.None); }
            }
            catch { }
        }
    }
}
