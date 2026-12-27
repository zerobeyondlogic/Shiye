import { BookOpenText, CodeXml, FileText, Film, MessagesSquare, TextQuote } from "lucide-react";

export type Kind = 'article' | 'code' | 'paper' | 'video' | 'post' | 'text';
export const kinds = {
  article: { name:'网页文章', icon: BookOpenText },
  post: { name:'社交帖子', icon: MessagesSquare },
  text: { name:'文字摘录', icon: TextQuote },
  code: { name:'代码仓库', icon: CodeXml },
  paper: { name:'论文文档', icon: FileText },
  video: { name:'视频', icon: Film },
} as const;
export const stages = {
  queued:'等待处理', fetching:'正在获取网页', cloning:'正在克隆源码', analyzing:'正在分析',
  ready:'已完成', attention:'待检查', failed:'未完成', saved:'已保存'
};
export type Stage = keyof typeof stages;
export const busy = (s:Stage) => ['queued','fetching','cloning','analyzing'].includes(s);
export type Repository = { url:string; name:string; commit?:string; directory?:string; branch?:string; error?:string; omittedFiles?:number };
export type PostRef = {url:string; relation:string; author:string; text:string; repositories:string[]; verified:boolean};
export type Discussion = {index?:string; expanded:boolean; visibleReplies:number; posts:PostRef[]; cached:boolean; searched:boolean;platform?:string;unavailable?:boolean};
export type PostPhoto = {file:string;url:string;postUrl:string;relation:string;caption?:string};
export type Reference = {id:string;title:string;kind:'repository'|'topic';reason:string};
export type CollectionLabel = {id:string;name:string};
export type Collection = CollectionLabel & {itemIds:string[]};
export type LibrarySnapshot = {revision:number;items:CardData[];collections:Collection[]};
export type CardData = {
  id:string; url:string; host:string; title:string; kind:Kind; summary:string; finding?:string; tags:string[]; note:string;
  starred:boolean; created:string; updated:string; trashed:string|null; status:Stage; issues:string[];
  folder:string; repos:Repository[]; cover?:string; pdfFile?:string; analyzed?:string; analysisBy?:string; author?:string; hasReport:boolean;
};
export type DetailData = CardData & {
  body:string; report:string; sourceTitle:string; resolvedUrl?:string; evidence?:string; candidates:string[]; usage?:UsageSummary;
  supplement:string; repositoryHint?:string; attempts:number; pdfFile?:string; description?:string;
  original:string; related:string[]; sourceLinks?:string[]; sourceSample?:string; discussion?:Discussion; photos:PostPhoto[]; references:Reference[]; collections:CollectionLabel[];
};
export type Added = { id:string; url:string; duplicate:boolean; restored:boolean; enriched:boolean };
export type Provider='local'|'codex'|'deepseek'|'compatible';
export type ApiProfile={baseUrl:string;model:string;images:boolean;hasKey:boolean};
export type AnalysisSettings={provider:Provider;label:string;deepSeek:ApiProfile;compatible:ApiProfile};
export type UsageSummary={calls:number;missing:number;total:number|null;input:number|null;output:number|null;cached:number|null};
export type UsageGroup={name:string;usage:UsageSummary};
export type UsageReport={totals:UsageSummary;services:UsageGroup[];tasks:UsageGroup[]};
export function tokenNumber(value?:number|null){return value==null?'—':value.toLocaleString('zh-CN')}
export type Settings = { root:string; autoStart:boolean; canStart:boolean; git:boolean; autoClone:boolean; theme?:Theme;
  notifications:boolean; captureCovers:boolean; autoAnalyze:boolean; readXThread:boolean; readBiliPins:boolean; autoLink:boolean; version:string;analysis:AnalysisSettings };
