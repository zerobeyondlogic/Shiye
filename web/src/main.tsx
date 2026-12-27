import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { ArchiveRestore, Bookmark, ClipboardCheck, Clock3, FolderDown, Inbox, LoaderCircle,
 Plus, Search, SearchX, Star, Trash2, WifiOff, X } from 'lucide-react';
import { api,busy,codexNames,compare,explain,kinds,persist,post,splitTags,store,
 type ActionFn,type Added,type CardData,type CodexState,type Collection,type LibrarySnapshot,type Mode,type PageKey,type Settings,type Sort,type Theme,type Toast } from './model';
import { Item, Timeline, type CardActions } from './cards';
import { AddDialog,EditDialog,RetryDialog,Welcome,type NewDraft } from './forms';
import { Detail } from './detail';
import { SettingsDialog } from './settings';
import { UsageDialog } from './usage';
import { CollectionPicker, CollectionsView, changeMembership } from './collections';
import { Masthead,Toolbar,Group,filterBy,pages,type Filter } from './nav';
import { Empty, IconButton, ToastView, type Notice } from './ui';
import './style.css';

function App(){
  const [items,setItems] = useState<CardData[]>([]), [loaded,setLoaded]=useState(false);
  const [settings,setSettings]=useState<Settings>(), [codex,setCodex]=useState<CodexState>('checking');
  const [revision,setVersion]=useState(0), [offline,setOffline]=useState(false);
  const latest = useRef(0);
  const [page,setPage]=useState<PageKey>('all');
  const [collections,setCollections]=useState<Collection[]>([]);
  const [collectionId,setCollectionId]=useState('');
  const [projectKind,setProjectKind]=useState<PageKey>('all');
  const [organize,setOrganize]=useState<{id:string;ids:string[]}>();
  const current=page==='collections'?collections.find(c=>c.id===collectionId):undefined;
  const overview=page==='collections'&&!current;
  const [tag,filterTag]=useState(''), [filter,setFilter]=useState<Filter>('any');
  const [sort,sortBy]=useState<Sort>(()=>store('sort','new'));
  const [mode,display]=useState<Mode>(()=>store('mode','grid'));
  const [theme,changeTheme]=useState<Theme>(()=>store('theme','system'));
  const [systemDark,system]=useState(()=>matchMedia('(prefers-color-scheme: dark)').matches);
  const dark=theme==='dark'||(theme==='system'&&systemDark);
  const paperTheme={dark,setTheme:selectTheme};
  function selectTheme(value:Theme){
    changeTheme(value);
    api<Settings>('/settings','PATCH',{theme:value}).then(setSettings).catch(e=>toast(explain(e)));
  }
  const [showSearch,visibleSearch]=useState(false);
  const focusSearch=()=>{visibleSearch(true);search.current?.focus();search.current?.select()};
  const [query,setQuery]=useState(''), [matches,setMatches]=useState<Record<string,string>>({});
  const [searching,setSearching]=useState(false);
  const [limit,setLimit]=useState(60);
  const [notice,notify]=useState<Notice>();
  const [draft,add]=useState<NewDraft>();
  const [view,setView]=useState<{id:string;tab?:string}>();
  const [edit,setEdit]=useState<CardData>(),[retry,setRetry]=useState<CardData>();
  const [preferences,manage]=useState(false);
  const [showUsage,usage]=useState(false);
  const [drag,setDrag]=useState(false);
  const search = useRef<HTMLInputElement>(null);
  useLayoutEffect(()=>{if(showSearch){search.current?.focus();search.current?.select()}},[showSearch]);
  const noticeTimer=useRef(0);
  const toast:Toast=useCallback((message,action,click)=>{
    window.clearTimeout(noticeTimer.current);
    notify({message,action,click,id:Date.now()});
    noticeTimer.current=window.setTimeout(()=>notify(undefined),action?6500:3800);
  },[]);
  const sync=useCallback(async(force=false)=>{
    try {
      if(!force && latest.current && (await api<{revision:number}>('/ping')).revision===latest.current){setOffline(false);return}
      const [lib,prefs]=await Promise.all([api<LibrarySnapshot>('/library'),api<Settings>('/settings')]);
      if(lib.revision>=latest.current){
        latest.current=lib.revision;setItems(lib.items);setVersion(lib.revision);setSettings(prefs);
        setCollections(lib.collections||[]);
        if(prefs.theme)changeTheme(prefs.theme);
      }
      setOffline(false);setLoaded(true);
    } catch {setOffline(true)}
  },[]);
  const checkCodex=useCallback((force=true)=>{
    setCodex('checking');
    api<{status:CodexState}>('/codex?force='+force).then(r=>setCodex(r.status)).catch(()=>setCodex('unknown'));
  },[]);
  const act:ActionFn=useCallback(async(work,success)=>{
    try{await work();if(success)toast(success);await sync(true);return true}
    catch(e){toast(explain(e));return false}
  },[toast,sync]);
  useEffect(()=>{sync(true)},[sync]);
  useEffect(()=>{if(settings?.analysis.provider==='codex')checkCodex(false)},[checkCodex,settings?.analysis.provider]);
  const active = useMemo(()=>items.filter(i=>!i.trashed),[items]);
  const membership=useMemo(()=>{
    const map=new Map<string,string[]>();
    for(const c of collections)for(const id of c.itemIds){
      if(!map.has(id))map.set(id,[]);
      map.get(id)!.push(c.id);
    }
    return map;
  },[collections]);
  const members=useMemo(()=>current?new Set(current.itemIds):null,[current]);
  const scope=useMemo(()=>members?active.filter(i=>members.has(i.id)):active,[members,active]);
  const pending = active.filter(i=>busy(i.status)).length;
  useEffect(()=>{
    let refreshing=false;
    const update=async ()=>{if(!refreshing&&!document.hidden){refreshing=true;await sync();refreshing=false}};
    const timer=window.setInterval(update,pending?1200:3800);
    window.addEventListener('focus',update);document.addEventListener('visibilitychange',update);
    return ()=>{clearInterval(timer);window.removeEventListener('focus',update);document.removeEventListener('visibilitychange',update)};
  },[pending,sync]);
  useEffect(()=>{
    const media=matchMedia('(prefers-color-scheme: dark)');
    const apply=()=>system(media.matches);
    media.addEventListener('change',apply);
    return ()=>media.removeEventListener('change',apply);
  },[]);
  useEffect(()=>{
    document.documentElement.dataset.theme=dark?'dark':'light';
    persist('theme',theme);
    const host=window as Window & { chrome?:{ webview?:{postMessage:(value:string)=>void} } };
    host.chrome?.webview?.postMessage(dark?'theme-dark':'theme-light');
  },[theme,dark]);
  useEffect(()=>{persist('mode',mode);persist('sort',sort)},[mode,sort]);
  const trimmed=query.trim();
  useEffect(()=>{
    if(!trimmed||overview){setSearching(false);setMatches({});return}
    const ac=new AbortController();
    setSearching(true);
    const t=setTimeout(()=>api<Record<string,string>>('/search?q='+encodeURIComponent(trimmed),'GET',undefined,ac.signal)
      .then(out=>{setMatches(out);setSearching(false)})
      .catch(e=>{if(!ac.signal.aborted){toast(explain(e));setSearching(false)}}),150);
    return ()=>{ac.abort();clearTimeout(t)};
  },[trimmed,revision,toast,overview]);
  useEffect(()=>{
    setLimit(60);window.scrollTo(0,0);
  },[page,collectionId,projectKind,tag,filter,trimmed,sort]);
  const clearFilters=()=>{setQuery('');filterTag('');setFilter('any');setProjectKind('all')};
  const locationFor=(key:PageKey,id?:string)=>key==='collections'?(id?'#collection/'+id:'#collections'):location.pathname;
  const go=(key:PageKey,id?:string)=>{
    setPage(key);setCollectionId(id||'');setView(undefined);
    history.replaceState(null,'',locationFor(key,id));
    clearFilters();visibleSearch(false);window.scrollTo(0,0);
  };
  const selectCollection=(id?:string)=>go('collections',id);
  const chooseTag=(value:string)=>{if(!current)go('all');filterTag(tag===value?'':value)};
  const closeHash=()=>{if(location.hash)history.replaceState(null,'',locationFor(page,current?.id))};
  const dismiss=()=>{closeHash();setView(undefined)};
  const closeAdd=()=>{closeHash();add(undefined)};
  const open=(id:string,tab?:string)=>{
    history.replaceState(null,'','#item/'+id);setView({id,tab});
  };
  const openDraft=(value:NewDraft)=>{add(value);setDrag(false)};
  useEffect(()=>{
    const onHash=()=>{
      const hash=location.hash.slice(1);
      if(hash.startsWith('item/')){
        add(undefined);setView({id:hash.slice(5)});
      } else if(hash==='collections'||/^collection\/[a-f0-9]{12}$/.test(hash)){
        add(undefined);selectCollection(hash.split('/')[1]);
      } else if(hash==='add' || hash.startsWith('add?')){
        const params=new URLSearchParams(hash.split('?')[1]||'');
        setView(undefined);openDraft({content:params.get('content')||params.get('url')||'',clip:params.get('source')==='clipper'});
        history.replaceState(null,'',location.pathname);
      }else setView(undefined);
    };
    onHash();window.addEventListener('hashchange',onHash);
    return ()=>window.removeEventListener('hashchange',onHash);
  },[]);
  useEffect(()=>{
    const blocked = ()=>!!document.querySelector('dialog[open]');
    const key=(e:KeyboardEvent)=>{
      if(blocked())return;
      if((e.ctrlKey||e.metaKey) && e.key.toLowerCase()==='k'){e.preventDefault();focusSearch()}
      else if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='n'){e.preventDefault();openDraft({content:''})}
      else if(e.key==='Escape'){setQuery('');visibleSearch(false);search.current?.blur()}
      else if(e.key==='/' && !(e.target as HTMLElement).matches('textarea,input')){e.preventDefault();focusSearch()}
    };
    const paste=(e:ClipboardEvent)=>{
      if(blocked() || (e.target as HTMLElement).closest('input,textarea,[contenteditable]'))return;
      const text=e.clipboardData?.getData('text/plain');
      if(text?.trim()){e.preventDefault();openDraft({content:text})}
    };
    let counter=0;
    const enter=(e:DragEvent)=>{e.preventDefault();if(!blocked()){counter++;setDrag(true)}};
    const leave=()=>{counter=Math.max(0,counter-1);if(!counter)setDrag(false)};
    const over=(e:DragEvent)=>{if(!blocked())e.preventDefault()};
    const drop=async(e:DragEvent)=>{
      counter=0;setDrag(false);
      if(blocked())return;
      e.preventDefault();
      const dt=e.dataTransfer;
      if(dt?.files.length){
        const f=dt.files[0];
        if(!/\.(txt|md|url)$/i.test(f.name)||f.size>1200000){toast('请拖入文字、链接、TXT、MD 或网页快捷方式。');return}
        let content=await f.text();
        if(/\.url$/i.test(f.name))content=content.match(/^URL=(.*)$/mi)?.[1]||'';
        if(content.trim())openDraft({content});
      }else{
        const text=dt?.getData('text/plain') || dt?.getData('text/uri-list');
        if(text?.trim())openDraft({content:text});
      }
    };
    window.addEventListener('keydown',key);window.addEventListener('paste',paste);
    window.addEventListener('dragenter',enter);window.addEventListener('dragleave',leave);
    window.addEventListener('dragover',over);window.addEventListener('drop',drop);
    return ()=>{window.removeEventListener('keydown',key);window.removeEventListener('paste',paste);
      window.removeEventListener('dragenter',enter);window.removeEventListener('dragleave',leave);
      window.removeEventListener('dragover',over);window.removeEventListener('drop',drop)};
  },[toast]);
  const setPrefs=(v:boolean)=>{manage(v);if(v&&settings?.analysis.provider==='codex')checkCodex(false)};
  const provider=settings?.analysis.provider;
  const analyzerName=settings?.analysis.label||'分析服务';
  const copy=async(text:string)=>{
    try{await navigator.clipboard.writeText(text);toast('已复制到剪贴板')}catch{toast('未能复制，请手动选择内容。')}
  };
  const folder=(id?:string,repo?:number)=>{
    const url='/open'+(id?'?id='+id+(repo!=null?'&target=repo&index='+repo:''):'');
    post(url).catch(e=>toast(explain(e)));
  };
  const trash=async(item:CardData)=>{
    const endpoint='/items/'+item.id+'/';
    if(await act(()=>post(endpoint+(item.trashed?'restore':'trash')))){
      dismiss();
      if(item.trashed)toast('已恢复到全部收藏');
      else toast('已移入回收站','撤销',()=>act(()=>post(endpoint+'restore'),'已恢复收藏'));
    }
  };
  const actions:CardActions={
    open,edit:setEdit,retry:i=>{if(provider==='local'){setPrefs(true);toast('请先选择分析服务')}else setRetry(i)},chooseTag,trash,copy,folder,
    organize:id=>setOrganize({id,ids:membership.get(id)||[]}),selectCollection,
    canRemove:id=>!!members?.has(id),
    removeFromCollection:async id=>{
      if(!current||!members?.has(id))return;
      if(await act(()=>changeMembership([id],[],[current.id]))){
        dismiss();
        toast('已从收藏夹移出','撤销',()=>act(()=>changeMembership([id],[current.id]),'已放回收藏夹'));
      }
    },
    unlink:async(id,other)=>{
      const url='/items/'+id+'/references/'+other+'?hidden=';
      if(await act(()=>post(url+'true')))toast('已取消双向关联','撤销',()=>act(()=>post(url+'false'),'已恢复关联'));
    },
    star:i=>act(()=>api('/items/'+i.id,'PATCH',{starred:!i.starred}),i.starred?'已取消星标':'已加星标'),
    stop:id=>act(()=>post('/items/'+id+'/stop'),'已停止处理，内容已保留'),
  };
  const onAdded=async (out:Added[],ids:string[]=[])=>{
    const target=current&&ids.includes(current.id)?current.id:ids.length===1?ids[0]:undefined;
    closeAdd();dismiss();if(target)selectCollection(target);else go('all');
    await sync(true);
    const added=out.filter(i=>!i.duplicate).length;
    if(out.length===1){
      const item=out[0];
      if(item.duplicate && !item.enriched && !item.restored) {
        if(ids.length)toast('已归入所选收藏夹，沿用原记录','查看',()=>open(item.id));
        else {open(item.id);toast('已在收藏库中，已打开原记录')}
        return;
      }
      toast(item.enriched?'已补充原文，重新加入队列':item.restored?'已从回收站恢复':'已收藏，正在后台处理','查看',()=>open(item.id));
    }else toast(`新增 ${added} 条，已有 ${out.length-added} 条`,'查看队列',()=>go('tasks'));
  };
  const tags=useMemo(()=>splitTags(scope),[scope]);
  const taskList = active.filter(i=>busy(i.status) || i.status==='failed' || i.status==='attention');
  const counts:Record<string,number>={all:scope.length,star:active.filter(i=>i.starred).length,tasks:taskList.length,trash:items.length-active.length};
  for(const key of Object.keys(kinds))counts[key]=scope.filter(i=>i.kind===key).length;
  const shown = useMemo(()=>items.filter(i=>{
    if(page==='trash' ? !i.trashed : i.trashed)return false;
    if(members&&(!members.has(i.id)||(projectKind!=='all'&&projectKind!==i.kind)))return false;
    if(page==='star'&&!i.starred)return false;
    if(page in kinds && i.kind!==page)return false;
    if(page==='tasks'&&!(busy(i.status)||i.status==='failed'||i.status==='attention'))return false;
    return (!tag||i.tags.includes(tag)) && (!trimmed||Object.hasOwn(matches,i.id)) && filterBy(filter,i);
  }).sort((a,b)=>compare(page==='timeline'||page==='tasks'?'new':sort,a,b)),[items,page,tag,trimmed,matches,filter,sort,members,projectKind]);
  const currentItem=view?items.find(x=>x.id===view.id):undefined;
  const common={actions,query:trimmed,matches,tag};
  const filtered=!!trimmed || filter!=='any' || !!tag || projectKind!=='all';
  const welcome = !active.length && !filtered && page==='all';
  function content(){
    if(!loaded)return offline?<Empty title="本地服务未启动" note="打开桌面上的拾页后，收藏库会重新连接。" icon={WifiOff}/>:
      <div className="splash"><LoaderCircle size={27} className="spin"/></div>;
    if(overview||current?.itemIds.length===0)return null;
    if(welcome)return <Welcome onAdd={openDraft} onAdded={onAdded} auto={settings?.autoAnalyze!==false}
      analyzer={analyzerName} configure={()=>setPrefs(true)} toast={toast}/>;
    if(!shown.length){
      if(filtered)return <Empty icon={SearchX} title="没有匹配的收藏" note="可修改关键词或清除筛选条件。">
        <button className="btn subtle" onClick={clearFilters}>清除筛选</button></Empty>;
      if(page==='star')return <Empty icon={Star} title="暂无星标收藏" note="点击收藏旁的星标即可添加。"/>;
      if(page==='trash')return <Empty icon={Trash2} title="回收站为空" note="移入回收站的收藏可恢复。"/>;
      if(page==='tasks')return <Empty icon={ClipboardCheck} title="暂无待处理任务" note="新收藏会自动加入队列。"/>;
      return <Empty icon={page==='timeline'?Clock3:Bookmark} title={page==='timeline'?'暂无收藏记录':'此分类暂无收藏'} note="支持链接、帖子和文字。">
        <button className="btn subtle" onClick={()=>openDraft({content:''})}><Plus/>添加收藏</button></Empty>;
    }
    if(page==='timeline')return <Timeline items={shown} {...common}/>;
    if(page==='tasks'){
      const now=shown.filter(i=>busy(i.status)&&i.status!=='queued'),queue=shown.filter(i=>i.status==='queued').reverse(),errors=shown.filter(i=>!busy(i.status));
      return <>{([['正在处理',now],['等待处理',queue],['需要检查',errors]] as [string,CardData[]][]).map(([title,list])=>
        <Group key={title} title={title} count={list.length}>{list.map(i=><Item key={i.id} item={i} mode="list" task {...common}/>)}</Group>)}</>
    }
    return <>
      {page==='trash'&&<p className="trash-hint"><ArchiveRestore size={16}/>回收站不会自动清空，本地文件保留在原目录。</p>}
      <div className={'entries '+mode}>{shown.slice(0,limit).map(i=><Item item={i} key={i.id} mode={mode} {...common}/>)}</div>
      {limit<shown.length&&<button className="btn load-more" onClick={()=>setLimit(limit+60)}>显示更多收藏</button>}
    </>;
  }
  const fixed=page==='timeline'||page==='tasks';
  return <div className={'frame '+((overview||(!fixed&&mode==='grid'&&!welcome))?'shelf':'column')}>
    <Masthead page={page} go={go} settings={()=>setPrefs(true)} showUsage={()=>usage(true)} add={()=>openDraft({content:''})} folder={()=>folder()} theme={paperTheme}
      queued={taskList.length} search={()=>showSearch&&document.activeElement===search.current?visibleSearch(false):focusSearch()}/>
    {offline && <div className="offline"><WifiOff size={16}/>与本地服务断开连接<button onClick={()=>sync(true)}>重连</button></div>}
    {(showSearch||query)&&<div className="search search-main">
      {searching?<LoaderCircle size={18} className="spin"/>:<Search size={18}/>}
      <input aria-label={overview?'搜索收藏夹':'搜索收藏'} ref={search} value={query} maxLength={200}
        placeholder={overview?'搜索收藏夹名称':current?'在当前收藏夹内搜索':'搜索标题、标签、正文或报告'} onChange={e=>setQuery(e.target.value)}/>
      {query&&<button className="inline" onClick={()=>{setQuery('');search.current?.focus()}}>清空搜索</button>}
      <IconButton icon={X} size={18} label="关闭搜索" onClick={()=>{setQuery('');visibleSearch(false)}}/>
    </div>}
    <main className="workspace">
      {loaded&&page==='collections'&&<CollectionsView folders={collections} items={active} current={current} query={trimmed} select={selectCollection}
        add={()=>openDraft({content:''})} clear={clearFilters} refresh={()=>sync(true)} toast={toast}/>}
      {loaded&&!welcome&&!overview&&current?.itemIds.length!==0&&<Toolbar title={current?(trimmed?'搜索结果':projectKind==='all'?'全部内容':pages[projectKind]):
        trimmed&&page==='all'?'搜索结果':page==='all'&&sort!=='new'?'全部收藏':pages[page]} count={shown.length}
        mode={mode} setMode={display} sort={sort} setSort={sortBy} page={current?projectKind:page} go={current?setProjectKind:go} tags={tags} chooseTag={chooseTag} counts={counts}
        filter={filter} setFilter={setFilter} fixed={fixed} tag={tag} removeTag={()=>filterTag('')}/>}
      {content()}
    </main>
    <footer className="colophon">
      <button onClick={()=>folder()}>本地文件夹</button>
      <button onClick={()=>go('trash')}>回收站</button>
      <button onClick={()=>setPrefs(true)}>设置</button>
      <button onClick={()=>usage(true)}>用量统计</button>
      <div className="spacer"/><button onClick={()=>setPrefs(true)}>{provider==='codex'?codexNames[codex]:analyzerName}</button>
    </footer>
    {view && currentItem && <Detail key={view.id} item={currentItem} initial={view.tab||'report'} revision={revision} paperTheme={paperTheme} actions={actions} onClose={dismiss}/>}
    {view && !currentItem && loaded && <div className="missing-item"><Inbox size={16}/>未找到收藏 <button className="inline" onClick={dismiss}>关闭</button></div>}
    {draft && <AddDialog draft={draft} onClose={closeAdd} onAdded={onAdded} toast={toast} settings={settings}
      folders={collections} current={current?.id} refresh={()=>sync(true)}/>}
    {organize&&<CollectionPicker folders={collections} ids={organize.ids} refresh={()=>sync(true)} onClose={()=>setOrganize(undefined)}
      onApply={async(ids,initial)=>{
        const add=ids.filter(id=>!initial.includes(id)),remove=initial.filter(id=>!ids.includes(id));
        if(!add.length&&!remove.length)return;
        await changeMembership([organize.id],add,remove);
        await sync(true);toast('已更新收藏夹');
      }}/>}
    {edit && <EditDialog item={edit} onClose={()=>setEdit(undefined)} act={act}/>}
    {retry && <RetryDialog item={retry} onClose={()=>setRetry(undefined)} act={act} analyzer={analyzerName}/>}
    {preferences && settings && <SettingsDialog settings={settings} setSettings={setSettings} onClose={()=>setPrefs(false)}
      openFolder={()=>folder()} checkCodex={checkCodex} codex={codex} theme={theme} setTheme={selectTheme} toast={toast} showUsage={()=>usage(true)}
      importFile={()=>{setPrefs(false);openDraft({content:'',file:true})}}/>}
    {showUsage&&<UsageDialog revision={revision} onClose={()=>usage(false)}/>}
    {notice && <ToastView current={notice} clear={()=>notify(undefined)}/>}
    {drag && <div className="drag-layer"><div><FolderDown size={54}/><h2>松开以添加收藏</h2><p>链接、分享文案、文字或文本文件</p></div></div>}
  </div>
}
createRoot(document.getElementById('root')!).render(<App/>);
