import { useMemo, useState} from 'react';
import {ArrowLeft, Check, ChevronRight, Copy, Ellipsis, Folder, FolderPlus, ListPlus, LoaderCircle, Pencil, Plus, Search, SearchX, Trash2} from 'lucide-react';
import {api, explain, kinds, post, type CardData, type Collection, type CollectionLabel, type Toast} from './model';
import {Dialog, Empty, KindIcon, Popover} from './ui';

export type Refresh = ()=>Promise<void>;
type End = {onClose:()=>void};
type CreateProps = End & {current?:CollectionLabel;onSaved:(folder:CollectionLabel)=>Promise<void>};

function NameDialog({current,onSaved,onClose}:CreateProps){
  const [name,setName]=useState(current?.name||'');
  const [error,fail]=useState(''), [saving,save]=useState(false);
  const submit=async()=>{
    if(saving||!name.trim())return;
    save(true);fail('');
    try {
      const next=await api<CollectionLabel>(current?'/collections/'+current.id:'/collections',current?'PATCH':'POST',{name});
      await onSaved(next);onClose();
    }catch(e){fail(explain(e));save(false)}
  };
  return <Dialog title={current?'重命名收藏夹':'新建收藏夹'} className="collection-name" onClose={onClose}
    footer={<><button className="btn ghost" onClick={onClose}>取消</button>
      <button className="btn primary" onClick={submit} disabled={saving||!name.trim()||name.trim()===current?.name}>
        {saving?<LoaderCircle className="spin"/>:null}{current?'保存':'创建'}
      </button></>}>
    <div className="form-stack">
      <label className="field-label">收藏夹名称
        <input className="field" value={name} placeholder="输入项目名称" maxLength={64} autoFocus
          onFocus={e=>e.target.select()} onChange={e=>{setName(e.target.value);fail('')}}
          onKeyDown={e=>{if(e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();submit()}}}/>
      </label>
      {error&&<p role="alert" className="error-text">{error}</p>}
    </div>
  </Dialog>
}

function RemoveDialog({folder,onDeleted,onClose}:End & {folder:Collection;onDeleted:()=>Promise<void>}){
  const [saving,save]=useState(false),[error,fail]=useState('');
  const submit=async()=>{
    if(saving)return;
    save(true);
    try{await api('/collections/'+folder.id,'DELETE');await onDeleted();onClose()}
    catch(e){fail(explain(e));save(false)}
  };
  return <Dialog title="删除收藏夹" className="collection-name" onClose={onClose}
    footer={<><button className="btn ghost" onClick={onClose}>取消</button>
      <button className="btn primary" disabled={saving} onClick={submit}>确认删除</button></>}>
    <div className="form-stack">
      <p className="collection-question">删除「{folder.name}」？原收藏、报告和本地文件都会保留。</p>
      {error&&<p role="alert" className="error-text">{error}</p>}
    </div>
  </Dialog>
}

const fold=(s:string)=>s.normalize('NFKC').toLowerCase().trim();
const toggle=(ids:string[],id:string)=>ids.includes(id)?ids.filter(s=>s!==id):[...ids,id];
export function changeMembership(itemIds:string[],add:string[],remove:string[]=[]){
  return post<{changed:number}>('/collections/members',{itemIds,add,remove});
}

type PickerProps=End & {
  folders:Collection[];ids:string[];refresh:Refresh;
  onApply:(ids:string[],initial:string[])=>Promise<void>;
};
export function CollectionPicker({folders,ids,onApply,refresh,onClose}:PickerProps){
  const [initial]=useState(ids);
  const [picked,select]=useState(ids);
  const [query,search]=useState('');
  const [creating,create]=useState(false),[saving,save]=useState(false);
  const [error,fail]=useState('');
  const choices=folders.filter(c=>fold(c.name).includes(fold(query)));
  const visible=picked.filter(id=>folders.some(f=>f.id===id));
  const submit=async()=>{
    if(saving)return;
    save(true);
    try{await onApply(visible,initial.filter(id=>folders.some(f=>f.id===id)));onClose()}
    catch(e){fail(explain(e));save(false)}
  };
  return <>
    <Dialog title="加入收藏夹" className="collection-picker" onClose={onClose}
      footer={<><button className="inline" onClick={()=>create(true)}><FolderPlus size={16}/>新建收藏夹</button>
        <div className="spacer"/><button className="btn ghost" onClick={onClose}>取消</button>
        <button className="btn primary" disabled={saving} onClick={submit}>完成</button></>}>
      <div className="picker-panel">
        {folders.length>6&&<label className="search"><Search size={16}/><input aria-label="搜索收藏夹" placeholder="搜索收藏夹" value={query} onChange={e=>search(e.target.value)}/></label>}
        {!choices.length&&<p className="picker-empty">{folders.length?'没有匹配的收藏夹':'暂无收藏夹'}</p>}
        {choices.map(c=><label key={c.id} className="pick-row">
          <Folder size={17}/><span className="pick-title">{c.name}</span><small>{c.itemIds.length} 条</small>
          <input type="checkbox" aria-label={c.name} checked={picked.includes(c.id)} onChange={()=>select(toggle(picked,c.id))}/>
        </label>)}
        {error&&<p role="alert" className="error-text">{error}</p>}
      </div>
    </Dialog>
    {creating&&<NameDialog onClose={()=>create(false)} onSaved={async folder=>{
      await refresh();select(prev=>[...prev,folder.id]);search('');
    }}/>}
  </>
}

