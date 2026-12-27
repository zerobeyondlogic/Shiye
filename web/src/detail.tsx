import { useEffect, useState } from 'react';
import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import { AlertCircle, ArrowLeft, ArchiveRestore, ArrowUpRight, Clipboard, CodeXml, Copy, FileText, Folder, FolderOpen, GitBranch, GitCommitHorizontal, GitFork, LoaderCircle, NotebookPen, Pencil, RefreshCw, Square, TextQuote } from 'lucide-react';
import { api,busy,explain,fullTime,kinds,safeUrl,stages,tokenNumber,type CardData,type DetailData } from './model';
import { CardMenu,SourceLine,StarButton,type CardActions } from './cards';
import { Dialog,Empty,IconButton,Pill,Tag } from './ui';
import { ThemeButton,type PaperTheme } from './nav';
import { Gallery,References } from './attachments';


function VideoLinks({data:d}:{data:DetailData}){
  if(d.kind!=='video')return null;
  const pinned=d.discussion?.posts.filter(p=>p.verified).flatMap(p=>p.repositories)||[];
  const links=[...new Set([...(d.sourceLinks||[]),...pinned].filter(s=>safeUrl(s)))];
  if(!links.length)return null;
  return <div className="project-links video-links">{links.map(href=>{
    const url=new URL(href),host=url.hostname.replace(/^www\./,'');
    const name=d.repos.find(r=>r.url===href)?.name;
    const label=name|| (host.endsWith('.github.io')&&url.pathname==='/'?'项目主页':
      host==='arxiv.org'?'论文 · arXiv':host);
    return <a key={href} href={href} title={href} rel="noreferrer" target="_blank">{label}<ArrowUpRight size={14}/></a>;
  })}</div>
}
function Facts({data:d}:{data:DetailData}){
  const sources=d.repos.filter(r=>r.commit);
  if(sources.length>1&&d.kind!=='video')return <div className="project-links">
    {sources.map(r=><a key={r.url} href={r.url} rel="noreferrer" target="_blank">{r.name.split('/').at(-1)}<ArrowUpRight size={14}/></a>)}
  </div>;
  const repo=d.repos.find(r=>r.commit);
  if(!repo)return null;
  const manifest=(d.sourceSample||'').split('--- package.json ---')[1]?.split('\n--- ')[0]||'';
  const ver=manifest.match(/^\s{1,4}"version"\s*:\s*"(\d[\w.+-]{0,18})"/m)?.[1];
  const license=manifest.match(/^\s{1,4}"license"\s*:\s*"([a-zA-Z0-9.+ -]{1,24})"/m)?.[1]||
    d.sourceSample?.match(/--- LICENSE(?:\.md|\.txt)? ---\s*\b(MIT|ISC|Apache|BSD)\s+License/i)?.[1];
  const facts=[[ver,'项目版本'],[license,'开源许可'],[repo.branch,'默认分支'],[repo.commit?.slice(0,8),'提交版本']].filter(k=>!!k[0]);
  if(facts.length<2)return null;
  return <dl className="facts">{facts.map(([value,label])=><div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
}
function Report({data:d,actions:a}:{data:DetailData;actions:CardActions}){
  if(!d.report) return busy(d.status)?
    <div className="working"><LoaderCircle className="spin" size={29}/><h3>{stages[d.status]}</h3>
      <p>关闭窗口后，拾页会在托盘继续处理。</p></div>:
    <Empty icon={FileText} title={d.status==='saved'?'内容已保存':'暂时没有分析报告'}
      note={d.trashed?'恢复收藏后可重新分析。':'原文已保存，可补充资料后重新分析。'}>
      {!d.trashed && <button className="btn subtle" onClick={()=>a.retry(d)}>开始分析</button>}</Empty>;
  const text = d.report.replace(/\r\n/g,'\n').replace(/^#[^\n]*\n+> [^\n]*\n+[^\n]* 收藏 · [^\n]+ 分析\s*/,'')
    .replace(/^<!-- shiye-photos -->[\s\S]*?<!-- \/shiye-photos -->\s*/,'')
    .replace(/\n\n<!-- shiye-references -->\n[\s\S]*?<!-- \/shiye-references -->\s*$/,'');
  return <div className="report">
    {!!d.cover&&!d.photos?.length&&<figure className={'figure '+(d.pdfFile?'page-picture':'')}>
      <img src={'/api/items/'+d.id+'/cover'} alt={d.pdfFile?'PDF 首页':d.title+'的网页封面'} onError={e=>{e.currentTarget.parentElement!.hidden=true}}/>
      <figcaption>{d.pdfFile?'论文首页':d.host==='github.com'?'仓库分享卡片':d.kind==='post'?'帖子封面':'来源页封面'}　{d.host}</figcaption>
    </figure>}
    <Facts data={d}/>
    <div className="markdown">
      <Markdown skipHtml remarkPlugins={[remarkGfm]} components={{
        img:()=>null,
        a:({href,children})=>safeUrl(href)? <a target="_blank" rel="noreferrer" href={safeUrl(href)}>{children}</a>:<span>{children}</span>,
      }}>{text}</Markdown>
    </div>
    <div className="report-tools"><span>{d.analyzed && fullTime(d.analyzed)} · {d.analysisBy||'Codex'}
      {d.usage&&d.usage.calls>0 && <span className="item-usage"> · {d.usage.total==null?'用量未返回':'本条累计 '+tokenNumber(d.usage.total)+' tokens'}
        {d.usage.total!=null&&d.usage.missing>0?'（部分）':''}</span>}</span>
      <button className="inline" onClick={()=>a.copy(d.report)}><Copy size={14}/>复制报告</button></div>
  </div>
}

function Sources({data:d,actions:a}:{data:DetailData;actions:CardActions}){
  const bili=d.discussion?.platform==='bilibili';
  const snippets = [
    [d.kind==='text'?'原始文字':'分享原文',d.original],
    ['补充原文',d.supplement],
    [d.kind==='post'?'公开帖文':d.pdfFile?'PDF 文字摘录':bili?'视频简介':'网页正文', d.body || d.description]
  ].filter(x=>x[1]);
  return <div className="sources">
    {d.pdfFile && <button className="inline file-line" onClick={()=>a.folder(d.id)}><Folder size={16}/>{d.pdfFile} 已保存，打开文件夹</button>}
    {snippets.map(([label,text])=><section key={label}>
      <div className="row"><h3>{label}</h3><span className="muted">{text!.length.toLocaleString()} 字符</span><div className="spacer"/>
        <IconButton icon={Clipboard} label="复制原文" size={16} onClick={()=>a.copy(text!)}/></div>
      <p className="raw">{text}</p></section>)}
    {d.discussion && d.discussion.posts.length>0 && <section className="discussion">
      <h3>{bili?'置顶评论':'引用与回复'}</h3>
      <p className="hint">{d.discussion.cached?'含已保存的公开记录。':''}{bili?'已核对视频编号和 UP 主 UID。':'仅列出获取到的相关内容。'}</p>
      {d.discussion.posts.map(p=><details key={p.url} open={bili||undefined}>
        <summary><span>{p.relation} @{p.author}</span>
        <small>{p.repositories.map(u=>u.split('/').at(-1)).join('、')||'查看内容'}</small></summary>
        <p className="raw">{p.text}</p>
        <SourceLine url={p.url}/>
        {p.repositories.map(u=><SourceLine key={u} url={u}/>)}
        {!bili&&p.repositories.length>0&&<p className="hint">{p.verified?'已通过 X 核对链接。':'链接来自公开索引，未经核对。'}</p>}
      </details>)}
    </section>}
    {bili&&d.discussion?.unavailable&&!d.discussion.posts.length&&<p className="hint">暂未取得 B 站公开置顶评论。</p>}
    {d.related.length>0 && <section><h3>文中链接</h3>{d.related.map(url=><SourceLine url={url} key={url}/>)}</section>}
    {!snippets.length && !d.related.length && <Empty icon={TextQuote} title="暂无正文" note="重新分析时可补充原文。" />}
  </div>
}

function Code({data:d,actions:a}:{data:DetailData;actions:CardActions}){
  const others = d.candidates.filter(c=>!d.repos.some(r=>r.url===c));
  return <div className="repos">
    {d.repos.map((repo,index)=>
      <section className="repo-box" key={repo.url}>
        <h3><GitFork size={19}/>{repo.name}</h3>
        <SourceLine url={repo.url}/>
        {d.discussion?.posts.filter(p=>p.verified&&p.repositories.includes(repo.url)).map(p=>
          <a key={p.url} href={p.url} target="_blank" rel="noreferrer" className="origin-link">{p.relation} @{p.author} <ArrowUpRight size={14}/></a>)}
        {repo.commit && <div className="commit"><span><GitBranch size={15}/>{repo.branch||'默认分支'}</span>
          <button title="复制完整提交号" onClick={()=>a.copy(repo.commit!)}><GitCommitHorizontal size={16}/>{repo.commit.slice(0,12)}<Copy size={13}/></button></div>}
        {repo.error && <p className="error-text">{repo.error}</p>}
        {!!repo.omittedFiles && <p className="hint">已保存源码和文档，跳过 {repo.omittedFiles} 个大文件。</p>}
        {repo.directory && <button className="btn subtle" onClick={()=>a.folder(d.id,index)}><FolderOpen/>打开本地源码</button>}
      </section>)}
    {others.length>0 && <section className="other-repos"><h3>其他候选仓库</h3>
      <p className="hint">这些链接尚未下载。可在重新分析时指定其中一个。</p>
      {others.map(c=><SourceLine url={c} key={c}/>)}</section>}
    {d.repos.length===0 && others.length===0 && <Empty icon={CodeXml} title="未关联仓库" note="可手动填写公开仓库地址。">
      {!d.trashed && !busy(d.status) && <button className="btn subtle" onClick={()=>a.retry(d)}>指定仓库</button>}</Empty>}
    {d.repos.some(r=>r.commit) && <p className="hint">保存的是默认分支的浅克隆。未安装依赖、执行脚本或运行项目。</p>}
  </div>
}

export function Detail({item,initial,revision,actions:a,onClose,paperTheme}:{paperTheme:PaperTheme;item:CardData;initial:string;revision:number;actions:CardActions;onClose:()=>void}){
  const [data,set]=useState<DetailData>();
  const [failure,fail]=useState('');
  const [tab,select] = useState(initial || 'report');
  useEffect(()=>{
    const ac = new AbortController();
    api<DetailData>('/items/'+item.id,'GET',undefined,ac.signal).then(d=>{set(d);fail('')}).catch(e=>{if(!ac.signal.aborted)fail(explain(e))});
    return ()=>ac.abort();
  },[item.id,revision]);
  const d = data || item;
  return <Dialog sheet title="收藏详情" className="detail-dialog" onClose={onClose}>
    <article className="reading">
      <div className="reading-nav">
        <button className="back" aria-label="关闭" onClick={onClose}><ArrowLeft size={16}/>返回收藏</button>
        <div className="spacer"/>
        <div className="tabs" role="tablist" aria-label="收藏内容">
          {Object.entries({report:'分析报告',source:'原始内容',code:'源码',note:'我的笔记'}).map(([key,title])=>
            <button key={key} aria-selected={key===tab} role="tab" className={key===tab?'active':''} onClick={e=>{
              select(key);const parent=e.currentTarget.closest('.dialog-body');if(parent)parent.scrollTop=0;
            }}>{title}{key==='note'&&d.note&&<span className="has-note"/>}</button>)}
        </div>
        <span className="separator"/>
        {!d.trashed && <StarButton item={d} actions={a}/>}
        {!d.trashed && <IconButton icon={Pencil} size={17} label="编辑收藏" onClick={()=>a.edit(d)}/>}
        <CardMenu item={d} actions={a}/>
        <ThemeButton {...paperTheme}/>
      </div>
      <div className="detail-title">
        <div className="detail-meta">
          <span>{kinds[d.kind].name}</span>
          {d.url && <a href={d.url} title={d.url} rel="noreferrer" target="_blank">{d.host}<ArrowUpRight size={14}/></a>}
          {d.author && <span>{d.author}</span>}
          <time>{fullTime(d.created)} 收藏</time>
          {data?.collections?.map(c=><button key={c.id} className="detail-folder" onClick={()=>a.selectCollection(c.id)}>
            <Folder size={14}/>{c.name}
          </button>)}
          {d.status!=='ready' && <Pill stage={d.status}/>}
        </div>
        <h1>{d.title}</h1>
        {tab==='report'&&d.summary&&<p className="standfirst">{d.summary}</p>}
        {data&&(tab==='report'||tab==='source')&&<VideoLinks data={data}/>}
        {d.issues.length>0 && <div className="warning"><AlertCircle size={17}/><div>{d.issues.map((s,i)=><div key={i}>{s}</div>)}</div></div>}
        {d.analyzed && busy(d.status) && <p className="hint">正在重新处理，下面保留上次成功的分析结果。</p>}
      </div>
    <div className="detail-section" role="tabpanel">
      {failure ? <div className="error-text">{failure}</div> : !data ? <LoaderCircle className="spin"/> : <>
      {(tab==='report'||tab==='source') && <Gallery data={data}/>}
      {tab==='report' && <><References data={data} actions={a}/><Report data={data} actions={a}/></>}
      {tab==='source' && <Sources data={data} actions={a}/>}
      {tab==='code' && <Code data={data} actions={a}/>}
      {tab==='note' && (d.note ? <>
        <p className="raw">{d.note}</p>
        {!d.trashed && <button className="btn" onClick={()=>a.edit(d)}><Pencil/>编辑笔记</button>}
        </>:<Empty icon={NotebookPen} title="暂无笔记" note="笔记仅保存在本机，支持搜索。">
          {!d.trashed && <button className="btn subtle" onClick={()=>a.edit(d)}>添加笔记</button>}
        </Empty>)}
      </>}
    </div>
    <div className="detail-tags">{d.tags.map(t=><Tag key={t} tag={t} choose={t=>{onClose();a.chooseTag(t)}}/>)}</div>
    <div className="reading-actions">
      <button className="btn" onClick={()=>a.folder(d.id)} title={d.folder}><FolderOpen/>打开文件夹</button>
      {d.url && <a className="btn" href={d.url} target="_blank" rel="noreferrer"><ArrowUpRight/>原链接</a>}
      <div className="spacer"/>
      {d.trashed?<button className="btn primary" onClick={()=>a.trash(d)}><ArchiveRestore/>恢复收藏</button>:
        busy(d.status)?<button className="btn" onClick={()=>a.stop(d.id)}><Square/>停止处理</button>:
        <button className="btn subtle" onClick={()=>a.retry(d)}><RefreshCw/>{d.analyzed?'重新分析':'补充并分析'}</button>}
    </div>
    </article>
  </Dialog>
}
