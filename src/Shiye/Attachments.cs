using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Shiye;

internal sealed record PdfText(string Title, string Body, string? Author, int Pages, int Read);

internal static class Attachments
{
    public static async Task<int> RenderFirstPage(string file, string output)
    {
        // Keep the native reader in a short-lived worker too. No external rendering service.
        if (Path.GetFileName(file) != "原文.pdf" || Path.GetDirectoryName(file) != Path.GetDirectoryName(output) ||
            !output.EndsWith(".preview.part", StringComparison.Ordinal)) return 2;
        try
        {
            var input=await Windows.Storage.StorageFile.GetFileFromPathAsync(file);
            var pdf=await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(input);
            if(pdf.PageCount==0) return 1;
            using var page=pdf.GetPage(0);
            using var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var scale=1600 / Math.Max(page.Size.Width,page.Size.Height);
            if(!double.IsFinite(scale) || scale<=0) return 1;
            var options=new Windows.Data.Pdf.PdfPageRenderOptions
            {
                DestinationWidth=(uint)Math.Max(1,page.Size.Width*scale),
                DestinationHeight=(uint)Math.Max(1,page.Size.Height*scale)
            };
            await page.RenderToStreamAsync(stream,options);
            if (stream.Size is 0 or > 12000000) return 1;
            using var reader=new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
            var length=await reader.LoadAsync((uint)stream.Size);
            var image=new byte[length];
            reader.ReadBytes(image);
            if (image.Length < 5 || image[0] != 137 || !image.AsSpan(1).StartsWith("PNG"u8)) return 1;
            await using var dest=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await dest.WriteAsync(image);
            return 0;
        }
        catch { return 1; }
    }

    public static async Task<string?> PdfCover(string folder,CancellationToken ct)
    {
        var file=Path.Combine(folder,"原文.pdf");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".preview.part");
        try
        {
            StorePaths.NoReparse(file);
            var r=await ProcessTools.Run(Environment.ProcessPath!,["--pdf-preview",file,temp],folder,22,ct);
            if(r.Code!=0||!File.Exists(temp))return null;
            File.Move(temp,Path.Combine(folder,"封面.png"),true);
            return "封面.png";
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return null;}
        finally{if(File.Exists(temp)) File.Delete(temp);}
    }

    public static int ExtractPdf(string file)
    {
        try
        {
            using var pdf = PdfDocument.Open(file);
            var b = new StringBuilder();
            int page = 0;
            for (; page < Math.Min(24, pdf.NumberOfPages) && b.Length < 120000; page++)
            {
                var text = ContentOrderTextExtractor.GetText(pdf.GetPage(page + 1)).Trim();
                if (text.Length > 0) b.AppendLine($"\n[第 {page + 1} 页]\n{text.Clip(26000)}");
            }
            var data = new PdfText(Text.Line(pdf.Information.Title), b.ToString().Trim().Clip(120000),
                Text.Line(pdf.Information.Author, 80), pdf.NumberOfPages, page);
            using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(Json.Encode(data));
            return 0;
        }
        catch { return 1; }
    }

    public static async Task<Page> Pdf(WebFile file, string folder, CancellationToken ct)
    {
        var target = Path.Combine(folder, "原文.pdf");
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        try
        {
            await File.WriteAllBytesAsync(temp, file.Bytes, ct);
            File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        var result = await ProcessTools.Run(Environment.ProcessPath!, ["--read-pdf", target], folder, 40, ct);
        if (result.Code != 0 || string.IsNullOrWhiteSpace(result.Output))
            throw new CaptureException("PDF 已保存，无法提取文字。可补充原文后重试。");
        var data = Json.Decode<PdfText>(result.Output);
        string title = data.Title.Length == 0 ? Uri.UnescapeDataString(file.Address.Segments.Last()) : data.Title;
        return new(title, data.Body, $"PDF 共 {data.Pages} 页，提取前 {data.Read} 页。", data.Author, "paper",
            file.Address.AbsoluteUri, Extract.Repositories(file.Address, null, data.Body, title), null,
            data.Body.Length < 60 ? "PDF 可能为扫描件，未提取到足够文字。" : null);
    }

    public static async Task<string?> Cover(IPublicWeb web, string url, string folder, CancellationToken ct, bool postPhoto = false)
    {
        var key = postPhoto ? Social.PhotoKey(url) : null;
        if (postPhoto && key == null) return null;
        return (await SavePicture(web,url,folder,ct,key))?.Name;
    }

    internal static async Task<PostPhoto?> ArticleCover(IPublicWeb web, ArticleImage[] candidates, string folder, CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        foreach (var candidate in candidates.DistinctBy(c=>c.ImageUrl).Take(4))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var article=Links.PublicUri(candidate.ArticleUrl);
                var image=Links.PublicUri(candidate.ImageUrl);
                if (await SavePicture(web,image.AbsoluteUri,folder,budget.Token,article:true) is {} saved)
                    return new(saved.Name,image.AbsoluteUri,article.AbsoluteUri,"文章封面","文章封面 · "+article.IdnHost,saved.Digest);
            }
            catch (InputException) { }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
        }
        return null;
    }

    static async Task<(string Name,string? Digest)?> SavePicture(IPublicWeb web,string url,string folder,
        CancellationToken ct,string? postKey=null,bool article=false)
    {
        try
        {
            var file = await web.Read(url, true, ct);
            if (postKey!=null && Social.PhotoKey(file.Address.AbsoluteUri) != postKey) return null;
            var data = file.Bytes;
            if (data.Length < 1200) return null;
            string? ext = data[0] == 137 && data.AsSpan(1).StartsWith("PNG\r\n\u001a\n"u8) ? "png" :
                data[0] == 0xff && data[1] == 0xd8 && data[2] == 0xff ? "jpg" :
                data.AsSpan().StartsWith("RIFF"u8) && data.AsSpan(8).StartsWith("WEBP"u8) ? "webp" : null;
            if (ext == null) return null;
            var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
            var digest=article ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)) : null;
            var name = (digest!=null ? "配图-article-"+digest[..16] : postKey!=null ? "配图-"+postKey : "封面") + "." + ext;
            try
            {
                await File.WriteAllBytesAsync(temp, data, ct);
                File.Move(temp, Path.Combine(folder, name), true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return (name,digest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }
}
