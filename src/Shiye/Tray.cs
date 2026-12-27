namespace Shiye;

internal sealed class Tray : ApplicationContext
{
    readonly Library library;
    readonly Collector collector;
    readonly Desktop desktop;
    readonly NotifyIcon icon;
    readonly Icon logo;
    readonly int port;
    readonly Control dispatch = new();
    readonly PaperMenu menu;
    readonly System.Windows.Forms.Timer activation = new() { Interval = 200 };
    readonly EventWaitHandle showSignal, quitSignal, clipSignal, addSignal;
    MainWindow? window;
    string balloonRoute = "";
    bool closing;

    public Tray(Library db, Collector worker, Desktop desktop, int port, string command, bool isTest)
    {
        this.port = port;
        this.desktop = desktop;
        library = db;
        collector = worker;
        dispatch.CreateControl();
        showSignal = new(false, EventResetMode.AutoReset, Program.Signal(port, "show"));
        quitSignal = new(false, EventResetMode.AutoReset, Program.Signal(port, "quit"));
        clipSignal = new(false, EventResetMode.AutoReset, Program.Signal(port, "clip"));
        addSignal = new(false, EventResetMode.AutoReset, Program.Signal(port, "add"));
        logo = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        menu = new PaperMenu(()=>PaperPalette.Resolve(db.Settings.Theme));
        void Add(string label,MenuSymbol glyph,Action action,Func<bool>? state=null)
            =>menu.AddAction(label,glyph,()=>Guard(action),state);
        Add("打开拾页",MenuSymbol.Book,()=>Reveal(""));
        menu.Rule();
        Add("收藏剪贴板内容",MenuSymbol.Clipboard,CollectClipboard);
        Add("添加收藏…",MenuSymbol.Add,()=>Reveal("#add"));
        Add("打开收藏目录",MenuSymbol.Folder,()=>desktop.Open(null,null));
        menu.Rule();
        var auto=menu.AddAction("开机自启动",MenuSymbol.Power,()=>Guard(()=>desktop.Startup.Active=!desktop.Startup.Active),
            ()=>desktop.Startup.Active);
        auto.Enabled=desktop.Startup.Available;
        Add("完成通知",MenuSymbol.Bell,()=>db.SetSettings(db.Settings with { Notifications = !db.Settings.Notifications }),
            ()=>db.Settings.Notifications);
        menu.Rule();
        Add("退出拾页",MenuSymbol.Exit,ExitThread);
        menu.RefreshPalette();
        icon = new NotifyIcon
        {
            Icon = logo, ContextMenuStrip = menu,
            Text = isTest ? "拾页 · 测试库" : "拾页 · 个人收藏库",
            Visible = true
        };
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Guard(() => Reveal("")); };
        icon.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) Guard(() => Reveal("")); };
        icon.BalloonTipClicked += (_, _) => Guard(() => Reveal(balloonRoute));
        desktop.WindowRequested += OnWindow;
        collector.Completed += OnCompleted;
        activation.Tick += (_, _) =>
        {
            if (quitSignal.WaitOne(0)) { ExitThread(); return; }
            if (showSignal.WaitOne(0)) Guard(() => Reveal(""));
            if (clipSignal.WaitOne(0)) Guard(CollectClipboard);
            if (addSignal.WaitOne(0)) Guard(() => Reveal("#add"));
        };
        activation.Start();
        if (command == "clip") Post(CollectClipboard);
        else if (command != "background") Post(() => Reveal(command == "add" ? "#add" : ""));
    }

    void Guard(Action action)
    {
        if (closing) return;
        try { action(); }
        catch (Exception ex)
        {
            library.Paths.Warn("tray", ex);
            Balloon("拾页", ex is InputException ? ex.Message : "暂时无法完成该操作，请打开收藏库检查。", "");
        }
    }

    void Post(Action action)
    {
        if (closing || dispatch.IsDisposed) return;
        try { dispatch.BeginInvoke(() => Guard(action)); }
        catch (InvalidOperationException) { }
    }

    void OnWindow(string route) => Post(() => Reveal(route));
    void Reveal(string route)
    {
        if (window == null || window.IsDisposed)
        {
            window = new MainWindow(library.Paths, port, route, logo, PaperPalette.Resolve(library.Settings.Theme));
            window.FormClosed += (_, _) => window = null;
        }
        window.Reveal(route);
    }

    void CollectClipboard()
    {
        var content = Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(content)) { Balloon("未找到内容", "复制一段文字或链接后再试。", "#add"); return; }
        var request = new AddRequest(Content:content);
        if (Intake.Parse(request).Length > 10) { Reveal("#add"); Balloon("请确认批量收藏", "剪贴板包含超过 10 条收藏，请粘贴后确认。", "#add"); return; }
        var results = collector.Add(request);
        int count = results.Count(i => !i.Duplicate);
        Balloon(results.Any(i=>i.Enriched) ? "已补充原文" : count == 0 ? "已在收藏库中" : "已加入收藏库",
            results.Length == 1 ? library.Get(results[0].Id).Host : $"新增 {count} 条，已有 {results.Length - count} 条。",
            results.Length == 1 ? "#item/" + results[0].Id : "");
    }

    void OnCompleted(Entry e) => Post(() =>
    {
        if (!library.Settings.Notifications || window is { ContainsFocus: true }) return;
        string title = e.Status switch
        {
            Stage.Ready => "分析完成",
            Stage.Saved => "已保存到本地",
            Stage.Attention => "部分资料需要确认",
            _ => "分析未完成，可重试"
        };
        Balloon(title, e.Title, "#item/" + e.Id);
    });

    void Balloon(string title, string message, string route)
    {
        balloonRoute = route;
        icon.ShowBalloonTip(3800, "拾页 · " + title, message.Clip(110), ToolTipIcon.Info);
    }

    protected override void ExitThreadCore()
    {
        if (closing) return;
        closing = true;
        activation.Stop();
        icon.Visible = false;
        window?.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            desktop.WindowRequested -= OnWindow;
            collector.Completed -= OnCompleted;
            icon.Visible = false;
            icon.Dispose();
            logo.Dispose();
            window?.Dispose();
            menu.Dispose();
            dispatch.Dispose();
            activation.Dispose();
            showSignal.Dispose();
            quitSignal.Dispose();
            clipSignal.Dispose();
            addSignal.Dispose();
        }
        base.Dispose(disposing);
    }
}
