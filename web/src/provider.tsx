import {useState} from 'react';
import {ArrowUpRight, Check, LoaderCircle} from 'lucide-react';
import {explain,post,type Provider,type Settings} from './model';

const names:Record<Provider,string>={codex:'Codex',deepseek:'DeepSeek',compatible:'兼容 API',local:'仅保存'};

export function ProviderPanel({settings:s,update}:{settings:Settings;update:(next:Settings)=>void}){
  const current=s.analysis;
  const [choice,choose]=useState<Provider>(current.provider);
  const apiMode=choice==='deepseek'||choice==='compatible';
  const profile=choice==='deepseek'?current.deepSeek:current.compatible;
  const [base,setBase]=useState(profile.baseUrl);
  const [model,setModel]=useState(profile.model);
  const [key,setKey]=useState('');
  const [images,setImages]=useState(profile.images);
  const [progress,setProgress]=useState('');
  const [error,setError]=useState('');
  const [status,setStatus]=useState('');
  const [confirm,ask]=useState(false);
  const busy=progress!=='';
  const hasKey=profile.hasKey&&base.trim().replace(/\/+$/,'')===profile.baseUrl;
  const using=choice===current.provider;
  const dirty=!using||apiMode&&(model!==profile.model||base!==profile.baseUrl||!!key||images!==profile.images);
  const textOnly=choice==='deepseek'&&model.trim()==='deepseek-v4-pro';
  const changed=()=>{setStatus('');setError('');ask(false)};
  function select(next:Provider) {
    if(next===choice||busy)return;
    const p=next==='deepseek'?current.deepSeek:current.compatible;
    choose(next);setKey('');setBase(p.baseUrl);setModel(p.model);setImages(p.images);changed();
  }
  async function submit(action:'test'|'save'|'forget') {
    if(busy)return;
    changed();setProgress(action);
    const request=apiMode?{provider:choice,baseUrl:base.trim(),model:model.trim(),apiKey:key,images:images&&!textOnly}:{provider:choice};
    try {
      if(action==='test'){
        await post('/analysis/test',request);
        setStatus(dirty?'连接成功，保存后生效。':'连接成功。');
      }else{
        const next=await post<Settings>(action==='save'?'/analysis':'/analysis/forget',action==='save'?request:{provider:choice});
        setKey('');update(next);
        const active=next.analysis.provider;
        const p=active==='deepseek'?next.analysis.deepSeek:next.analysis.compatible;
        choose(active);setBase(p.baseUrl);setModel(p.model);setImages(p.images);
        setStatus(action==='forget'?'已清除配置。':'设置已保存。');
      }
    } catch(e) {setError(explain(e))}
    finally{setProgress('')}
  }
  return <section className="provider-panel">
    <h3>分析服务</h3>
    <div className="provider-tabs" role="group" aria-label="选择分析服务">
      {(Object.keys(names) as Provider[]).map(p=><button key={p} disabled={busy} aria-pressed={choice===p}
        onClick={()=>select(p)}>{names[p]}</button>)}
    </div>
    {apiMode?<div className="provider-fields">
      {choice==='deepseek'?
        <div className="provider-note"><span>api.deepseek.com</span><a href="https://platform.deepseek.com/api_keys"
          target="_blank" rel="noreferrer">获取 API Key <ArrowUpRight size={13}/></a></div>:
        <label className="field-label">基础地址
          <input type="url" className="field" value={base} spellCheck={false} autoComplete="off" disabled={busy}
            placeholder="https://example.com/v1" onChange={e=>{setBase(e.target.value);setKey('');changed()}}/>
          <small>支持 Chat Completions，回环地址可用 HTTP。更换地址需重新填写密钥。</small>
        </label>}
      <div className="provider-pair">
        <label className="field-label">模型 ID
          <input className="field" aria-label="模型 ID" list={choice==='deepseek'?'deepseek-models':undefined}
            autoComplete="off" spellCheck={false} value={model} disabled={busy} placeholder={choice==='deepseek'?'deepseek-flash':'填写模型名称'}
            onChange={e=>{setModel(e.target.value);if(choice==='deepseek'&&e.target.value.trim()==='deepseek-v4-pro')setImages(false);changed()}}/>
          <datalist id="deepseek-models"><option value="deepseek-flash"/><option value="deepseek-v4-pro"/></datalist>
        </label>
        <label className="field-label">API Key
          <input type="password" className="field" value={key} aria-label="API Key" disabled={busy} autoComplete="new-password"
            placeholder={hasKey?'已保存，留空沿用':choice==='compatible'?'本机服务可留空':'填写密钥'} maxLength={2048}
            onChange={e=>{setKey(e.target.value);changed()}}/>
        </label>
      </div>
      <label className="provider-images"><input type="checkbox" checked={images&&!textOnly} disabled={busy||textOnly}
          onChange={e=>{setImages(e.target.checked);changed()}}/>
        {textOnly?'该模型仅支持文字':'向支持图片的模型发送帖子配图（最多 4 张）'}</label>
      <p className="hint">密钥由当前 Windows 用户加密保存。测试只发送一条简短消息，服务商可能计费。</p>
    </div>:<p className="hint">{choice==='local'?'保留原文和附件，不调用分析模型。网页抓取和仓库下载仍可联网。':
      '通过本机已登录的 Codex CLI 分析。需要安装 Codex 并完成登录。'}</p>}
    {(apiMode||dirty)&&<div className="provider-actions">
      {apiMode&&(profile.hasKey||profile.baseUrl&&choice==='compatible')&&
        <button disabled={busy} className="inline" onClick={()=>confirm?submit('forget'):ask(true)}>
          {confirm?'确认清除配置':'清除配置'}</button>}
      <div className="spacer"/>
      {apiMode&&<button disabled={busy} className="btn" onClick={()=>submit('test')}>
        {progress==='test'&&<LoaderCircle className="spin"/>}测试连接</button>}
      <button disabled={busy||!dirty} className="btn primary" onClick={()=>submit('save')}>
        {progress==='save'&&<LoaderCircle className="spin"/>}保存设置</button>
    </div>}
    {confirm&&<p className="hint">将移除密钥和接口设置。{using?'清除后切换到仅保存。':''}</p>}
    {error&&<p className="error-text" role="alert">{error}</p>}
    {status&&<p className="provider-result" role="status"><Check size={15}/>{status}</p>}
  </section>
}
