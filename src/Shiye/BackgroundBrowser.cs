using Microsoft.Web.WebView2.Core;
using System.Net;
using System.Net.Sockets;

namespace Shiye;

// A separate, message-only WebView. Never navigate the library UI or the user's browser.
internal sealed class BackgroundBrowser : IPageRenderer
{
    static readonly IntPtr MessageOnly = new(-3); // HWND_MESSAGE cannot be shown.

    public async Task<WebFile?> Render(Uri address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(22));
        var token = limit.Token;
        address = Links.PublicUri(address.AbsoluteUri);
        token.ThrowIfCancellationRequested();
        var ip = (await PublicWeb.ResolvePublic(address.IdnHost, token))[0];
        string arguments = BrowserArguments(address, ip);
        var result = new TaskCompletionSource<WebFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var pump = new WindowsFormsSynchronizationContext();
                pump.Post(async _ =>
                {
                    try { result.TrySetResult(await Load(address, arguments, token)); }
                    catch (OperationCanceledException) { result.TrySetCanceled(token); }
                    catch (Exception ex) { result.TrySetException(ex); }
                    finally { Application.ExitThread(); }
                }, null);
                Application.Run();
            }
            catch (Exception ex) { result.TrySetException(ex); }
        }) { IsBackground = true, Name = "Shiye.WebCapture" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await result.Task.WaitAsync(token);
    }

    internal static string BrowserArguments(Uri address, IPAddress ip)
    {
        // Match PublicWeb's DNS check at connection time too. Only the validated host
        // can resolve. Never put a URL, port, query or arbitrary text on the command line.
        string host = address.IdnHost;
        if (address.HostNameType != UriHostNameType.Dns ||
            host.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')) ||
            !Links.PublicIp(ip, true)) throw new CaptureException("不支持此网页地址。");
        string target = ip.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        return $"--host-resolver-rules=\"MAP {host} {target}, MAP * ~NOTFOUND\" " +
            "--no-proxy-server --disable-quic --disable-background-networking --disable-notifications " +
            "--force-webrtc-ip-handling-policy=disable_non_proxied_udp --mute-audio";
    }

    internal static bool SameOrigin(Uri address, string url)
    {
        try
        {
            var other = Links.PublicUri(url);
            return other.Scheme == address.Scheme && other.IdnHost == address.IdnHost && Social.ForModel(url) == url;
        }
        catch (InputException) { return false; }
    }

    static async Task<WebFile?> Load(Uri address, string arguments, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var folder = Directory.CreateTempSubdirectory("Shiye-Web-");
        CoreWebView2Controller? controller = null;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var options = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = arguments };
            var env = await CoreWebView2Environment.CreateAsync(null, folder.FullName, options);
            ct.ThrowIfCancellationRequested();
            env.BrowserProcessExited += (_, _) => exited.TrySetResult();
            var profile = env.CreateCoreWebView2ControllerOptions();
            profile.IsInPrivateModeEnabled = true;
            controller = await env.CreateCoreWebView2ControllerAsync(MessageOnly, profile);
            // HWND_MESSAGE has no desktop surface. Keep rendering active for pages with deferred content.
            controller.IsVisible = true;
            controller.Bounds = new Rectangle(0, 0, 1280, 800);
            ct.ThrowIfCancellationRequested();
            var view = controller.CoreWebView2;
            Protect(view, env, address);
            var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong? navigation = null;
            view.NavigationStarting += (_, e) =>
            {
                navigation ??= e.NavigationId;
                if (navigation != e.NavigationId || !SameOrigin(address, e.Uri))
                {
                    e.Cancel = true;
                    loaded.TrySetResult(false);
                }
            };
            view.NavigationCompleted += (_, e) =>
            {
                if (navigation != e.NavigationId) return;
                if (e.HttpStatusCode is 401 or 403) loaded.TrySetException(new BrowserAccessDenied());
                else loaded.TrySetResult(e.IsSuccess && e.HttpStatusCode is >= 200 and < 300);
            };
            view.ProcessFailed += (_, _) => loaded.TrySetResult(false);
            await view.AddScriptToExecuteOnDocumentCreatedAsync(
                "Object.defineProperty(window,'print',{value:()=>{}});").WaitAsync(ct);
            view.Navigate(address.AbsoluteUri);
            if (!await loaded.Task.WaitAsync(ct)) return null;

            // A single navigation. Give client-side content a chance to arrive without reloading.
            string? previousBody = null;
            WebFile? last = null;
            for (int n = 0; n < 10; n++)
            {
                await Task.Delay(500, ct);
                var source = view.Source;
                if (!SameOrigin(address, source)) return null;
                var json = await view.ExecuteScriptAsync(RenderedPage.Script).WaitAsync(ct);
                if (source != view.Source) return null;
                // Do not persist query parameters added by a page during navigation.
                last = RenderedPage.Parse(address, json, out var body, out var complete);
                if (complete && body == previousBody) return last;
                previousBody = body;
            }
            return last;
        }
        finally
        {
            try { controller?.Close(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            if (controller != null) await Task.WhenAny(exited.Task, Task.Delay(2000));
            for (int i = 0; i < 5; i++)
            {
                try { folder.Delete(true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(200); }
            }
        }
    }

    internal static bool AllowRequest(Uri address, string url, string method, CoreWebView2WebResourceContext kind)
    {
        if (!SameOrigin(address, url) || kind is CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.Websocket
            or CoreWebView2WebResourceContext.Ping or CoreWebView2WebResourceContext.EventSource) return false;
        if (method is "GET" or "HEAD") return true;
        // Shadertoy loads a public work's pass data via POST. Do not allow arbitrary page writes.
        return method == "POST" && kind is CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.XmlHttpRequest &&
            address.Scheme == "https" && address.IdnHost is "www.shadertoy.com" or "shadertoy.com" &&
            address.AbsolutePath.StartsWith("/view/", StringComparison.Ordinal) && new Uri(url).AbsolutePath == "/shadertoy";
    }

    static void Protect(CoreWebView2 view, CoreWebView2Environment env, Uri address)
    {
        view.IsMuted = true;
        var settings = view.Settings;
        settings.IsWebMessageEnabled = settings.AreHostObjectsAllowed = settings.AreDevToolsEnabled = false;
        settings.IsGeneralAutofillEnabled = settings.IsPasswordAutosaveEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = settings.IsBuiltInErrorPageEnabled = false;
        view.NewWindowRequested += (_, e) => e.Handled = true;
        view.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        view.FrameNavigationStarting += (_, e) => e.Cancel = true;
        view.DownloadStarting += (_, e) => { e.Handled = true; e.Cancel = true; };
        view.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        view.ClientCertificateRequested += (_, e) => { e.Handled = true; e.Cancel = true; };
        view.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        view.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        view.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        int remaining = 160;
        view.WebResourceRequested += (_, e) =>
        {
            var req = e.Request;
            if (--remaining >= 0 && AllowRequest(address, req.Uri, req.Method, e.ResourceContext)) return;
            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "Cache-Control: no-store");
        };
    }
}