export function CollectionField({folders,ids,change,refresh}:{
  folders:Collection[];ids:string[];change:(ids:string[])=>void;refresh:Refresh
}){
  const [open,set]=useState(false);
  const selected=folders.filter(f=>ids.includes(f.id));
  const text=selected.length?selected.map(c=>c.name).join('、'):'未选择';
  return <>
    <button type="button" className="collection-field" aria-label="选择收藏夹" onClick={()=>set(true)}>
      <Folder size={16}/>收藏夹<span className={selected.length?'chosen':''} title={text}>{text}</span><ChevronRight size={15}/>
    </button>
    {open&&<CollectionPicker folders={folders} ids={ids} refresh={refresh} onApply={async next=>change(next)} onClose={()=>set(false)}/>}
  </>
}

function ExistingPicker({folder,items,refresh,toast,onClose}:End & {
  folder:Collection;items:CardData[];refresh:Refresh;toast:Toast
}){
  const [query,search]=useState(''),[error,fail]=useState('');
  const [picked,select]=useState<string[]>([]);
  const [saving,save]=useState(false);
  const [limit,show]=useState(80);
  const memberIds=useMemo(()=>new Set(folder.itemIds),[folder]);
  const available=useMemo(()=>items.filter(i=>!memberIds.has(i.id)),[items,memberIds]);
  const terms=fold(query).split(/\s+/);
  const choices=available.filter(i=>{
    const line=fold([i.title,i.url,i.summary,...i.tags].join(' '));
    return terms.every(word=>line.includes(word));
  });
  const selected=new Set(picked);
  const all=choices.length>0&&choices.every(i=>selected.has(i.id));
  function selectMatches(){
    for(const {id} of choices)if(all)selected.delete(id);else selected.add(id);
    select([...selected]);
  }
  const submit=async()=>{
    if(saving||!picked.length)return;
    save(true);
    try{
      const result=await changeMembership(picked,[folder.id]);
      await refresh();onClose();
      toast('已加入 '+result.changed+' 条收藏');
    }catch(e){fail(explain(e));save(false)}
  };
  return <Dialog title="添加已有收藏" className="existing-picker" onClose={onClose}
    footer={<><span className="hint">已选 {picked.length} 条</span><div className="spacer"/>
      <button className="btn ghost" onClick={onClose}>取消</button>
      <button className="btn primary" disabled={saving||!picked.length} onClick={submit}><Check/>加入收藏夹</button></>}>
    <div className="picker-panel">
      <div className="picker-sticky">
        <label className="search"><Search size={17}/>
          <input aria-label="搜索已有收藏" value={query} onChange={e=>{search(e.target.value);show(80)}} placeholder="搜索标题、链接、摘要或标签"/>
        </label>
        <div className="row select-matches"><span title={folder.name}>加入「{folder.name}」</span>
          {choices.length>0&&<button className="inline" onClick={selectMatches}>{all?'取消全选':'全选'}（{choices.length}）</button>}
        </div>
        {error&&<p role="alert" className="error-text">{error}</p>}
      </div>
      {choices.slice(0,limit).map(i=><label key={i.id} className="pick-row">
        <KindIcon kind={i.kind} size={17}/>
        <span className="pick-title">{i.title}<small>{i.host||kinds[i.kind].name}{i.tags.length?' · '+i.tags.slice(0,3).join(' / '):''}</small></span>
        <input type="checkbox" aria-label={i.title} checked={selected.has(i.id)} onChange={()=>select(toggle(picked,i.id))}/>
      </label>)}
      {!choices.length&&<p className="picker-empty">{!items.length?'收藏库为空':!available.length?'所有收藏都已加入':'没有匹配的收藏'}</p>}
      {limit<choices.length&&<button className="inline" onClick={()=>show(limit+80)}>显示更多</button>}
    </div>
  </Dialog>
}

type CollectionAction={action:'create'}|{action:'rename'|'delete'|'add';id:string};

