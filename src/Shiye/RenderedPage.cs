using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shiye;

internal static class RenderedPage
{
    // Poll the same navigation. Never click a control, submit a form or change the editor selection.
    public const string Script = """
        (() => {
          const one = selector => document.querySelector(selector);
          if (!document.body || document.readyState === 'loading' ||
              one('#challenge-running, #challenge-form, #cf-challenge-running, #cf-error-details') ||
              [...document.querySelectorAll('input[type=password]')].some(e => e.getClientRects().length)) return null;

          if (/^(www\.)?shadertoy\.com$/i.test(location.hostname) && /^\/view\/\w{6}\/?$/.test(location.pathname)) {
            const text = selector => one(selector)?.textContent.trim() || '';
            const tabs = [...document.querySelectorAll('#passManager [id^=tab]')].filter(e => /^tab\d+$/.test(e.id));
            if (!tabs.length) return null;
            // Both generations of CodeMirror virtualize long files. Read the editor document,
            // not just the currently visible lines. Other passes may already have documents too.
            const toy = typeof gShaderToy !== 'undefined' ? gShaderToy : null;
            const content = one('.cm-content');
            const view = content?.cmTile?.root?.view ?? content?.cmView?.view;
            const active = one('.CodeMirror')?.CodeMirror?.getValue?.() ??
                view?.state?.doc?.toString() ??
                (content && !content.querySelector('.cm-gap') ? content.innerText : '');
            const passes = tabs.map(tab => {
              const index = Number(tab.id.slice(3)), name = tab.textContent.trim();
              const selected = tabs.length === 1 || (Number.isInteger(toy?.mActiveDoc)
                  ? index === toy.mActiveDoc : name === 'Image');
              const code = toy?.mDocs?.[index]?.getValue?.() || toy?.mEffect?.mPasses?.[index]?.mSource ||
                  (selected ? active : '');
              return {name, code: typeof code === 'string' ? code : ''};
            });
            if (!passes.some(p => p.code.trim())) return null;
            return {
              title: text('#sTitle') || document.title,
              author: text('#sAuthor a, #sUserName a, #sPlayer a[href^="/user/"]') || text('a[href^="/user/"]'),
              description: text('#sDescription'), cover: one('meta[property="og:image"]')?.content,
              passes
            };
          }

          // Keep article metadata, links and structured data. Discard scripts and large unrelated
          // markup before sending the snapshot across the browser boundary.
          if (!document.body.innerText.trim() || one('main[aria-busy=true], article[aria-busy=true]')) return null;
          const copy = document.documentElement.cloneNode(true);
          copy.querySelectorAll('script:not([type="application/ld+json"]),style,noscript,svg,canvas,iframe,template,form,dialog,[hidden]')
              .forEach(e => e.remove());
          const html = copy.outerHTML;
          return html.length <= 5242880 ? {html} : null;
        })()
        """;

    sealed record Pass(string? Name, string? Code);
    sealed record Snapshot(string? Html, string? Title, string? Author, string? Description, string? Cover, Pass?[]? Passes);

    static readonly Regex BlockedTitle = new(
        @"^(?:40[134]|429|5\d\d|forbidden|bad request|request blocked|security check|sign[ -]?in|log[ -]?in|captcha|loading|just a moment|请稍候|加载中|验证|登录|请登录|访问受限|拒绝访问)(?:\b|\s|[-–—|:：])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex BlockedBody = new(
        @"verify (?:that )?you(?: are|'re) (?:a )?human|checking your browser|enable javascript and cookies|you have been blocked|(?:sign|log) in to (?:continue|view)|请先登录|登录后(?:查看|继续)|完成(?:安全)?验证|正在验证您是否是真人",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static WebFile? Parse(Uri address, string json) => Parse(address, json, out _, out _);

    public static WebFile? Parse(Uri address, string json, out string? body, out bool complete)
    {
        body = null;
        complete = false;
        if (json.Length > 12 * 1024 * 1024) return null;
        Snapshot? snapshot;
        try { snapshot = JsonSerializer.Deserialize<Snapshot>(json, Json.Options); }
        catch (JsonException) { return null; }
        if (snapshot == null) return null;

        bool shader = address.IdnHost is "shadertoy.com" or "www.shadertoy.com" &&
            Regex.IsMatch(address.AbsolutePath, @"^/view/[a-zA-Z0-9_]{6}/?$");
        var html = shader ? ShaderHtml(snapshot) : snapshot.Html;
        if (string.IsNullOrWhiteSpace(html) || Encoding.UTF8.GetByteCount(html) > 5 * 1024 * 1024) return null;
        var file = new WebFile(address, Encoding.UTF8.GetBytes(html), "text/html", "utf-8");
        var page = Extract.Parse(file);
        if (page.Warning != null || page.Body.Length < 40 || BlockedTitle.IsMatch(page.Title) ||
            page.Body.Length < 1800 && BlockedBody.IsMatch(page.Body)) return null;
        body = page.Body;
        complete = !shader || snapshot.Passes!.All(p => !string.IsNullOrWhiteSpace(p?.Code));
        return file;
    }

    static string? ShaderHtml(Snapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Title) || snapshot.Passes is not { Length: > 0 and <= 10 } passes ||
            !passes.Any(p => !string.IsNullOrWhiteSpace(p?.Code))) return null;
        var body = new StringBuilder();
        foreach (var pass in passes)
        {
            if (pass == null) continue;
            if (body.Length > 0) body.Append("\n\n");
            body.Append("GLSL · ").Append(Text.Line(pass.Name, 80)).Append('\n')
                .Append(string.IsNullOrWhiteSpace(pass.Code) ? "未读取到此通道的源码。" : pass.Code);
        }
        // Extract's articleBody path preserves indentation and blank lines. Use the default JSON
        // encoder here, not Json.Encode, so literal </script> in GLSL comments stays inert.
        var data = JsonSerializer.Serialize(new { articleBody = body.ToString() });
        if (data.Length > 350000) return null;
        return $"""
            <html><head><title>{WebUtility.HtmlEncode(snapshot.Title)}</title>
            <meta name="author" content="{WebUtility.HtmlEncode(snapshot.Author)}">
            <meta name="description" content="{WebUtility.HtmlEncode(snapshot.Description)}">
            <meta property="og:image" content="{WebUtility.HtmlEncode(snapshot.Cover)}">
            <script type="application/ld+json">{data}</script></head><body></body></html>
            """;
    }
}
