import { useState, useMemo, useEffect } from 'react';
import { ArchiveRestore, ArrowUpRight, CalendarDays, Copy, Ellipsis, ExternalLink,
  FolderMinus, FolderOpen, FolderPlus, GitFork, Link2, Pencil, RefreshCw, Square, Star, Trash2 } from 'lucide-react';
import { busy, dayName, formatDay, fullTime, hasCode, kinds, shortDate, time, type CardData, type Mode } from './model';
import { IconButton, Mark, Pill, Popover } from './ui';

export type CardActions = {
  open:(id:string,tab?:string)=>void;
  unlink:(id:string,other:string)=>void;
  chooseTag:(tag:string)=>void;
  edit:(item:CardData)=>void;
  organize:(id:string)=>void;
  selectCollection:(id:string)=>void;
  canRemove:(id:string)=>boolean;
  removeFromCollection:(id:string)=>void;
  star:(item:CardData)=>void;
  trash:(item:CardData)=>void;
  folder:(id:string,repo?:number)=>void;
  retry:(item:CardData)=>void;
  stop:(id:string)=>void;
  copy:(url:string)=>void;
};
export function StarButton({item,actions}:{item:CardData;actions:CardActions}) {
  return <IconButton label={item.starred?'取消星标':'添加星标'} icon={Star} onClick={e=>{e.stopPropagation();actions.star(item)}}
     className={item.starred?'starred':''} aria-pressed={item.starred}/>;
}

export function CardMenu({item:i,actions:a}:{item:CardData;actions:CardActions}){
  return <Popover label="更多操作" button={<Ellipsis size={19}/>} className="icon-button">{close=>
    <div className="menu" onClick={close}>
      {!i.trashed&&<>
        <button onClick={()=>a.organize(i.id)}><FolderPlus/>加入收藏夹</button>
        {a.canRemove(i.id)&&<button onClick={()=>a.removeFromCollection(i.id)}><FolderMinus/>从此收藏夹移出</button>}
        <hr/>
      </>}
      {i.url && <a href={i.url} target="_blank" rel="noreferrer"><ExternalLink/>打开原链接</a>}
      {i.url && <button onClick={()=>a.copy(i.url)}><Copy/>复制链接</button>}
      <button onClick={()=>a.folder(i.id)}><FolderOpen/>打开本地目录</button>
      {hasCode(i)&&<button onClick={()=>i.repos.length>1?a.open(i.id,'code'):a.folder(i.id,i.repos.findIndex(r=>r.commit))}><GitFork/>{i.repos.length>1?'查看关联仓库':'打开本地源码'}</button>}
      <hr/>
      {!i.trashed && <>
        <button onClick={()=>a.edit(i)}><Pencil/>编辑收藏</button>
        {busy(i.status) ? <button onClick={()=>a.stop(i.id)}><Square/>停止处理</button> :
         <button onClick={()=>a.retry(i)}><RefreshCw/>{i.analyzed?'重新分析':'补充资料并分析'}</button>}
      </>}
      {i.trashed ? <button onClick={()=>a.trash(i)}><ArchiveRestore/>恢复收藏</button> :
       <button className="danger-text" onClick={()=>a.trash(i)}><Trash2/>移入回收站</button>}
    </div>}
  </Popover>
}


function Excerpt({item}:{item:CardData}){
  const finding=(item.kind==='text'||item.kind==='post')&&item.finding;
  return <div className={'cover excerpt '+(finding?'fact':'frontispiece')} aria-hidden="true">
    {finding?<div className="fact-content">
      <p>{finding}</p>
      <small>{item.author|| (item.url?item.host:formatDay(item.created))}</small>
    </div>:<div className="cover-title">
      <span>{kinds[item.kind].name}</span>
      <strong>{item.repos[0]?.name || item.host}</strong>
      <small>{item.tags.slice(0,2).join('　')||formatDay(item.created)}</small>
    </div>}
  </div>
}
function Cover({item}:{item:CardData}){
  const [failed,setFailed]=useState(false);
  if(item.cover&&!failed)return <div className={'cover picture '+(item.host==='github.com'?'git-cover':'')+(item.pdfFile?' pdf-cover':'')}>
    <img src={'/api/items/'+item.id+'/cover'} alt="" loading="lazy" onError={()=>setFailed(true)}/></div>;
  return <Excerpt item={item}/>;
}

