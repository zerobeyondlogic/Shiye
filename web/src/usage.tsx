import {useEffect,useState} from 'react';
import {LoaderCircle} from 'lucide-react';
import {api,explain,tokenNumber,type UsageGroup,type UsageReport} from './model';
import {Dialog} from './ui';

const periods={today:'今天',month:'近 30 天',all:'累计'};
const tasks:Record<string,string>={Report:'生成报告',Repositories:'筛选仓库',References:'关联收藏',Discussion:'检索讨论',Test:'测试连接'};

function Breakdown({groups,total,byTask=false}:{groups:UsageGroup[];total:number;byTask?:boolean}){
  return <section className="usage-section">
    <h3>{byTask?'按用途':'按服务与模型'}</h3>
    {groups.map(({name,usage:u})=><div key={name} className="usage-entry">
      <div className="usage-line"><span>{byTask?tasks[name]||name:name}</span>
        <small>{tokenNumber(u.calls)} 次</small><strong>{tokenNumber(u.total)}</strong>
      </div>
      {u.total!=null&&total>0&&<div className="usage-track"><div style={{width:Math.min(100,u.total/total*100)+'%'}}/></div>}
    </div>)}
  </section>
}

export function UsageDialog({revision,onClose}:{revision:number;onClose:()=>void}){
  const [period,select]=useState<keyof typeof periods>('today');
  const [result,set]=useState<UsageReport>();
  const [error,fail]=useState('');
  useEffect(()=>{
    const ac=new AbortController();
    api<UsageReport>('/usage?period='+period,'GET',undefined,ac.signal).then(r=>{set(r);fail('')})
      .catch(e=>{if(!ac.signal.aborted)fail(explain(e))});
    return ()=>ac.abort();
  },[period,revision]);
  const u=result?.totals;
  return <Dialog title="用量统计" onClose={onClose} className="usage-dialog">
    <div className="usage-content">
      <div className="periods" role="group" aria-label="统计时段">
        {(Object.keys(periods) as (keyof typeof periods)[]).map(p=><button key={p} aria-pressed={period===p}
          onClick={()=>{if(p!==period){set(undefined);select(p)}}}>{periods[p]}</button>)}
      </div>
      {error?<p className="error-text">{error}</p>:!u||!result?<LoaderCircle className="spin"/>:<>
        <div className="usage-number" aria-live="polite"><strong>{!u.calls?'0':tokenNumber(u.total)}</strong><span>tokens</span>
          <small>{tokenNumber(u.calls)} 次调用</small>
        </div>
        <dl className="usage-split">
          <div><dt>输入</dt><dd>{tokenNumber(u.input)}</dd></div>
          <div><dt>输出</dt><dd>{tokenNumber(u.output)}</dd></div>
          <div><dt>输入中命中缓存</dt><dd>{tokenNumber(u.cached)}</dd></div>
        </dl>
        {u.missing>0&&<p className="warning">{tokenNumber(u.missing)} 次调用未返回用量，未计入合计。</p>}
        {u.calls>0?<><Breakdown groups={result.services} total={u.total||0}/>
          <Breakdown groups={result.tasks} total={u.total||0} byTask/></>:
          <p className="usage-empty">这段时间暂无调用记录。</p>}
        <p className="usage-note hint">只统计拾页从本版本起收到的用量。缓存命中已包含在输入中，未返回的分项显示为“—”。用量不等同于账单金额。</p>
      </>}
    </div>
  </Dialog>
}
