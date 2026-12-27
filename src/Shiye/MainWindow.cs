using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Runtime.InteropServices;

namespace Shiye;

internal sealed class MainWindow : Form
{
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int bytes);

    void SetCaption(bool dark)
    {
        int mode = dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref mode, sizeof(int));
    }
    readonly WebView2 browser;
    readonly string address;
    readonly string profile;
    readonly StorePaths paths;
    string requested;
    bool ready;

    public MainWindow(StorePaths paths, int port, string route, Icon icon, PaperPalette palette)
    {
        this.paths = paths;
        address = Api.Address(port);
        requested = route;
        profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shiye", "WebView-" + port);
        Text = "拾页  ·  个人收藏库";
        Icon = icon;
        BackColor = palette.Page;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        browser = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor, AllowExternalDrop = true };
        Controls.Add(browser);
        Shown += async (_, _) => await Initialize();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var area = Screen.FromHandle(Handle).WorkingArea;
        int Px(int logical) => (int)Math.Round(logical * DeviceDpi / 96.0);
        int width = Math.Min(Px(1260), area.Width - Px(60));
        int height = Math.Min(Px(914), area.Height - Px(58));
        MinimumSize = new Size(Math.Min(Px(660),width),Math.Min(Px(500),height));
        Bounds = new Rectangle(area.X+(area.Width-width)/2,area.Y+(area.Height-height)/2,width,height);
        SetCaption(BackColor.GetBrightness() < 0.5f);
    }

    async Task Initialize()
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, profile);
            if (IsDisposed) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (IsDisposed) return;
            var view = browser.CoreWebView2;
            view.Settings.AreDefaultContextMenusEnabled = false;
            view.Settings.IsStatusBarEnabled = false;
            view.Settings.AreBrowserAcceleratorKeysEnabled = true;
            view.Settings.IsPasswordAutosaveEnabled = false;
            view.Settings.IsGeneralAutofillEnabled = false;
            view.Settings.AreHostObjectsAllowed = false;
            view.WebMessageReceived += (_, args) =>
            {
                if (!args.Source.StartsWith(address+"/",StringComparison.Ordinal) || IsDisposed) return;
                if (args.WebMessageAsJson == "\"theme-dark\"") SetCaption(true);
                if (args.WebMessageAsJson == "\"theme-light\"") SetCaption(false);
            };
            view.PermissionRequested += (_, e) =>
            {
                var sameOrigin = e.Uri.StartsWith(address + "/", StringComparison.Ordinal);
                e.State = sameOrigin && e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.IsUserInitiated
                    ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            };
            view.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (e.IsUserInitiated) External(e.Uri);
            };
            view.NavigationStarting += (_, e) =>
            {
                if (e.Uri.StartsWith(address + "/", StringComparison.Ordinal)) return;
                e.Cancel = true;
                if (e.IsUserInitiated) External(e.Uri);
            };
            view.DownloadStarting += (_, e) => e.Cancel = true;
            view.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited && !IsDisposed)
                    browser.Reload();
            };
            ready = true;
            view.Navigate(address + "/" + requested);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            paths.Warn("WebView2", ex);
            try { Desktop.Shell(address + "/" + requested); }
            catch { MessageBox.Show("请用浏览器打开 " + address, "拾页"); }
            Close();
        }
    }

    void External(string url)
    {
        try { Desktop.Shell(Links.PublicUri(url).AbsoluteUri); }
        catch (Exception ex) { paths.Warn("external link", ex); }
    }

    public void Reveal(string route)
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (!Visible) Show();
        // A tray launch may inherit STARTUPINFO/SW_HIDE. Windows can then ignore
        // WinForms' first Show() even though Control.Visible is already true.
        if (!IsWindowVisible(Handle)) ShowWindow(Handle, 5 /* SW_SHOW */);
        if (route.Length > 0)
        {
            requested = route;
            if (ready) browser.CoreWebView2.Navigate(address + "/" + route);
        }
        BringToFront();
        Activate();
        browser.Focus();
    }
}