export type CodexState = 'connected'|'signedOut'|'missing'|'unknown'|'checking';
export const codexNames: Record<CodexState,string> = {
  connected:'Codex 已登录', signedOut:'Codex 未登录', missing:'未找到 Codex', unknown:'Codex 暂不可用', checking:'正在检查 Codex'
};
export type PageKey = 'all'|'star'|'collections'|'timeline'|'tasks'|'trash'|Kind;
export type Theme = 'system'|'light'|'dark';
export type Sort = 'new'|'old'|'name'|'update';
export const sortLabels:Record<Sort,string> = {new:'最新收藏',old:'最早收藏',name:'标题顺序',update:'最近更新'};
export type Mode = 'grid'|'list';
export type Toast = (message:string, action?:string, click?:()=>void) => void;
export type ActionFn = (work:()=>Promise<unknown>, success?:string)=>Promise<boolean>;

export async function api<T>(url:string, method = 'GET', data?:unknown, signal?:AbortSignal):Promise<T> {
  const res = await fetch('/api'+url, { method, signal, headers: { 'X-Shiye':'1', ...(data ? {'Content-Type':'application/json'} : {}) },
    body:data === undefined ? undefined : JSON.stringify(data) });
  const json = await res.json().catch(()=>null);
  if (!res.ok || json == null) throw new Error(json?.error || '无法访问本地收藏库，请检查拾页是否正在运行。');
  return json;
}
export function post<T=unknown>(url:string, data?:unknown) { return api<T>(url,'POST',data); }
export function explain(e:unknown) {
  return e instanceof Error && !/fetch|network/i.test(e.message) ? e.message : '无法连接本地收藏库，请确认拾页正在运行。';
}
export function tagsFrom(raw:string) {
  return Array.from(new Set(raw.split(/[,，、\n]+/).map(x=>x.trim().replace(/^#/,'')).filter(Boolean))).slice(0,16);
}
export const formatDay = (value:string)=> {
  const date = new Date(value);
  return `${date.getFullYear()}-${String(date.getMonth()+1).padStart(2,'0')}-${String(date.getDate()).padStart(2,'0')}`;
};
export const time = (value:string)=>new Date(value).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hour12:false});
export const fullTime = (s:string)=>formatDay(s)+' '+time(s);
export function shortDate(s:string) {
  const date = new Date(s), now = new Date();
  if (formatDay(s)===formatDay(now.toISOString())) return '今天 '+time(s);
  if (now.getFullYear()===date.getFullYear()) return `${date.getMonth()+1}月${date.getDate()}日`;
  return formatDay(s);
}
export function dayName(day:string) {
  if (day === formatDay(new Date().toISOString())) return '今天';
  const d = new Date(); d.setDate(d.getDate()-1);
  if (day === formatDay(d.toISOString())) return '昨天';
  return new Date(day+'T12:00').toLocaleDateString('zh-CN',{weekday:'long'});
}
export function safeUrl(url?:string) {
  if (!url) return undefined;
  try {
    const u = new URL(url);
    if (['https:','http:'].includes(u.protocol) && !u.username && !u.password) return u.href;
  } catch { /* No inline file or data URLs. */ }
  return undefined;
}
export function store<T extends string>(key:string, def:T):T {
  try { return (localStorage.getItem('shiye.'+key) || def) as T; } catch { return def; }
}
export function persist(key:string, value:string) {
  try { localStorage.setItem('shiye.'+key,value); } catch { /* transient session */ }
}
export function hasCode(item:CardData) { return item.repos.some(r=>r.commit); }
export function compare(sort:Sort, a:CardData,b:CardData) {
  if(sort==='name') return a.title.localeCompare(b.title,'zh-CN');
  if(sort==='update') return b.updated.localeCompare(a.updated);
  return (sort==='old' ? 1 : -1) * a.created.localeCompare(b.created);
}
export function splitTags(items:CardData[]) {
  const map = new Map<string,number>();
  for (const i of items) for (const tag of i.tags) map.set(tag,(map.get(tag)||0)+1);
  return Array.from(map.entries()).sort((a,b)=>b[1]-a[1]||a[0].localeCompare(b[0],'zh-CN'));
}