type Common = {actions:CardActions;query:string;matches:Record<string,string>; tag:string};
type ItemProps = Common & { item:CardData;mode:Mode;timeline?:boolean;task?:boolean };
export function Item({item:i,actions:a,mode,query,matches,timeline,task}:ItemProps) {
  const busyNow=busy(i.status);
  const terms=query.trim().toLowerCase().split(/\s+/);
  const quotedSource=i.kind==='post'||i.kind==='text';
  const snippet=quotedSource||!query.trim()||terms.every(t=>(i.title+' '+i.summary+' '+i.host).toLowerCase().includes(t))?'':matches[i.id];
  const note=snippet||(task&&i.issues.length>0?i.issues[0]:i.summary||i.note||(busyNow?'':i.issues[0]));
  const repo=hasCode(i);
  return <article className={`entry ${mode} ${busyNow?'in-progress':''}`} data-id={i.id}>
    <button className="card-hit" aria-label={'查看 '+i.title} onClick={()=>a.open(i.id)}/>
    <Cover item={i}/>
    <div className="entry-body">
      <div className="entry-meta">
        <span>{kinds[i.kind].name}</span>
        {i.url&&<span className="host" title={i.url}>{i.host}</span>}
        <time title={fullTime(i.created)}>{timeline?time(i.created):shortDate(i.trashed||i.created)}</time>
      </div>
      <h2 title={i.title}><Mark query={query} value={i.title}/></h2>
      {note&&<p className="description"><Mark query={query} value={note}/></p>}
      <div className="entry-footer">
        {busyNow || i.status==='failed' || i.status==='attention' || i.status==='saved' ?
          <button className="status-link" onClick={()=>a.open(i.id)}><Pill stage={i.status}/></button> :
          i.hasReport&&<button className="report-link" onClick={()=>a.open(i.id)}>查看报告<ArrowUpRight size={14}/></button>}
        {repo&&!busyNow&&!task&&<button className="source-link" onClick={()=>a.open(i.id,'code')}>本地源码{i.repos.filter(r=>r.commit).length>1?' · '+i.repos.filter(r=>r.commit).length:''}</button>}
        {task&&!busyNow&&<button className="retry-link" onClick={()=>a.retry(i)}>重试</button>}
        {task&&busyNow&&<button className="stop-link" onClick={()=>a.stop(i.id)}>停止</button>}
        <div className="spacer"/>
        {!i.trashed?<StarButton item={i} actions={a}/>:<IconButton icon={ArchiveRestore} label="恢复收藏" onClick={()=>a.trash(i)}/>}
        <CardMenu item={i} actions={a}/>
      </div>
    </div>
  </article>
}

export function Timeline({items,...common}:Common & {items:CardData[]}){
  const [limit,setLimit]=useState(60);
  const [month,setMonth]=useState('');
  const months=useMemo(()=>{
    const m=new Map<string,number>();
    for(const i of items){const s=formatDay(i.created).slice(0,7);m.set(s,(m.get(s)||0)+1)}
    return Array.from(m);
  },[items]);
  useEffect(()=>{if(month&&!months.some(([m])=>m===month))setMonth('')},[months,month]);
  const filtered=month?items.filter(i=>formatDay(i.created).startsWith(month)):items;
  const groups=new Map<string,CardData[]>();
  for (const i of filtered.slice(0,limit)){
    const day=formatDay(i.created); if(!groups.has(day))groups.set(day,[]);
    groups.get(day)!.push(i);
  }
  return <div className="timeline-wrap">
    <label className="months"><CalendarDays size={16}/>
      <select aria-label="按月查看" value={month} onChange={e=>{setMonth(e.target.value);setLimit(60)}}>
        <option value="">全部月份</option>
        {months.map(([m,n])=><option key={m} value={m}>{m.replace('-',' 年 ')} 月　{n} 条</option>)}
      </select>
    </label>
    <div className="timeline">{Array.from(groups).map(([day,group])=>
      <section key={day} className="day-group">
        <h3>{new Date(day+'T12:00').toLocaleDateString('zh-CN',{year:'numeric',month:'long',day:'numeric'})}<span>{dayName(day)}</span></h3>
        <div className="entries list">{group.map(i=><Item key={i.id} item={i} mode="list" timeline {...common}/>)}</div>
      </section>)}
      {limit<filtered.length&&<button className="load-more btn" onClick={()=>setLimit(limit+60)}>加载更早的收藏</button>}
    </div>
  </div>
}

export function SourceLine({url}:{url:string}) {
  return <a href={url} className="original" target="_blank" rel="noreferrer" title={url}><Link2 size={15}/><span>{url}</span><ArrowUpRight size={15}/></a>
}
