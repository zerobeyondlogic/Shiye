using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Shiye;

internal sealed record WebFile(Uri Address, byte[] Bytes, string MediaType, string? Charset)
{
    public bool IsPdf => Bytes.AsSpan().StartsWith("%PDF-"u8);
    public string Decode()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var enc = Charset?.Trim(' ', '"', '\'');
        if (string.IsNullOrWhiteSpace(enc))
        {
            var header = Encoding.ASCII.GetString(Bytes, 0, Math.Min(Bytes.Length, 4096));
            enc = Regex.Match(header, @"charset\s*=\s*['""]?([A-Za-z0-9_-]+)", RegexOptions.IgnoreCase).Groups[1].Value;
        }
        try
        {
            var codec = enc?.ToLowerInvariant() switch
            {
                "gb2312" or "gbk" or "gb_2312-80" => Encoding.GetEncoding("gb18030"),
                "big5" => Encoding.GetEncoding("big5"),
                "windows-1252" or "iso-8859-1" => Encoding.GetEncoding("windows-1252"),
                "shift_jis" or "shift-jis" => Encoding.GetEncoding("shift_jis"),
                _ => Encoding.UTF8
            };
            return codec.GetString(Bytes).TrimStart('\uFEFF');
        }
        catch (ArgumentException) { return Encoding.UTF8.GetString(Bytes); }
    }
}

internal interface IPublicWeb
{
    Task<WebFile> Read(string url, bool image, CancellationToken ct);
    async Task<Uri> ExpandShortLink(string url,CancellationToken ct) => (await Read(url,false,ct)).Address;
}

internal sealed class PublicWeb : IPublicWeb, IDisposable
{
    readonly HttpClient http;
    public PublicWeb()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(9),
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            ConnectCallback = Connect
        };
        http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36 Shiye/1.0");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.7");
    }

    internal static async Task<IPAddress[]> ResolvePublic(string host, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        bool named = !IPAddress.TryParse(host, out _);
        if (addresses.Length == 0 || addresses.Any(a => !Links.PublicIp(a, named)))
            throw new CaptureException("目标解析到非公开地址，已跳过。");
        return addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
    }

    static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await ResolvePublic(context.DnsEndPoint.Host, ct);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Connect to the very same addresses we validated, including after redirects.
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    // t.co and b23.tv identify the original destination in their redirect. Do not download
    // arbitrary third-party attachments just to recover a repository link.
    public async Task<Uri> ExpandShortLink(string url, CancellationToken ct)
    {
        var address = Links.PublicUri(url);
        if (address.IdnHost is not ("t.co" or "b23.tv")) throw new InputException("无法识别的短链接。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd("Shiye/1.0");
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } loc)
            return Links.PublicUri(new Uri(address,loc).AbsoluteUri);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType=="text/html")
        {
            await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes=new byte[16384];
            var size=await stream.ReadAtLeastAsync(bytes,bytes.Length,false,timeout.Token);
            return ParseRedirect(Encoding.UTF8.GetString(bytes,0,size));
        }
        throw new CaptureException("短链接未返回有效跳转。");
    }

    internal static Uri ParseRedirect(string html)
    {
        using var doc=new AngleSharp.Html.Parser.HtmlParser(new(){IsScripting=false}).ParseDocument(html);
        foreach(var meta in doc.QuerySelectorAll("meta[http-equiv][content]"))
        {
            if(!"refresh".Equals(meta.GetAttribute("http-equiv"),StringComparison.OrdinalIgnoreCase))continue;
            var m=Regex.Match(meta.GetAttribute("content")??"", @"^\s*0\s*;\s*url\s*=\s*(.+)$",RegexOptions.IgnoreCase);
            if(m.Success)return Links.PublicUri(m.Groups[1].Value.Trim().Trim('\'','"'));
        }
        throw new CaptureException("未获取到公开跳转地址。");
    }

    internal static CaptureException StatusFailure(Uri address, bool image, HttpStatusCode status, string media) =>
        new($"网站返回 HTTP {(int)status}，未取得正文。")
        {
            ForbiddenPage = !image && status == HttpStatusCode.Forbidden &&
                media is "" or "text/html" or "application/xhtml+xml" or "text/plain" ? address : null
        };

    public async Task<WebFile> Read(string url, bool image, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(image ? 10 : 38));
        try
        {
            var address = Links.PublicUri(url);
            for (int i = 0; i <= 6; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.Accept.ParseAdd(image ? "image/png,image/jpeg,image/webp" :
                    "text/html,application/xhtml+xml,application/pdf,text/plain;q=0.9,*/*;q=0.5");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } loc)
                {
                    address = Links.PublicUri(new Uri(address, loc).AbsoluteUri);
                    continue;
                }
                if (i == 0 && !image && (int)response.StatusCode is 502 or 503 or 504)
                {
                    await Task.Delay(800, timeout.Token);
                    continue;
                }
                var type = response.Content.Headers.ContentType;
                string media = type?.MediaType?.ToLowerInvariant() ?? "";
                if (!response.IsSuccessStatusCode)
                    throw StatusFailure(address, image, response.StatusCode, media);
                if (image && !media.StartsWith("image/")) throw new CaptureException("没有可用的封面。");
                if (!image && (media.StartsWith("video/") || media.StartsWith("audio/") || media.StartsWith("image/")))
                    throw new CaptureException("这是媒体文件，请补充文字说明或原始介绍页。");
                bool pdf = media == "application/pdf" || address.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
                var limit = (image ? 5 : pdf || media == "application/octet-stream" ? 24 : 5) * 1024 * 1024;
                if (response.Content.Headers.ContentLength > limit)
                    throw new CaptureException($"文件超过 {limit / 1024 / 1024} MB，已跳过下载。");
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var output = new MemoryStream();
                byte[] buffer = ArrayPool<byte>.Shared.Rent(32768);
                try
                {
                    int n;
                    while ((n = await input.ReadAsync(buffer, timeout.Token)) > 0)
                    {
                        if (n + output.Length > limit) throw new CaptureException("页面内容过大，已停止下载。");
                        output.Write(buffer, 0, n);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
                var file = new WebFile(address, output.ToArray(), media, type?.CharSet);
                if (!image && !file.IsPdf && !(media.StartsWith("text/") || media is "" or "application/xhtml+xml"
                    or "application/json" or "application/xml" or "application/markdown"))
                    throw new CaptureException("暂不支持这个文件格式，请补充原文。");
                return file;
            }
            throw new CaptureException("页面重定向次数过多。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CaptureException("网页读取超时，可以稍后重试。"); }
        catch (HttpRequestException ex)
        { throw new CaptureException(ex.InnerException is CaptureException ce ? ce.Message : "无法连接网站，请检查网络或稍后重试。"); }
        catch (InputException) { throw new CaptureException("页面跳转到内网地址或含敏感参数的链接，已停止。"); }
    }

    public void Dispose() => http.Dispose();
}