export function CollectionsView({folders,items,current,query,select,add,clear,refresh,toast}:{
  folders:Collection[];items:CardData[];current?:Collection;query:string;select:(id?:string)=>void;
  add:()=>void;clear:()=>void;refresh:Refresh;toast:Toast;
}){
  const [dialog,show]=useState<CollectionAction>();
  const close=()=>show(undefined);
  const target=dialog&&dialog.action!=='create'?folders.find(f=>f.id===dialog.id):undefined;
  const records=useMemo(()=>new Map(items.map(i=>[i.id,i])),[items]);
  const list=(c:Collection)=>c.itemIds.map(id=>records.get(id)).filter((i):i is CardData=>!!i)
    .sort((a,b)=>b.created.localeCompare(a.created));
  const copy=async(urls:string[])=>{
    try{
      await navigator.clipboard.writeText(urls.join('\n'));
      toast('已复制 '+urls.length+' 个链接');
    }catch{toast('复制失败，请检查剪贴板权限。')}
  };
  function menu(c:Collection,entries:CardData[]){
    const urls=[...new Set(entries.map(i=>i.url).filter(Boolean))];
    return <Popover className="icon-button" label="收藏夹操作" button={<Ellipsis size={19}/>}>
      {hide=><div className="menu" onClick={hide}>
        {!current&&<button onClick={()=>show({action:'add',id:c.id})}><ListPlus/>添加已有收藏</button>}
        <button disabled={!urls.length} onClick={()=>copy(urls)}><Copy/>复制全部链接</button>
        <button onClick={()=>show({action:'rename',id:c.id})}><Pencil/>重命名</button>
        <hr/><button onClick={()=>show({action:'delete',id:c.id})}><Trash2/>删除收藏夹</button>
      </div>}
    </Popover>
  }
  const matches=folders.filter(c=>fold(c.name).includes(fold(query)));
  const create=<button className="btn subtle" onClick={()=>show({action:'create'})}><FolderPlus/>新建收藏夹</button>;
  const existing=current&&<button className="btn subtle" onClick={()=>show({action:'add',id:current.id})}><ListPlus/>添加已有收藏</button>;
  return <>
    {current?<section className="project-header">
      <button className="inline project-back" onClick={()=>select()}><ArrowLeft size={16}/>所有收藏夹</button>
      <div className="row">
        <h1>{current.name}</h1>
        {current.itemIds.length>0&&existing}
        {menu(current,list(current))}
      </div>
      {!current.itemIds.length&&<Empty icon={Folder} title="收藏夹为空" note="添加新链接，或从收藏库中选择。">
        <div className="row project-start">
          {items.length>0&&existing}
          <button className="btn primary" onClick={add}><Plus/>添加新链接</button>
        </div>
      </Empty>}
    </section>:<>
      <div className="toolbar collection-toolbar">
        <div className="heading"><h1>收藏夹</h1><span className="amount">{matches.length}</span></div>
        {folders.length>0&&create}
      </div>
      {!folders.length?<Empty title="暂无收藏夹" note="按项目整理链接和文字。" icon={Folder}>{create}</Empty>:
        !matches.length?<Empty title="没有匹配的收藏夹" note="试试其他名称。" icon={SearchX}>
          <button className="btn subtle" onClick={clear}>清除搜索</button>
        </Empty>:
        <div className="collection-grid">
          {matches.map(c=>{
            const entries=list(c);
            return <article key={c.id} className="project-folder">
              <button className="card-hit" aria-label={'打开收藏夹 '+c.name} onClick={()=>select(c.id)}/>
              <div className="project-label">
                <h2 title={c.name}>{c.name}</h2>
                {menu(c,entries)}
              </div>
              <div className="project-count">{entries.length} 条收藏</div>
              <div className="project-preview">
                {entries.length?entries.slice(0,3).map(item=><div key={item.id}>
                  <KindIcon kind={item.kind} size={15}/><span>{item.title}</span>
                </div>):<span>暂无收藏</span>}
              </div>
            </article>
          })}
        </div>}
    </>}
    {(dialog?.action==='create'||(target&&dialog?.action==='rename'))&&
      <NameDialog current={target} onClose={close} onSaved={async folder=>{
        await refresh();
        if(!target)select(folder.id);
        else toast('已重命名');
      }}/>}
    {target&&dialog?.action==='delete'&&<RemoveDialog folder={target} onClose={close} onDeleted={async()=>{
      if(current?.id===target.id)select();
      await refresh();toast('已删除收藏夹，原收藏已保留');
    }}/>}
    {target&&dialog?.action==='add'&&<ExistingPicker folder={target} items={items} toast={toast} onClose={close} refresh={async()=>{
      await refresh();if(current)clear();
    }}/>}
  </>
}
