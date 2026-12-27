using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Shiye;

internal static class Api
{
    public const int DefaultPort = 17361;
    public static string Address(int port) => $"http://127.0.0.1:{port}";

    public static WebApplication Build(int port, Library db, Collector worker, Desktop desktop)
    {
        var root = AppContext.BaseDirectory;
        var web = Path.Combine(root, "wwwroot");
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = root, WebRootPath = Directory.Exists(web) ? web : null, Args = []
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, port);
            server.AddServerHeader = false;
            server.Limits.MaxRequestBodySize = 1500000;
        });
        builder.Services.ConfigureHttpJsonOptions(opt => opt.SerializerOptions.Encoder = Json.Options.Encoder);
        var app = builder.Build();
        var address = Address(port);
        app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            var res = ctx.Response;
            var headers = res.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Frame-Options"] = "DENY";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            headers["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; object-src 'none'; frame-ancestors 'none'; connect-src 'self'; base-uri 'none'; form-action 'none'; style-src 'self' 'unsafe-inline'";
            headers.CacheControl = req.Path.StartsWithSegments("/assets") ? "private, max-age=31536000, immutable" : "no-store";
            if (req.Host.Value != $"127.0.0.1:{port}" || ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
            {
                res.StatusCode = 403;
                return;
            }
            if (req.Path.StartsWithSegments("/api"))
            {
                var origin = req.Headers.Origin.ToString();
                bool image = req.Method == "GET" && (req.Path.Value!.EndsWith("/cover", StringComparison.Ordinal)
                    || System.Text.RegularExpressions.Regex.IsMatch(req.Path.Value, @"^/api/items/[a-f0-9]{12}/photos/[0-9]+$"))
                    && req.Headers["Sec-Fetch-Site"] == "same-origin";
                if ((origin.Length > 0 && origin != address) || req.Headers["Sec-Fetch-Site"] is var site && (site == "cross-site" || site == "same-site")
                    || (!image && req.Headers["X-Shiye"] != "1"))
                {
                    res.StatusCode = 403;
                    return;
                }
            }
            try { await next(ctx); }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
            catch (Exception err) when (!res.HasStarted)
            {
                bool invalid = err is InputException or BadHttpRequestException or System.Text.Json.JsonException;
                if (!invalid) db.Paths.Warn("HTTP", err);
                res.StatusCode = invalid ? 400 : 500;
                await res.WriteAsJsonAsync(new { error = err is InputException ? err.Message :
                    invalid ? "请检查提交的内容。" : "操作未完成，请检查本地目录权限或稍后重试。" });
            }
        });
        if (Directory.Exists(web))
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }
        var version=typeof(Program).Assembly.GetName().Version!.ToString(3);
        app.MapGet("/api/ping", () => new { product = "shiye", version, revision = db.Revision });
        app.MapGet("/api/library", () => db.Snapshot());
        app.MapGet("/api/collections", () => db.Collections());
        app.MapPost("/api/collections", (CollectionRequest data) => db.CreateCollection(data.Name,data.Reuse));
        app.MapPatch("/api/collections/{id}", (string id,CollectionRequest data) => db.RenameCollection(id,data.Name));
        app.MapDelete("/api/collections/{id}", (string id) =>
        {
            db.DeleteCollection(id);
            return new { ok=true };
        });
        app.MapPost("/api/collections/members", (MembershipChange data) => new { changed=db.ChangeMembership(data) });
        app.MapGet("/api/search", (string? q) => db.Search(q));
        app.MapGet("/api/usage", (string? period) => db.Usage(period));
        app.MapPost("/api/preview", (PreviewRequest data) => Intake.Preview(data));
        app.MapGet("/api/items/{id}", (string id) => db.Detail(id));
        app.MapPost("/api/items/{id}/references/{other}", (string id,string other,bool hidden) =>
        {
            db.HideReference(id,other,hidden);
            return new { ok = true };
        });
        app.MapPost("/api/items", (AddRequest body) => new { items = worker.Add(body) });
        app.MapPatch("/api/items/{id}", (string id, EditRequest body) => db.Edit(id, body).Card());
        app.MapPost("/api/items/{id}/retry", (string id, RetryRequest body) => worker.Retry(id, body).Card());
        app.MapPost("/api/items/{id}/trash", (string id) => { worker.Trash(id, true); return new { ok = true }; });
        app.MapPost("/api/items/{id}/restore", (string id) => { worker.Trash(id, false); return new { ok = true }; });
        app.MapPost("/api/items/{id}/stop", (string id) => { worker.Stop(id); return new { ok = true }; });
        IResult Picture(string id, int? index)
        {
            var e = db.Find(id);
            if (e == null || index is < 0 || index >= e.Photos.Length) return Results.NotFound();
            string? name = index is int n ? e.Photos[n].File : e.Cover;
            if (name == null || (!Social.PhotoFile(name) && (index != null || name is not ("封面.png" or "封面.jpg" or "封面.webp"))))
                return Results.NotFound();
            string path = Path.Combine(db.Paths.Folder(e.Folder), name);
            StorePaths.NoReparse(path);
            if (!File.Exists(path)) return Results.NotFound();
            return Results.File(path, name.EndsWith(".png") ? "image/png" : name.EndsWith(".webp") ? "image/webp" : "image/jpeg");
        }
        app.MapGet("/api/items/{id}/cover", (string id) => Picture(id, null));
        app.MapGet("/api/items/{id}/photos/{index:int}", (string id,int index) => Picture(id, index));
        app.MapPost("/api/open", (string? id, string? target, int? index) =>
        {
            desktop.Open(id, target, index ?? 0);
            return new { ok = true };
        });
        app.MapPost("/api/show", (string? id) =>
        {
            desktop.Show(string.IsNullOrEmpty(id) ? "" : "#item/" + db.Get(id).Id);
            return new { ok = true };
        });
        app.MapPost("/api/export", () => new { folder = desktop.Export() });
        app.MapPost("/api/clipper", () =>
        {
            Desktop.Shell(address + "/clipper.html");
            return new { ok = true };
        });
        app.MapPost("/api/exports/open", () =>
        {
            string dir = Path.Combine(db.Paths.Root, "导出");
            StorePaths.NoReparse(dir);
            if (Directory.Exists(dir)) Desktop.Shell(dir);
            return new { ok = true };
        });

        object ReadSettings()
        {
            var prefs=db.Settings;
            return new {
                root = db.Paths.Root, autoStart = desktop.Startup.Active, canStart = desktop.Startup.Available,
                git = ProcessTools.Git != null, prefs.AutoClone, prefs.Notifications,
                prefs.CaptureCovers, autoAnalyze=prefs.Provider!="local" && prefs.AutoAnalyze,
                prefs.Theme, prefs.ReadXThread, prefs.ReadBiliPins, prefs.AutoLink, analysis=Providers.Describe(prefs), version
            };
        }

        app.MapGet("/api/settings", ReadSettings);
        app.MapPost("/api/analysis", (ProviderChange change) =>
        {
            db.UpdateSettings(prefs=>Providers.Configure(prefs,change));
            return ReadSettings();
        });
        app.MapPost("/api/analysis/forget", (ProviderChange change) =>
        {
            db.UpdateSettings(prefs=>Providers.Forget(prefs,change.Provider));
            return ReadSettings();
        });
        app.MapPost("/api/analysis/test", async (ProviderChange change,CancellationToken ct) =>
        {
            var candidate=Providers.Configure(db.Settings,change);
            if (candidate.Provider is not ("deepseek" or "compatible")) throw new InputException("请选择 API 服务。");
            try { await Providers.Client(candidate,meter:db.Meter(null)).Probe(ct); }
            catch (CaptureException ex) { throw new InputException(ex.Message); }
            return new { ok=true };
        });
        app.MapGet("/api/codex", async (bool? force, CancellationToken ct) =>
            new { status = await desktop.CheckCodex(force == true, ct) });
        app.MapPatch("/api/settings", (AppSettings change) =>
        {
            if (change.AutoStart.HasValue) desktop.Startup.Active = change.AutoStart.Value;
            db.UpdateSettings(prefs=>prefs with
            {
                AutoClone = change.AutoClone ?? prefs.AutoClone,
                AutoAnalyze = change.AutoAnalyze ?? prefs.AutoAnalyze,
                ReadXThread = change.ReadXThread ?? prefs.ReadXThread,
                ReadBiliPins = change.ReadBiliPins ?? prefs.ReadBiliPins,
                AutoLink = change.AutoLink ?? prefs.AutoLink,
                Notifications = change.Notifications ?? prefs.Notifications,
                CaptureCovers = change.CaptureCovers ?? prefs.CaptureCovers,
                Theme = change.Theme is "system" or "light" or "dark" ? change.Theme : prefs.Theme
            });
            return ReadSettings();
        });
        return app;
    }
}
