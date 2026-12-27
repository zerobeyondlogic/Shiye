using System.Text;
using System.Text.RegularExpressions;

namespace Shiye;

internal record SourceCapture(Repository Repo, string Excerpt);
internal interface IGitStore
{
    Task<SourceCapture> Clone(string url, string folder, Repository[] previous, CancellationToken ct);
}

internal sealed class GitStore(StorePaths paths) : IGitStore
{
    const long MaxPack = 320 * 1024 * 1024;
    const long MaxTree = 800 * 1024 * 1024;
    const int MaxFiles = 40000;
    const string SizeWarning = "仓库过大，已停止自动克隆。";

    public async Task<SourceCapture> Clone(string url, string folder, Repository[] previous, CancellationToken ct)
    {
        var canonical = Links.RepoHint(url) ?? throw new InputException("仓库链接无效。");
        var uri = new Uri(canonical);
        var name = uri.AbsolutePath.Trim('/');
        var known = previous.FirstOrDefault(r => r.Url == canonical && r.Directory != null && r.Commit != null);
        var relative = Path.Combine("源码", Text.FileLabel(name.Replace('/', '-')) + "-" +
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..6]);
        var parent = Path.Combine(folder, "源码");
        var target = Path.Combine(folder, relative);
        var scratch = Path.Combine(paths.Work, "git-" + Guid.NewGuid().ToString("N"));
        try
        {
            StorePaths.NoReparse(parent);
            Directory.CreateDirectory(parent);
            StorePaths.NoReparse(target);
            if (Directory.Exists(target))
            {
                // Never pull, run commands in, or replace a user-edited checkout on retry.
                if (known?.Directory == relative && Directory.Exists(Path.Combine(target, ".git")))
                    return new(known with { Error = null }, "");
                throw new CaptureException("目标目录已有文件，未覆盖。请保留或移开该目录再试。");
            }
            string git = ProcessTools.Git ?? throw new CaptureException("没有找到 Git，请安装 Git for Windows 后重试。");
            var work = Path.Combine(scratch, "repo");
            bool canFilter = uri.IdnHost=="github.com";
            bool filtered = canFilter && previous.Any(r=>r.Url==canonical && r.Error is SizeWarning or "仓库下载超过 320 MB，已停止。");
            Directory.CreateDirectory(scratch);
            string[] flags = ["-c", "core.hooksPath=NUL", "-c", "core.symlinks=false", "-c", "core.protectNTFS=true",
                "-c", "credential.helper=", "-c", "core.longpaths=true", "-c", "http.followRedirects=false",
                "-c", "protocol.file.allow=never", "-c", "submodule.recurse=false", "-c", "fetch.fsckObjects=true"];
            async Task<string> Git(string[] arguments, int seconds = 25, bool clone = false, bool http1 = false,string? input=null)
            {
                var extra = http1 ? new[] { "-c", "http.version=HTTP/1.1" } : Array.Empty<string>();
                // Inspect the filtered tree without letting Git silently fetch omitted weights.
                string[] offline = filtered && !clone ? ["--no-lazy-fetch"] : [];
                var result = await ProcessTools.Run(git, [..flags, ..extra, ..offline, ..arguments], clone ? scratch : work, seconds, ct,
                    stdin:input, git:true, overLimit: clone||filtered ? () => TooLarge(work) : null, maxOutput: 7500000);
                if (result.Code != 0)
                {
                    var err = result.Error.ToLowerInvariant();
                    if (err.Contains("could not read username") || err.Contains("authentication") || err.Contains("not found"))
                        throw new CaptureException("仓库不存在、已迁移或需要登录。仅自动克隆公开仓库。");
                    if (err.Contains("filename too long")) throw new CaptureException("仓库文件路径过长，已跳过。");
                    if (clone) throw new IOException("Git 连接失败。");
                    throw new CaptureException("无法读取或检出默认分支。");
                }
                return result.Output;
            }
            async Task<(string Tree,int Omitted)> Download()
            {
                string[] filter = filtered ? ["--filter=blob:limit=8388608"] : [];
                string[] args = ["clone", "--quiet", "--depth=1", "--single-branch", "--no-tags",..filter,
                    "--no-checkout", "--no-recurse-submodules", "--template=", "--",canonical+".git",Path.GetFileName(work)];
                try { await Git(args,175,true); }
                catch (IOException) when (!ct.IsCancellationRequested && !Directory.Exists(work))
                {
                    await Task.Delay(1000,ct);
                    await Git(args,175,true,true);
                }
                if (TooLarge(work)) throw new DownloadLimitException();
                var tree=await Git(["ls-tree","-rz","HEAD"],60);
                if (tree.Length>=7500000 || !tree.EndsWith('\0')) throw new CaptureException("仓库目录清单过长或为空，已跳过。");
                var rows=tree.Split('\0',StringSplitOptions.RemoveEmptyEntries);
                if (rows.Length>MaxFiles) throw new CaptureException("仓库超过 4 万个文件，已跳过自动检出。");
                var ids=rows.Select(BlobId).OfType<string>().Distinct().ToArray();
                if(ids.Length==0)throw new CaptureException("仓库没有可读取的文件。");
                var sizes=await Git(["cat-file","--batch-check"],60,input:string.Join('\n',ids)+"\n");
                var plan=PlanCheckout(rows,sizes,filtered);
                if (plan.Omitted>0)
                    await Git(["sparse-checkout","set","--no-cone","--stdin"],60,input:plan.Patterns);
                return (plan.Tree,plan.Omitted);
            }
            (string Tree,int Omitted) checkout;
            try { checkout=await Download(); }
            catch(DownloadLimitException) when (canFilter && !filtered)
            {
                ct.ThrowIfCancellationRequested();
                filtered=true;
                work=Path.Combine(scratch,"filtered");
                checkout=await Download();
            }
            string rev = (await Git(["rev-parse", "--verify", "HEAD"])).Trim();
            if (!Regex.IsMatch(rev, "^[a-f0-9]{40,64}$")) throw new CaptureException("未识别到仓库版本。");
            string branch = (await Git(["branch", "--show-current"])).Trim();
            await Git(["checkout", "--quiet", "--force", "HEAD"], 110);
            if(TooLarge(work)) throw new DownloadLimitException();
            var summary = Sample(work, checkout.Tree, ct);
            ct.ThrowIfCancellationRequested();
            StorePaths.NoReparse(work);
            if(Path.GetDirectoryName(Path.GetFullPath(work))!=Path.GetFullPath(scratch) ||
               Path.GetDirectoryName(Path.GetFullPath(target))!=Path.GetFullPath(parent))throw new CaptureException("仓库目录无效。");
            Directory.Move(work, target);
            return new(new(canonical, name, rev, relative, null, branch, checkout.Omitted), summary);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            paths.Warn("clone", ex);
            var message = ex is DownloadLimitException ? SizeWarning :
                ex is CaptureException ? ex.Message : "克隆失败，请检查网络、仓库地址和磁盘空间后重试。";
            return new(new(canonical, name, Error: message), "");
        }
        finally
        {
            try
            {
                // Only this invocation's new scratch directory is eligible for removal.
                if (Directory.Exists(scratch))
                {
                    StorePaths.NoReparse(scratch);
                    var opts = new EnumerationOptions { RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
                    foreach (var f in Directory.EnumerateFiles(scratch, "*", opts))
                        if (File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(scratch, true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static string? BlobId(string row)
    {
        int tab=row.IndexOf('\t');
        if(tab<0)throw new CaptureException("无法识别仓库目录清单。");
        var header=row[..tab].Split(' ');
        if(header.Length!=3 || header[1] is not ("blob" or "commit") ||
            !Regex.IsMatch(header[2],@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z"))
            throw new CaptureException("无法识别仓库对象。");
        return header[1]=="blob" ? header[2] : null;
    }

    internal static (string Tree,string Patterns,int Omitted) PlanCheckout(string[] rows,string sizes,bool filtered)
    {
        var blobs=new Dictionary<string,long>();
        foreach (var line in sizes.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            var parts=line.TrimEnd('\r').Split(' ');
            if (parts is [var missing,"missing"] && filtered) blobs[missing]=-1;
            else if(parts is [var key,"blob",var length] && long.TryParse(length,out var value) && value>=0) blobs[key]=value;
            else throw new CaptureException("无法确认仓库文件大小。");
        }
        long total=0;
        int omitted=0;
        var tree=new StringBuilder();
        var patterns=new StringBuilder("/*\n");
        foreach(var row in rows)
        {
            if(BlobId(row) is not {} id) continue;
            if(!blobs.TryGetValue(id,out var size))throw new CaptureException("仓库对象清单不完整。");
            if(size<0)
            {
                var name=row[(row.IndexOf('\t')+1)..];
                // '-' and '!' in filenames never become options or negations. Each rule is rooted.
                if(name.Length==0 || name.Contains('\\') || name.Contains('\uFFFD') || name.Any(char.IsControl) ||
                    name.EndsWith(' ') || name.Split('/').Any(p=>p is "." or ".." or ""))
                    throw new CaptureException("大文件路径不适合稀疏检出。");
                patterns.Append("!/").Append(name.Replace("[",@"\[").Replace("*",@"\*").Replace("?",@"\?")).Append('\n');
                omitted++;
                continue;
            }
            if(size>MaxTree-total)throw new DownloadLimitException();
            total+=size;
            tree.Append(row).Append('\0');
        }
        if(tree.Length==0)throw new CaptureException("仓库仅包含大文件，未找到可保存的源码或文档。");
        return (tree.ToString(),patterns.ToString(),omitted);
    }

    static bool TooLarge(string work)
    {
        try
        {
            var pack = new DirectoryInfo(Path.Combine(work, ".git", "objects", "pack"));
            return pack.Exists && pack.EnumerateFiles().Sum(x => x.Length) > MaxPack;
        }
        catch (IOException) { return false; }
    }

    internal static string Sample(string path,string tree,CancellationToken ct)
    {
        // Use the verified, newly checked out tree only. Never sample a working
        // directory again after it has become the user's copy.
        StorePaths.NoReparse(path);
        string root=Path.GetFullPath(path)+Path.DirectorySeparatorChar;
        var tracked=tree.Split('\0',StringSplitOptions.RemoveEmptyEntries)
            .Where(l=>l.StartsWith("100644 blob ")||l.StartsWith("100755 blob "))
            .Select(l=>l[(l.IndexOf('\t')+1)..])
            .Where(f=>f.Length is >0 and <240 && !f.Contains('\\') && !f.Contains(':') && !f.Any(char.IsControl)
                   && !f.Split('/').Any(p=>p is "." or ".." or ""))
            .ToList();
        var files=tracked.Where(s=>s.Count(c=>c=='/')<=5 && !Regex.IsMatch(s,
            @"(?:^|/)(?:vendor|third[_-]party|examples/test|node_modules|build|target|dist|generated|\.git|test_app|\.github)/",
            RegexOptions.IgnoreCase)).ToArray();
        var picked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var b=new StringBuilder();
        b.AppendLine("顶层路径（节选）：" + string.Join(", ",tracked.Select(s=>s.Split('/')[0]).Distinct().Take(90)).Clip(1250));

        void Select(string pattern,int take,int limit,bool includeEnd=false)
        {
            var rx=new Regex(pattern,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(90));
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string rel in files.Where(f=>!picked.Contains(f)&&rx.IsMatch(f))
                .OrderBy(f=>f.Count(c=>c=='/')).ThenByDescending(f=>f.Contains("zh",StringComparison.OrdinalIgnoreCase))
                .ThenBy(f=>f.Length).ThenBy(f=>f,StringComparer.Ordinal))
            {
                if(take<=0 || b.Length>29700)return;
                ct.ThrowIfCancellationRequested();
                string key=Regex.Replace(rel,@"[._-](?:zh[-_]?cn|zh|en)(?=\.)","",RegexOptions.IgnoreCase);
                if(!seen.Add(key))continue;
                var full=Path.GetFullPath(rel,root);
                if(!full.StartsWith(root,StringComparison.OrdinalIgnoreCase))continue;
                var file=new FileInfo(full);
                if(!file.Exists||file.Length>2200000||file.Length==0||file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                string read;
                using(var reader=new StreamReader(full,Encoding.UTF8,true))
                {
                    var buffer=new char[includeEnd?Math.Min((int)file.Length,125000):limit];
                    int n=reader.ReadBlock(buffer,0,buffer.Length);
                    read=new(buffer,0,n);
                }
                if(read.Contains('\0'))continue;
                if(includeEnd&&read.Length>limit)
                    read=read.Clip(limit*3/4)+"\n[…节选…]\n"+read[^(limit/4)..];
                b.AppendLine($"\n--- {rel} ---\n{read}");
                picked.Add(rel);
                take--;
            }
        }

        Select(@"^readme(?:[._-](?:zh[-_]?cn|zh|en))?(?:\.md|\.rst|\.txt)?$",1,8500,true);
        Select(@"^(?:package\.json|pyproject\.toml|cargo\.toml|platformio\.ini|go\.mod|pom\.xml|build\.gradle|cmakelists\.txt|requirements\.txt)$",1,2200);
        Select(@"^(?:license(?:\.md|\.txt)?|copying)$",1,500);
        Select(@"^(?:(?:doc|docs)/)?(?:results?|status|limitations?|are_we_[\w-]+|compatibility|benchmarks?)(?:[._-](?:zh[-_]?cn|zh|en))?\.md$",1,4400,true);
        Select(@"^(?:(?:doc|docs)/)?(?:features|performance|roadmap)(?:[._-](?:zh[-_]?cn|zh|en))?\.md$",1,1700,true);
        Select(@"^(?:(?:doc|docs)/)?(?:architecture|overview|how-it-works|design|internals|principles)(?:[._-](?:zh[-_]?cn|zh|en))?\.md$",1,3100);
        Select(@"(?:^|/)(?:main|index|app|program|server|__init__|lib|cli)\.(?:[ch]|cpp|go|rs|py|js|mjs|ts|cs|java|ino)$",2,2200);
        Select(@"^components/[^/]+/([^/]+)/include/\1\.h$",1,1800);
        Select(@"^(?:(?:src/|lib/|firmware/)[^/]+|.+/include/[^/]+)\.(?:c|rs|cpp|h|py|go|ts|js|cs)$",2,1950);
        Select(@"\.(?:cpp|c|rs|ino|cs|go|py|ts|js|java|sh|v|sv)$",2,1450);
        return b.ToString().Clip(32000);
    }
}
