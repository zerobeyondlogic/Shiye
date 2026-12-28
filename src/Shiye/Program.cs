namespace Shiye;

internal static class Program
{
    internal static string Signal(int port, string name) => $@"Local\Shiye.Favorites.{port}.{name}";

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--read-pdf", var file]) return Attachments.ExtractPdf(file);
        if (args is ["--pdf-preview", var pdf, var output])
            return Task.Run(()=>Attachments.RenderFirstPage(pdf,output)).GetAwaiter().GetResult();
        string? Value(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        bool test = args.Contains("--test");
        var port = test && int.TryParse(Value("--port"), out var requested) ? requested : Api.DefaultPort;
        if (test && (port == Api.DefaultPort || string.IsNullOrEmpty(Value("--data")))) return 2;
        string root = test ? Path.GetFullPath(Value("--data")!) :
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "收藏库"));
        var paths = new StorePaths(root);
        string command = args.Contains("--quit") ? "quit" : args.Contains("--clip") ? "clip" :
            args.Contains("--background") ? "background" : args.Contains("--add") ? "add" : "show";
        using var instance = new Mutex(true, Signal(port, "mutex"), out var first);
        if (!first)
        {
            if (command == "background") return 0;
            for (int i = 0; i < 60; i++)
            {
                if (EventWaitHandle.TryOpenExisting(Signal(port, command), out var signal))
                {
                    using (signal) signal.Set();
                    return 0;
                }
                Thread.Sleep(100);
            }
            return 3;
        }
        if (command == "quit") return 0;
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, eventArgs) => paths.Warn("UI", eventArgs.Exception);
        try
        {
            using var library = new Library(paths,()=>new(Provider: ProcessTools.Codex==null ? "local" : "codex"));
            using var web = new PublicWeb();
            var collector = new Collector(library, web, new GitStore(paths),
                (prefs,id)=>Providers.ForJob(paths,prefs,library.Meter(id)), new BackgroundBrowser());
            var desktop = new Desktop(library, new Startup(!test));
            var app = Api.Build(port, library, collector, desktop);
            app.StartAsync().GetAwaiter().GetResult();
            try
            {
                using var tray = new Tray(library, collector, desktop, port, command, test);
                collector.Start();
                Application.Run(tray);
            }
            finally
            {
                Task.Run(async () =>
                {
                    await app.StopAsync();
                    await collector.DisposeAsync();
                    await app.DisposeAsync();
                }).GetAwaiter().GetResult();
            }
            return 0;
        }
        catch (Exception ex)
        {
            paths.Warn("start", ex);
            if (command != "background")
                MessageBox.Show($"无法启动拾页。请检查收藏目录和本地端口 {port}。\n{ex.Message}", "拾页",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        finally { instance.ReleaseMutex(); }
    }
}
