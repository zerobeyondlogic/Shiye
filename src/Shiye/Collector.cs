using System.Threading.Channels;

namespace Shiye;

/// <summary>A durable FIFO. Intermediate stages are retried after a crash, sign-out or manual exit.</summary>
internal sealed class Collector(Library library, IPublicWeb web, IGitStore git,
    Func<Preferences,string,IAnalyzer?> selectAnalyzer, IPageRenderer? renderer = null) : IAsyncDisposable
{
    public Collector(Library library, IPublicWeb web, IGitStore git, IAnalyzer analyzer, IPageRenderer? renderer = null)
        :this(library,web,git,(_,_)=>analyzer,renderer) { }

    readonly Channel<string> queue = Channel.CreateUnbounded<string>(new() { SingleReader = true });
    readonly CancellationTokenSource shutdown = new();
    readonly Lock scheduling = new();
    readonly HashSet<string> waiting = [];
    CancellationTokenSource? running;
    string? active;
    Task? consumer;
    public event Action<Entry>? Completed;

    public void Start()
    {
        foreach (var id in library.Pending()) Schedule(id);
        consumer = Task.Run(Consume);
    }

    public Added[] Add(AddRequest input)
    {
        var results = library.Add(input);
        foreach (var item in results)
        {
            if (item.Enriched) Cancel(item.Id);
            if (!item.Duplicate || item.Enriched || (item.Restored && Stage.Busy(library.Get(item.Id).Status))) Schedule(item.Id);
        }
        return results;
    }

    public Entry Retry(string id, RetryRequest req)
    {
        if (library.Settings.Provider=="local") throw new InputException("请先在设置中选择分析服务。");
        var repo = Links.RepoHint(req.Repository);
        var entry = library.Change(id, e =>
        {
            if (e.Trashed != null) throw new InputException("请先从回收站恢复这条收藏。");
            if (Stage.Busy(e.Status)) throw new InputException("这条收藏正在处理中。");
            if (req.Supplement != null) e.Supplement = req.Supplement.Trim().Clip(120000);
            if (req.Repository != null) e.RepositoryHint = repo;
            e.Status = Stage.Queued;
            e.Manual = true;
            e.Issues = [];
        }, true);
        Schedule(id);
        return entry;
    }

    public void Trash(string id, bool trash)
    {
        if (trash) Cancel(id);
        var item = library.Change(id, e => e.Trashed = trash ? DateTimeOffset.Now : null, true);
        if (!trash && Stage.Busy(item.Status)) Schedule(id);
    }

    public void Stop(string id)
    {
        Cancel(id);
        library.Change(id, e =>
        {
            if (Stage.Busy(e.Status))
            {
                e.Status = e.Analyzed != null ? Stage.Ready : Stage.Saved;
                e.Issues = ["已停止本次处理。"];
            }
        }, true);
    }

    void Schedule(string id)
    {
        lock (scheduling)
        {
            if (waiting.Add(id)) queue.Writer.TryWrite(id);
        }
    }
    void Cancel(string id)
    {
        lock (scheduling) { if (id == active) running?.Cancel(); }
    }

    async Task Consume()
    {
        try
        {
            await foreach (var id in queue.Reader.ReadAllAsync(shutdown.Token))
            {
                if (shutdown.IsCancellationRequested) break;
                using var job = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
                lock (scheduling)
                {
                    waiting.Remove(id);
                    active = id;
                    running = job;
                }
                try
                {
                    var entry = library.Find(id);
                    if (entry == null || entry.Trashed != null || !Stage.Busy(entry.Status)) continue;
                    var result = await Collect(id, job.Token);
                    if (!job.IsCancellationRequested && result.Trashed == null) Completed?.Invoke(result);
                }
                catch (OperationCanceledException) when (job.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    if (job.IsCancellationRequested) continue;
                    library.Paths.Warn("collect " + id, ex);
                    try
                    {
                        var error = ex is CaptureException ? ex.Message : "处理未完成，原有资料已保留。请检查网络或目录权限后重试。";
                        var result = library.Change(id, e =>
                        {
                            e.Status = e.Analyzed == null ? Stage.Failed : Stage.Attention;
                            e.Issues = [.. e.Issues, error];
                        }, true, EntryNeedsName(id));
                        Completed?.Invoke(result);
                    }
                    catch (Exception nested) { library.Paths.Warn("record failure " + id, nested); }
                }
                finally { lock (scheduling) { active = null; running = null; } }
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    }

    bool EntryNeedsName(string id) => library.Get(id).Analyzed == null;

    async Task<Entry> Collect(string id, CancellationToken ct)
    {
        Entry Update(Action<Entry> f, bool mirror = false, bool rename = false, LinkPlan? links = null) =>
            library.Change(id, e => { ct.ThrowIfCancellationRequested(); f(e); }, mirror, rename, links);

        var entry = Update(e =>
        {
            e.Status = Stage.Fetching;
            e.Issues = [];
            e.Attempts++;
        });
        var prefs = library.Settings;
        // Use a single provider snapshot for the whole job, including repository selection and matching.
        var analyzer = prefs.AutoAnalyze || entry.Manual ? selectAnalyzer(prefs,id) : null;
        var rename = entry.Analyzed == null;
        IAnalyzer? lookup = prefs.ReadXThread && analyzer?.SupportsSearch==true ? analyzer : null;
        string folder = library.Paths.Folder(entry.Folder);
        Directory.CreateDirectory(folder);
        Page page;
        bool isText = entry.Url.Length == 0;
        var source = isText ? null : new Uri(entry.Url);
        var sourceKind = isText ? "text" : Links.GuessKind(source!);
        try
        {
            if (isText) page = new(entry.Title,"","",null,"text","",[]);
            else if (Social.XPost(source!) != null) page = await Social.ReadX(web,source!,ct,prefs.ReadXThread,library.Paths,lookup);
            else if (Bilibili.VideoId(source!) != null) page = await Bilibili.Read(web,source!,ct,prefs.ReadBiliPins);
            else
            {
                var file = await PageFetch.Read(web, entry.Url, renderer, ct);
                page = file.IsPdf ? await Attachments.Pdf(file, folder, ct) :
                    Bilibili.VideoId(file.Address)!=null ? await Bilibili.Read(web,file.Address,ct,prefs.ReadBiliPins,file) :
                    Social.IsRed(source!) || Social.IsRed(file.Address) ? Social.ParseRed(file) :
                    Social.XPost(file.Address) != null ? await Social.ReadX(web,file.Address,ct,prefs.ReadXThread,library.Paths,lookup) : Extract.Parse(file);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            library.Paths.Warn("page " + id, e);
            page = Page.None(entry, e is CaptureException ? e.Message : "页面正文提取失败。");
        }

        var primary = entry.RepositoryHint ?? Links.RepositoryUrl(entry.Url) ?? Links.RepositoryUrl(page.Url);
        bool biliVideo=Uri.TryCreate(page.Url,UriKind.Absolute,out var finalUrl)&&Bilibili.VideoId(finalUrl)!=null;
        string material=page.Body.Length>0?page.Body:page.Description;
        string[] articleLinks=biliVideo||Links.SeparateLabels(material)!=material?Links.SourceLinks(material):[];
        var candidates = new List<Candidate>();
        if (primary != null) candidates.Add(new(primary, 100));
        candidates.AddRange(page.Candidates);
        if (entry.Supplement.Length > 0 || entry.Original.Length > 0)
            candidates.AddRange(Extract.Repositories(null, null, Intake.Expand(entry.Original + "\n" + entry.Supplement), page.Title));
        var ranked = candidates.OrderByDescending(r => r.Score).DistinctBy(r => r.Url, StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        if (prefs.ReadBiliPins && page.Discussion is {Platform:Bilibili.Platform,Unavailable:true} &&
            entry.Discussion is {Platform:Bilibili.Platform,Posts.Length:>0} oldPins)
            page=page with {Discussion=oldPins with {Cached=true,Unavailable=true}};
        if (!prefs.ReadBiliPins && page.Discussion?.Platform==Bilibili.Platform)
            page=page with {Discussion=null};
        if (prefs.ReadXThread && page.Discussion is {Platform:null} latest && entry.Discussion is {Platform:null} saved &&
            (latest.Index==null && saved.Index!=null || latest.Posts.Length==0 && saved.Posts.Length>0 ||
             !latest.Expanded && saved.Expanded && entry.Body.Length>page.Body.Length ||
             saved.Posts.Any(prev=>prev.Verified && (prev.Repositories.Length>0 || prev.MediaLink!=null) && !latest.Posts.Any(p=>p.Url==prev.Url&&p.Verified))))
        {
            var refs=latest.Posts.Concat(saved.Posts).GroupBy(p=>p.Url).Select(g=>g.OrderByDescending(p=>p.Verified).First()).ToArray();
            var useOldBody=!latest.Expanded&&saved.Expanded&&entry.Body.Length>page.Body.Length;
            page=page with {Body=useOldBody?entry.Body:page.Body,
                Warning=useOldBody?"本次仅获取到部分帖子，已沿用上次保存的完整正文。":page.Warning,
                Discussion=new(latest.Index??saved.Index,latest.Expanded||saved.Expanded,
                    Math.Max(latest.VisibleReplies,saved.VisibleReplies),refs,true,latest.Searched,useOldBody?saved.TextSource:latest.TextSource)};
        }
        var confirmed=page.Discussion?.Posts.Where(x=>x.Verified&&x.Relation is "作者续帖" or Bilibili.Pin)
            .SelectMany(p=>p.Repositories).Select(x=>new Candidate(x,92))??[];
        ranked=ranked.Concat(confirmed).OrderByDescending(x=>x.Score)
            .DistinctBy(x=>x.Url,StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
        var trusted=ranked.Where(x=>x.Score>=85).Select(x=>x.Url).ToArray();
        var ordinary=page.Discussion==null||page.Discussion.Platform==Bilibili.Platform?Extract.BestRepo(ranked):null;
        string[] selected=primary!=null?[primary]:trusted.Length>0?trusted.Take(4).ToArray():ordinary!=null?[ordinary]:[];
        bool allowClone = prefs.AutoClone || entry.RepositoryHint != null;
        entry = Update(e =>
        {
            e.ResolvedUrl = isText ? null : page.Url;
            if(material.Length>0)e.SourceLinks=articleLinks;
            e.Discussion = page.Discussion;
            e.ContentSource = isText ? "text" : sourceKind == "post" ? "post" : "web";
            if (page.Title.Length > 0)
            {
                e.SourceTitle = page.Title;
                if (!e.TitleLocked && e.Analyzed == null && !page.Title.Equals(e.Host, StringComparison.OrdinalIgnoreCase))
                    e.Title = Editorial.Draft(page.Title,105,e.Title);
            }
            e.Author = page.Author;
            if (e.Analyzed == null) e.Kind = page.Kind;
            e.Body = page.Body.Length == 0 && e.Body.Length > 0 ? e.Body : page.Body;
            e.Description = page.Description;
            if (e.Analyzed == null) e.Summary = page.Kind == "post" ? "" : Editorial.Draft(page.Description,260);
            e.Candidates = ranked.Select(x => x.Url).ToArray();
            if (File.Exists(Path.Combine(folder, "原文.pdf"))) e.PdfFile = "原文.pdf";
            if (page.Warning != null && primary == null) e.Issues = [page.Warning];
            if(primary==null && trusted.Length>4)e.Issues=[..e.Issues,"本次自动克隆前 4 个仓库，其余链接保留在候选列表。"];
        }, true);

        if (prefs.CaptureCovers && page.Kind == "post")
        {
            if (entry.Cover is {} oldFile && oldFile==Path.GetFileName(oldFile) && !File.Exists(Path.Combine(folder,oldFile)))
                entry=Update(e=>e.Cover=null);
            var photos = await Social.SavePostPhotos(web,page,entry.Photos,folder,prefs.ReadXThread,ct);
            if (!photos.SequenceEqual(entry.Photos))
                entry = Update(e =>
                {
                    e.Photos = photos;
                    e.Cover = photos.FirstOrDefault(p=>p.Relation=="主帖")?.File ?? e.Cover ??
                        photos.FirstOrDefault(p=>p.Relation=="文章封面")?.File;
                }, true);
        }
        if (prefs.CaptureCovers && entry.PdfFile != null)
        {
            var cover = await Attachments.PdfCover(folder,ct);
            if (cover != null) entry = Update(e => e.Cover = cover);
        }
        else if (prefs.CaptureCovers && page.CoverUrl != null && entry.Cover == null)
        {
            var cover = await Attachments.Cover(web, page.CoverUrl, folder, ct);
            if (cover != null) entry = Update(e => e.Cover = cover);
        }
        // A link card belongs to the article, not to the post's author. Prefer native photos and video posters.
        if (prefs.CaptureCovers && page.Kind=="post" && entry.Cover==null && page.ArticleImages.Length>0 &&
            await Attachments.ArticleCover(web,page.ArticleImages,folder,ct) is {} preview)
            entry = Update(e =>
            {
                e.Photos = [preview, .. e.Photos.Where(p=>p.Relation!="文章封面")];
                e.Cover = preview.File;
            },true);

        if(selected.Length==0 && allowClone && analyzer!=null)
        {
            var possible=ranked.Where(r=>r.Score>1).Select(r=>r.Url).ToArray();
            if(possible.Length>0)
            {
                entry=Update(e=>e.Status=Stage.Analyzing);
                try
                {
                    var picked=await analyzer.ChooseRepositories(entry,possible,ct);
                    selected=picked.Where(possible.Contains).Distinct().Take(4).ToArray();
                }
                catch(Exception ex)when(ex is CaptureException or System.Text.Json.JsonException)
                {
                    library.Paths.Warn("identify "+id,ex);
                    entry=Update(e=>e.Issues=[..e.Issues,"未能确认候选仓库，已保留链接。"]);
                }
            }
        }
        if(allowClone)
        {
            var runOrder=new List<string>();
            foreach(string target in selected)
            {
                var current=Update(e=>e.Status=Stage.Cloning);
                var code=await git.Clone(target,folder,current.Repos,ct);
                runOrder.Add(target);
                entry=library.Change(id,e=>
                {
                    var old=e.Repos.FirstOrDefault(r=>r.Url==target);
                    var notes=e.CodeNotes.ToList();
                    if(notes.Count==0 && e.SourceSample.Length>0 && e.Repos.FirstOrDefault() is {Commit:not null} first)
                        notes.Add(new(first.Url,first.Commit,e.SourceSample));
                    if(code.Excerpt.Length>0 && code.Repo.Commit!=null)
                    {
                        notes.RemoveAll(n=>n.Url==target);
                        notes.Add(new(target,code.Repo.Commit,code.Excerpt));
                    }
                    var repo=code.Repo;
                    if(repo.Error!=null)
                    {
                        e.Issues=[..e.Issues,$"{repo.Name}：{repo.Error}"];
                        if(old?.Commit!=null && Directory.Exists(Path.Combine(folder,old.Directory??"")))repo=old with{Error=repo.Error};
                    }
                    e.Repos=e.Repos.Where(r=>!r.Url.Equals(target,StringComparison.OrdinalIgnoreCase)
                            && (r.Commit!=null || runOrder.Contains(r.Url))).Append(repo)
                        .OrderBy(r=>runOrder.Contains(r.Url)?runOrder.IndexOf(r.Url):int.MaxValue).ToArray();
                    e.CodeNotes=notes.Where(n=>e.Repos.Any(r=>r.Url==n.Url&&r.Commit==n.Commit)).ToArray();
                    e.SourceSample=e.CodeNotes.FirstOrDefault(n=>n.Url==e.Repos[0].Url)?.Excerpt??"";
                },true);
                ct.ThrowIfCancellationRequested();
            }
        }
        ct.ThrowIfCancellationRequested();

        if (analyzer==null)
            return Update(e =>
            {
                e.Manual=false;
                e.Status=e.Issues.Length>0 ? Stage.Attention : e.Analyzed!=null ? Stage.Ready : Stage.Saved;
            }, true, rename);

        var relevant=entry.Repos.Where(r=>r.Commit!=null&&(selected.Length==0||selected.Contains(r.Url))).Take(4).ToArray();
        var slices=new List<string>();
        foreach(var repo in relevant)
        {
            string? part=entry.CodeNotes.FirstOrDefault(n=>n.Url==repo.Url&&n.Commit==repo.Commit)?.Excerpt;
            if(string.IsNullOrEmpty(part) && entry.CodeNotes.Length==0 && repo.Url==entry.Repos[0].Url)part=entry.SourceSample;
            if(string.IsNullOrWhiteSpace(part))continue;
            slices.Add($"\n=== 仓库 {repo.Name} · {repo.Commit.Clip(12)} ===\n"+part.Clip(Math.Min(32000,87500/relevant.Length)));
        }
        var sample=string.Join("\n",slices);
        int supplied = entry.Supplement.Length;
        string caption = Intake.Caption(entry.Original);
        int visible = entry.Body.Length + (entry.Description?.Length ?? 0);
        if (visible + sample.Length + supplied + caption.Length < 45 && !entry.Photos.Any(p=>p.Relation=="主帖") &&
            !(isText && entry.Original.Length > 0) && !(sourceKind == "post" && visible + supplied + caption.Length >= 6) && supplied < 12)
            throw new CaptureException(page.Warning != null && entry.Issues.Length == 0
                ? page.Warning + " 可补充原文或指定公开仓库后重试。"
                : "可读资料太少，未生成推测性报告。请补充原文或指定公开仓库后重试。");
        var evidence = new List<string>();
        if (entry.Original.Length > 0) evidence.Add(isText ? "提交的原始文字" : "随链接提交的文字");
        if (entry.Body.Length > 0) evidence.Add(entry.Discussion?.TextSource=="FxTwitter" ? "通过 FxTwitter 补全并核对开头的 X 长文" :
            entry.PdfFile != null ? "PDF 文字节选" :
            page.Discussion?.Platform==Bilibili.Platform ? "B 站视频简介" :
            entry.Kind == "video" ? "视频页面文字" : page.Kind == "post" ? "帖子公开文字" : "网页正文节选");
        if (!string.IsNullOrWhiteSpace(entry.Description) && entry.PdfFile == null) evidence.Add("页面简介");
        if (supplied > 0) evidence.Add("手动补充的原文");
        if(entry.Discussion is {} discussion)
        {
            var count=discussion.Posts.Count(p=>p.Verified&&p.Repositories.Length>0&&p.Repositories.Any(u=>entry.Repos.Any(r=>r.Url==u)));
            if(discussion.Platform==Bilibili.Platform)
            {
                if(discussion.Posts.Length>0)evidence.Add("经视频编号和作者 UID 核对的 UP 主置顶评论");
            }
            else if(count>0)evidence.Add($"{count} 条经 X 公开嵌入核对的项目来源帖");
            if(discussion.Cached)evidence.Add("此前保存的公开讨论记录");
        }
        if (slices.Count > 0) evidence.Add($"{slices.Count} 个仓库的源码、文档节选");
        entry = Update(e => e.Status = Stage.Analyzing);
        // Only filter the analyzer's snapshot. Disabling capture must never delete the archived photos.
        entry.Photos = prefs.CaptureCovers ? entry.Photos.Where(p=>p.Relation=="主帖" ||
            prefs.ReadXThread && p.Relation=="作者续帖").ToArray() : [];
        var result = await analyzer.Analyze(entry, sample, ct);
        if (result.PhotosRead > 0) evidence.Add($"{result.PhotosRead} 张帖子配图");
        var projects = Related.Projects(entry.Url, selected.Concat(relevant.Select(r=>r.Url)).Append(result.Repository));
        var profile = new MatchCard(id,result.Title,result.Summary,entry.Url,[],projects,result.Tags);
        LinkPlan? links = null;
        if (library.Settings.AutoLink)
        {
            try { links = await Related.Plan(library,profile,analyzer,ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { library.Paths.Warn("link "+id,ex); }
        }
        return Update(e =>
        {
            if (!e.TitleLocked) e.Title = AnalysisEngine.DescriptiveTitle(result.Title,relevant);
            if (!e.TagsLocked) e.Tags = Text.Tags(e.Tags.Concat(relevant.Select(r=>r.Name.Split('/')[^1])).Concat(result.Tags));
            e.Kind = isText ? "text" : sourceKind == "post" ? "post" : Links.RepositoryUrl(e.Url) != null ? "code" :
                page.Kind is "paper" or "video" or "post" ? page.Kind : result.Kind;
            e.Summary = result.Summary;
            e.Finding = result.Finding;
            e.ProjectUrls = projects;
            e.AnalysisTags = result.Tags;
            e.Analyzed = DateTimeOffset.Now;
            e.AnalysisBy = analyzer.Label;
            e.Manual = false;
            e.Evidence = string.Join("、", evidence);
            e.Report = AnalysisEngine.Report(e, result, e.Evidence);
            e.Status = e.Issues.Length == 0 ? Stage.Ready : Stage.Attention;
        }, true, true, library.Settings.AutoLink ? links : null);
    }

    public async ValueTask DisposeAsync()
    {
        await shutdown.CancelAsync();
        queue.Writer.TryComplete();
        if (consumer != null) await consumer;
        shutdown.Dispose();
    }
}
