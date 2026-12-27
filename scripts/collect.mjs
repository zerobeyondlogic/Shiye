import { spawn } from 'node:child_process';
import { readFile,access } from 'node:fs/promises';
import { dirname,resolve,join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { setTimeout as delay } from 'node:timers/promises';

const base=resolve(dirname(fileURLToPath(import.meta.url)),'..');
const args=process.argv.slice(2);
const flags=new Set(['--wait','--show','--preview','--stdin','--help','--full','--collections']);
const pairs=new Set(['--file','--get','--mode','--timeout','--test-port','--collection']);
const opts={},literal=[];
for(let i=0;i<args.length;i++){
  const a=args[i];
  if(flags.has(a))opts[a.slice(2)]=true;
  else if(pairs.has(a)){if(args[i+1]===undefined)throw new Error('缺少参数 '+a);opts[a.slice(2)]=args[++i]}
  else if(a.startsWith('--'))throw new Error('无法识别的参数 '+a);
  else literal.push(a);
}
const port=opts['test-port'] || '17361';
if(!['17361','17362','17363'].includes(port))throw new Error('未知的本机接口');
const origin='http://127.0.0.1:'+port;
async function api(path,body){
  const res=await fetch(origin+'/api/'+path,{method:body?'POST':'GET',redirect:'error',signal:AbortSignal.timeout(20000),
    headers:{'X-Shiye':'1','Content-Type':'application/json'},body:body?JSON.stringify(body):undefined});
  const data=await res.json();
  if(!res.ok)throw new Error(data.error||'拾页接口请求失败');
  return data;
}
async function running(){
  try {const r=await api('ping');if(r.product==='shiye')return true}
  catch(e){if(e.cause?.code==='ECONNREFUSED')return false}
  throw new Error('本机端口被其他服务占用，没有提交内容。');
}
async function connect(){
  if(await running())return;
  if(port!=='17361')throw new Error('测试库尚未启动。');
  const exe=join(base,'app','拾页.exe');
  await access(exe).catch(()=>{throw new Error('请先构建并安装拾页。')});
  const p=spawn(exe,['--background'],{cwd:dirname(exe),detached:true,windowsHide:true,stdio:'ignore'});
  let failure;
  p.once('error',e=>failure=e);p.unref();
  for(let i=0;i<80;i++){
    if(failure)throw failure;
    await delay(200);
    if(await running())return;
  }
  throw new Error('未能启动拾页，请检查本地服务或端口。');
}
async function main(){
  if(opts.help){
    console.log(`拾页本机命令行
  node scripts/collect.mjs "网址或文字" --wait
  node scripts/collect.mjs --stdin --wait
  node scripts/collect.mjs --file "原文.txt" --preview
  node scripts/collect.mjs --get 收藏编号 --wait --show
  --collections         列出收藏夹
  --collection "名称"   将本次内容加入指定收藏夹，不存在时创建。可与 --get 合用
  --mode auto|one|split|text   自动、合并、仅拆链接、纯文字
  --wait   等待完成（默认上限 1200 秒，可用 --timeout 调整）
  --full   一并输出报告正文         --show   打开对应收藏
  --preview   只看识别结果，不入库   --file   读取 UTF-8 文本`);
    return;
  }
  const timeout=Number(opts.timeout??1200);
  if(!Number.isFinite(timeout)||timeout<1)throw new Error('等待时间不正确');
  if(opts.get && !/^[a-f0-9]{12}$/.test(opts.get))throw new Error('收藏编号无效。');
  if(opts.collections){
    await connect();
    const list=await api('collections');
    console.log(JSON.stringify(list.map(({id,name,itemIds})=>({id,name,count:itemIds.length}))));
    return;
  }
  let input='';
  if(!opts.get){
    if(opts.file)input=await readFile(resolve(opts.file),'utf8');
    else if(opts.stdin||(!literal.length&&!process.stdin.isTTY)){
      process.stdin.setEncoding('utf8');for await(const chunk of process.stdin)input+=chunk;
    }else input=literal.join('\n');
    input=input.trim();
    if(!input)throw new Error('没有可收藏的内容。使用 --help 查看示例。');
    if(!['auto','one','split','text'].includes(opts.mode||'auto'))throw new Error('识别方式无效。');
  }
  await connect();
  if(opts.preview){
    console.log(JSON.stringify(await api('preview',{content:input,mode:opts.mode})));return;
  }
  const settings=await api('settings');
  const collectionIds=[];
  if(opts.collection!==undefined){
    if(!opts.collection.trim())throw new Error('请填写收藏夹名称。');
    if(opts.get){
      const current=await api('items/'+opts.get);
      if(current.trashed)throw new Error('请先恢复收藏。');
    }else await api('preview',{content:input,mode:opts.mode});
    const folder=await api('collections',{name:opts.collection,reuse:true});
    collectionIds.push(folder.id);
    if(opts.get)await api('collections/members',{itemIds:[opts.get],add:collectionIds});
  }
  const entries=opts.get?[{id:opts.get}]:(await api('items',{content:input,mode:opts.mode,collectionIds})).items;
  if(opts.show && entries.length)await api('show?id='+entries[0].id,{});
  let incomplete=false;
  const until=Date.now()+timeout*1000;
  const unresolved = new Map(entries.map(e=>[e.id,e]));
  while(unresolved.size){
    let busy=0;
    for(const [id,added] of unresolved){
      const e=await api('items/'+id);
      const pending=['queued','fetching','cloning','analyzing'].includes(e.status)&&!e.trashed;
      if(opts.wait&&pending&&Date.now()<until){busy++;continue}
      const folder=join(settings.root,e.folder);
      const data={id,duplicate:added.duplicate,enriched:added.enriched,restored:added.restored,title:e.title,kind:e.kind,
        status:e.status,summary:e.summary,finding:e.finding||undefined,tags:e.tags,issues:e.issues,folder,
        analysisBy:e.analysisBy||(e.analyzed?'Codex':undefined),usage:e.usage?.calls?e.usage:undefined,
        detail:origin+'/#item/'+id,report:e.report?join(folder,'分析报告.md'):null,
        collections:e.collections?.map(c=>({...c,detail:origin+'/#collection/'+c.id})),
        references:(e.references||[]).map(r=>({...r,detail:origin+'/#item/'+r.id})),
        photos:(e.photos||[]).map(p=>({source:p.postUrl,caption:p.caption||p.relation,path:join(folder,p.file)})),
        repositories:e.repos.map(r=>({url:r.url,commit:r.commit,path:r.directory?join(folder,r.directory):null,error:r.error,omittedFiles:r.omittedFiles||undefined})),
        pending,markdown:opts.full?e.report:undefined};
      console.log(JSON.stringify(data));
      unresolved.delete(id);
      incomplete=incomplete||e.status==='failed'||(opts.wait&&pending);
    }
    if(!busy)break;
    await delay(1600);
  }
  if(incomplete)process.exitCode=2;
}
main().catch(e=>{console.error(e.message);process.exitCode=1});
