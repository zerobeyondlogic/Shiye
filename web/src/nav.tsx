import { useState, type ReactNode } from 'react';
import { ChartNoAxesColumn,Check,ChevronDown,Ellipsis,FolderOpen,LayoutGrid,List,Moon,Plus,Search,Settings2,
  SlidersHorizontal,Sun,Trash2,X } from 'lucide-react';
import { kinds,sortLabels,type CardData,type Kind,type Mode,type PageKey,type Sort,type Theme } from './model';
import { Dialog,IconButton,Popover } from './ui';

const sections = {all:'全部',star:'星标',collections:'收藏夹',timeline:'时间线',tasks:'任务队列'} as const;
export const pages:Record<string,string>={all:'最近收藏',star:'星标收藏',collections:'收藏夹',timeline:'时间线',tasks:'任务队列',
  trash:'回收站',...Object.fromEntries(Object.entries(kinds).map(([k,v])=>[k,v.name]))};

export type PaperTheme={dark:boolean;setTheme:(t:Theme)=>void};
export function ThemeButton({dark,setTheme}:PaperTheme){
  return <IconButton label={dark?'切换到日间':'切换到夜间'} icon={dark?Sun:Moon} size={19} onClick={()=>setTheme(dark?'light':'dark')}/>;
}

export function Masthead({page,go,settings,showUsage,add,folder,theme,queued,search}:{
  page:PageKey;go:(p:PageKey)=>void;settings:()=>void;add:()=>void;folder:()=>void;
  theme:PaperTheme;queued:number;search:()=>void;showUsage:()=>void
}){
  return <header className="mast">
    <button className="brand" aria-label="拾页首页" onClick={()=>go('all')}>拾页</button>
    <nav aria-label="收藏库">
      {Object.entries(sections).map(([key,label])=>{
        const current=page===key||key==='all'&&page in kinds;
        return <button className={'nav-link '+(current?'selected':'')} aria-current={current?'page':undefined}
          title={key==='all'?'全部收藏':key==='star'?'星标收藏':label} key={key} onClick={()=>go(key as PageKey)}>
          {label}{key==='tasks'&&queued>0&&<sup>{queued}</sup>}</button>
      })}
    </nav>
    <div className="mast-tools">
      <IconButton icon={Search} label="搜索收藏 (Ctrl K)" onClick={search} size={19}/>
      <ThemeButton {...theme}/>
      <Popover className="icon-button" label="更多菜单" button={<Ellipsis size={21}/>}>
        {close=><div className="menu" onClick={close}>
          <button onClick={folder}><FolderOpen/>本地文件夹</button>
          <button onClick={()=>go('trash')}><Trash2/>回收站</button>
          <hr/><button onClick={showUsage}><ChartNoAxesColumn/>用量统计</button>
          <button onClick={settings}><Settings2/>设置</button>
        </div>}
      </Popover>
      <button className="btn primary add-main" aria-label="添加收藏" title="添加收藏 (Ctrl + N)" onClick={add}><Plus size={17}/><span>添加收藏</span></button>
    </div>
  </header>
}

export type Filter = 'any'|'code'|'report'|'issues'|'notes'|'week'|'month';
const filters:Record<Filter,string>={any:'全部状态',code:'已有本地源码',report:'已有分析报告',issues:'需要检查',notes:'写过笔记',week:'近 7 天',month:'最近 30 天'};
export function filterBy(f:Filter,i:CardData){
  switch(f){
    case 'code':return i.repos.some(r=>r.commit);
    case 'report':return i.hasReport;
    case 'issues':return i.status==='failed'||i.status==='attention';
    case 'notes':return !!i.note;
    case 'week':case 'month':return Date.now()-new Date(i.created).valueOf() < (f==='week'?7:30)*86400000;
    default:return true;
  }
}
export function Toolbar({title,count,mode,setMode,sort,setSort,filter,setFilter,fixed,tag,removeTag,page,go,counts,tags,chooseTag}:{
  title:string;count:number;mode:Mode;setMode:(m:Mode)=>void;sort:Sort;setSort:(s:Sort)=>void;
  filter:Filter;setFilter:(s:Filter)=>void;fixed:boolean;tag:string;removeTag:()=>void;
  page:PageKey;go:(p:PageKey)=>void;counts:Record<string,number>;tags:[string,number][];chooseTag:(s:string)=>void
}){
  const [showTags,setShow]=useState(false),[search,setSearch]=useState('');
  return <div className="toolbar">
    <div className="heading"><h1>{title}</h1><span className="amount">{count}</span>
      {tag&&<button className="tag-filter" onClick={removeTag}>{tag}<X size={14}/></button>}
    </div>
    <div className="view-tools">
      {(page==='all'||page in kinds) && <>
        <Popover label="内容类型" className="tool-btn" active={page in kinds} button={<>{page in kinds?kinds[page as Kind].name:'全部类型'}<ChevronDown size={14}/></>}>
          {close=><div className="menu" onClick={close}>
            {(['all',...Object.keys(kinds)] as PageKey[]).map(key=>
              <button key={key} className={key===page?'chosen':''} onClick={()=>go(key)}>{key==='all'?'全部类型':pages[key]}<small>{counts[key]||0}</small></button>)}
          </div>}
        </Popover>
        {tags.length>0&&<button className={'tool-btn '+(tag?'active':'')} onClick={()=>setShow(true)}>标签<ChevronDown size={14}/></button>}
      </>}
      <Popover label="筛选" className="tool-btn" active={filter!=='any'} button={<><SlidersHorizontal size={15}/><span>{filter==='any'?'筛选':filters[filter]}</span></>}>
        {close=><div className="menu">{(Object.keys(filters) as Filter[]).map(key=>
          <button key={key} className={key===filter?'chosen':''} onClick={()=>{setFilter(key);close()}}>
            {filters[key]}{key===filter&&<Check/>}
          </button>)}</div>}
      </Popover>
      {!fixed && <>
        <Popover className="tool-btn sort" label="排序" button={<>{sortLabels[sort]}<ChevronDown size={14}/></>}>
          {close=><div className="menu">{(Object.keys(sortLabels) as Sort[]).map(key=>
            <button className={key===sort?'chosen':''} key={key} onClick={()=>{setSort(key);close()}}>{sortLabels[key]}{key===sort&&<Check/>}</button>)}</div>}
        </Popover>
        <span className="separator"/>
        <div className="view-mode">
          <button type="button" aria-pressed={mode==='grid'} title="卡片视图" aria-label="卡片视图" className={mode==='grid'?'on':''} onClick={()=>setMode('grid')}><LayoutGrid size={17}/></button>
          <button type="button" aria-pressed={mode==='list'} title="列表视图" aria-label="列表视图" className={mode==='list'?'on':''} onClick={()=>setMode('list')}><List size={19}/></button>
        </div>
      </>}
    </div>
    {showTags&&<Dialog title="全部标签" onClose={()=>setShow(false)}>
      <div className="all-tags">
        <label className="search"><Search size={17}/><input value={search} onChange={e=>setSearch(e.target.value)} placeholder="搜索标签" aria-label="搜索标签"/></label>
        {tags.filter(([t])=>t.toLowerCase().includes(search.trim().toLowerCase())).map(([t,n])=>
          <button key={t} className="tag-choice" onClick={()=>{setShow(false);chooseTag(t)}}>{t}<small>{n}</small></button>)}
      </div>
    </Dialog>}
  </div>
}
export function Group({title,children,count}:{title:string;children:ReactNode;count:number}){
  return count>0?<section className="task-group"><h3>{title}<span>{count}</span></h3><div className="entries list">{children}</div></section>:null;
}
