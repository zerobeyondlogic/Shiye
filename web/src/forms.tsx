import { useEffect, useRef, useState, type ChangeEvent, type KeyboardEvent } from 'react';
import { Check, CheckCircle2, ChevronDown, ClipboardPaste, FileUp, Info, LoaderCircle, Plus, Sparkles, Star, X } from 'lucide-react';
import { api, explain, kinds, post, tagsFrom, type ActionFn, type Added, type CardData, type DetailData,
 type Collection, type Kind, type Settings, type Toast } from './model';
import { CollectionField, type Refresh } from './collections';
import { Dialog, IconButton } from './ui';

type Preview = {count:number; types:Kind[]; links:number; hasText:boolean; titles:string[]};
export type NewDraft = {content:string;file?:boolean;clip?:boolean};
export type OnAdded = (out:Added[],collectionIds?:string[])=>void;

export function usePreview(content:string,mode='auto'){
  const [state,setState] = useState<{preview?:Preview;error?:string}>({});
  useEffect(()=>{
    setState({});
    if(!content.trim())return;
    const ac = new AbortController();
    const timer = setTimeout(()=>{
      api<Preview>('/preview','POST',{content,mode},ac.signal)
      .then(preview=>setState({preview})).catch(e=>{if(!ac.signal.aborted)setState({error:explain(e)})});
    },210);
    return ()=>{clearTimeout(timer);ac.abort()};
  },[content,mode]);
  return state;
}
function previewName(p:Preview){
  if (p.count>1) return `分为 ${p.count} 条收藏`;
  const label = p.titles[0]?.startsWith('X ·') ? 'X 帖子' : p.titles[0]==='小红书笔记'?'小红书笔记':kinds[p.types[0]].name;
  return label+(p.links>1?` · 保留 ${p.links} 个链接`:p.hasText && p.links>0?' · 保留配文':'');
}
function PreviewLine({preview,error}:{preview?:Preview;error?:string}){
  if(error) return <div role="alert" className="error-text">{error}</div>;
  if(!preview)return null;
  return <span className="identified"><CheckCircle2 size={15}/>{previewName(preview)}</span>
}
function handleSubmitKey(e:KeyboardEvent,submit:()=>void){
  if(e.key==='Enter' && (e.ctrlKey||e.metaKey) && !e.nativeEvent.isComposing) {e.preventDefault();submit();}
}
async function paste(toast:Toast, done:(text:string)=>void) {
  try {
    const s=await navigator.clipboard.readText();
    if(s.trim())done(s); else toast('剪贴板中没有文字或链接。');
  } catch {toast('请在输入框中按 Ctrl + V 粘贴。')}
}
async function readBookmarks(file:File) {
  if(file.size>12*1024*1024) throw new Error('文件较大，请分批导入。');
  const text = await file.text();
  if(/\.html?$/i.test(file.name)){
    const html = new DOMParser().parseFromString(text,'text/html');
    const urls = Array.from(html.querySelectorAll('a[href]')).map(a=>a.getAttribute('href')?.trim() || '').filter(x=>/^https?:\/\//i.test(x));
    if(urls.length===0)throw new Error('该文件中没有识别到网页书签。');
    return [...new Set(urls)].join('\n');
  }
  return text;
}

export function Welcome({onAdd,onAdded,toast,auto,analyzer,configure}:{analyzer:string;configure:()=>void;onAdd:(d:NewDraft)=>void;onAdded:OnAdded;toast:Toast;auto:boolean}){
  const [text,set] = useState('');
  const [submitting,loading] = useState(false);
  const {preview,error}=usePreview(text);
  const field = useRef<HTMLTextAreaElement>(null);
  const submit = async ()=>{
    if(!text.trim()){field.current?.focus();return}
    if(submitting)return;
    if(!preview || preview.count>1 || error){onAdd({content:text});return}
    loading(true);
    try {
      const data = await post<{items:Added[]}>('/items',{content:text});
      onAdded(data.items);set('');
    }catch(e){toast(explain(e))}finally{loading(false)}
  };
  return <section className="welcome">
    <div className="first-page">
      <h1>快速收藏</h1>
      <p>{auto?`原文保存在本地，由 ${analyzer} 生成分析报告。`:<>原文保存在本地。<button className="inline" onClick={configure}>设置分析服务</button></>}</p>
      <div className="quick-input">
        <textarea rows={5} ref={field} aria-label="快速收藏" placeholder="粘贴链接、帖子或文字" value={text}
          onChange={e=>set(e.target.value)} onKeyDown={e=>handleSubmitKey(e,submit)}/>
        <div className="quick-tools">
          <button className="inline" onClick={()=>paste(toast,s=>{set(s);field.current?.focus()})}><ClipboardPaste size={15}/>粘贴</button>
          <button className="inline" onClick={()=>onAdd({content:'',file:true})}><FileUp size={15}/>导入书签</button>
          <div className="spacer"/>
          {text && <IconButton icon={X} label="清空内容" onClick={()=>set('')} size={16}/>}
          <button className="btn primary" disabled={submitting} title="Ctrl + Enter" onClick={submit}>
            {submitting&&<LoaderCircle className="spin"/>}{auto?'收藏并分析':'保存收藏'}
          </button>
        </div>
      </div>
      {text ? <div className="quick-preview"><PreviewLine error={error} preview={preview}/>
        <button className="inline" onClick={()=>onAdd({content:text})}>更多选项</button></div>:
        <div className="quick-preview"><span>支持拖放。批量添加时，每行一个链接。</span><span>Ctrl + Enter</span></div>}
    </div>
  </section>
}

export function AddDialog({draft,onClose,onAdded,toast,settings,folders,current,refresh}:{
  draft:NewDraft;onClose:()=>void;onAdded:OnAdded;toast:Toast;settings?:Settings;folders:Collection[];current?:string;refresh:Refresh
}) {
  const [content,setContent] = useState(draft.content);
  const [mode,setMode] = useState(draft.clip?'one':'auto');
  const [star,setStar] = useState(false);
  const [collectionIds,selectCollections]=useState<string[]>(current?[current]:[]);
  const [tags,setTags] = useState('');
  const [note,setNote] = useState('');
  const [repo,setRepo] = useState('');
  const [extra,setExtra] = useState('');
  const [submitting,loading] = useState(false);
  const [failure,fail] = useState('');
  const [chunks,setChunks] = useState<string[]>([]);
  const [batch,setBatch] = useState(0);
  const {preview,error} = usePreview(content,mode);
  const file = useRef<HTMLInputElement>(null);
  const area = useRef<HTMLTextAreaElement>(null);
  useEffect(()=>{
    if(draft.file)file.current?.click();
    else { area.current?.focus(); area.current?.setSelectionRange(content.length,content.length) }
  },[]);
  const changeFile = async (e:ChangeEvent<HTMLInputElement>)=>{
    const chosen = e.target.files?.[0]; if(!chosen)return;
    e.target.value='';
    try {
      const text = await readBookmarks(chosen);
      if(/\.html?$/i.test(chosen.name)){
        const lines = text.split('\n');
        const parts = Array.from({length:Math.ceil(lines.length/100)},(_,i)=>lines.slice(i*100,i*100+100).join('\n'));
        setChunks(parts);setBatch(0);setContent(parts[0]);setMode('split');
      }else {setChunks([]); setContent(text);setMode('auto')}
      fail('');
    } catch(err){fail(explain(err))}
  };
  const many = (preview?.count||0)>1;
  const submit = async ()=>{
    if(submitting || !content.trim() || error)return;
    loading(true);fail('');
    try{
      const data = await post<{items:Added[]}>('/items',{content,mode,note,tags:tagsFrom(tags),starred:star,collectionIds,
        repository:many?undefined:repo,supplement:many?undefined:extra});
      onAdded(data.items,collectionIds);
    }catch(e){fail(explain(e))}finally{loading(false)}
  };
  const auto = settings?.autoAnalyze!==false;
  const submitLabel = many?`收藏 ${preview!.count} 条内容`:auto?'收藏并分析':'保存收藏';
  return <Dialog title="添加收藏" onClose={onClose} className="add-dialog"
    footer={<>
      <button className={'star-toggle '+(star?'starred':'')} aria-pressed={star} onClick={()=>setStar(!star)}><Star size={17}/>{star?'已加星标':'加星标'}</button>
      <div className="spacer"/><button className="btn ghost" onClick={onClose}>取消</button>
      <button className="btn primary" onClick={submit} disabled={!content.trim() || !!error || submitting||!preview}>
        {submitting?<LoaderCircle className="spin"/>:auto?<Sparkles/>:<Plus/>}{submitLabel}
      </button>
    </>}>
    <div className="form-stack" onKeyDown={e=>handleSubmitKey(e,submit)}>
      <div className="row">
        <strong>链接或文字</strong><div className="spacer"/>
        <button className="inline" onClick={()=>paste(toast,s=>{setContent(s);area.current?.focus()})}><ClipboardPaste size={15}/>粘贴</button>
        <button className="inline" onClick={()=>file.current?.click()}><FileUp size={15}/>导入文件</button>
        <input ref={file} type="file" hidden accept=".html,.htm,.txt,.md" onChange={changeFile}/>
      </div>
      {draft.file && !content && <div className="hint">选择浏览器导出的书签 HTML、TXT 或 Markdown 文件。</div>}
      {chunks.length>1 && <label className="row">分批导入
        <select value={batch} onChange={e=>{setBatch(+e.target.value);setContent(chunks[+e.target.value]);}}>
        {chunks.map((_,i)=><option value={i} key={i}>第 {i+1} / {chunks.length} 批</option>)}</select></label>}
      <textarea className="field content-field" ref={area} rows={6} placeholder="粘贴链接、帖子或文字。多个链接请分行。"
        aria-label="链接或文字" value={content} onChange={e=>{setContent(e.target.value);fail('')}}/>
      <div className="row preview-line">
        <select aria-label="识别方式" value={mode} onChange={e=>setMode(e.target.value)}>
          <option value="auto">自动识别</option><option value="one">合为一条</option>
          <option value="split">只提取链接，分别收藏</option><option value="text">按文字保存</option>
        </select>
        <div className="spacer"/><PreviewLine preview={preview} error={error}/>
      </div>
      <label className="field-label">标签 <small>选填</small><input className="field" value={tags} placeholder="多个标签用逗号分隔" onChange={e=>setTags(e.target.value)}/></label>
      <CollectionField folders={folders} ids={collectionIds} change={selectCollections} refresh={refresh}/>
      <details className="more">
        <summary><ChevronDown size={16}/>笔记与补充资料</summary>
        <label className="field-label">私人笔记 <small>仅保存在本机</small><textarea className="field" rows={2} value={note} placeholder="输入笔记" onChange={e=>setNote(e.target.value)}/></label>
        {!many && <Sources extra={extra} setExtra={setExtra} repo={repo} setRepo={setRepo}/>}
      </details>
      {failure && <div role="alert" className="error-text">{failure}</div>}

      <p className="privacy"><Info size={15}/>{auto?many?`每条新收藏会分别使用 ${settings?.analysis.label} 分析，请确认数量。`:
        `原始内容和公开资料会发送给 ${settings?.analysis.label} 分析，请勿提交密码或密钥。`:'自动分析已关闭，内容会先保存到本地。'}</p>
    </div>
  </Dialog>
}

function Sources({extra,setExtra,repo,setRepo}:{extra:string; setExtra:(s:string)=>void;repo:string;setRepo:(s:string)=>void}){
  return <>
    <label className="field-label">补充原文 <small>参与分析</small>
      <textarea className="field" rows={4} value={extra} maxLength={120000} placeholder="网页需要登录时，可手动粘贴原文" onChange={e=>setExtra(e.target.value)}/></label>
    <label className="field-label">指定源码仓库 <small>选填</small>
      <input className="field" value={repo} placeholder="留空自动识别，或填写公开仓库链接" onChange={e=>setRepo(e.target.value)}/></label>
  </>
}

export function EditDialog({item,onClose,act}:{item:CardData;onClose:()=>void;act:ActionFn}){
  const [title,setTitle]=useState(item.title), [tags,setTags]=useState(item.tags.join('，')), [note,setNote]=useState(item.note);
  const submit=async ()=>{
    if(!title.trim())return;
    if(await act(()=>api('/items/'+item.id,'PATCH',{title,tags:tagsFrom(tags),note}),'修改已保存'))onClose();
  };
  return <Dialog title="编辑收藏" onClose={onClose} footer={<><button className="btn ghost" onClick={onClose}>取消</button>
    <button className="btn primary" disabled={!title.trim()} onClick={submit}><Check/>保存修改</button></>}>
    <div className="form-stack" onKeyDown={e=>handleSubmitKey(e,submit)}>
      <label className="field-label">标题<input autoFocus maxLength={120} className="field" value={title} onChange={e=>setTitle(e.target.value)}/></label>
      <label className="field-label">标签 <small>用逗号分隔</small><input className="field" value={tags} onChange={e=>setTags(e.target.value)}/></label>
      <label className="field-label">私人笔记 <small>不参与模型分析</small><textarea className="field" rows={5} maxLength={16000}
        value={note} placeholder="输入笔记" onChange={e=>setNote(e.target.value)}/></label>
    </div>
  </Dialog>
}

export function RetryDialog({item,onClose,act,analyzer}:{analyzer:string;item:CardData;onClose:()=>void;act:ActionFn}){
  const [repo,setRepo]=useState(''),[extra,setExtra]=useState(''),[data,setData]=useState<DetailData>();
  const [failure,setFailure] = useState('');
  useEffect(()=>{ api<DetailData>('/items/'+item.id).then(d=>{setRepo(d.repositoryHint||'');setExtra(d.supplement);setData(d)}).catch(e=>setFailure(explain(e)))},[item.id]);
  const submit=async ()=>{
    if(await act(()=>post('/items/'+item.id+'/retry',{supplement:extra,repository:repo}),'已重新加入分析队列'))onClose();
  };
  return <Dialog title={item.analyzed?'重新分析':'补充资料并分析'} onClose={onClose} footer={<>
    <button className="btn ghost" onClick={onClose}>取消</button><button className="btn primary" disabled={!data} onClick={submit}><Sparkles/>开始分析</button></>}>
    <div className="form-stack" onKeyDown={e=>handleSubmitKey(e,submit)}>
      <strong>{item.title}</strong>
      {failure && <div className="error-text">{failure}</div>}
      <p className="hint">{analyzer} 将结合原始内容和补充原文重新分析。已有源码目录会保留，生成成功后才替换报告。</p>
      {data && <Sources extra={extra} setExtra={setExtra} repo={repo} setRepo={setRepo}/>}
      {(data?.candidates?.length||0)>0 && <div className="suggestions">
        {data?.candidates.map(link=><button key={link} onClick={()=>setRepo(link)} title={link}>{link.replace('https://','')}</button>)}
      </div>}
    </div>
  </Dialog>
}
