import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {randomUUID} from 'node:crypto';
import {once} from 'node:events';
import {existsSync, mkdtempSync, readFileSync, readdirSync, mkdirSync} from 'node:fs';
import {createServer} from 'node:http';
import {join, resolve} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {chromium} from 'playwright-core';
import {checkCollections} from './collections.mjs';

// Run only against an isolated test instance and a loopback Chat Completions server.
const exe=resolve(process.env.SHIYE_EXE || 'app/拾页.exe');
const chrome=process.env.SHIYE_CHROME ||
  ['C:/Program Files/Google/Chrome/Application/chrome.exe',
   'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'].find(existsSync);
assert(chrome,'Set SHIYE_CHROME to a Chrome or Edge executable.');
assert(existsSync(exe),'Build the desktop app first.');
mkdirSync('.local',{recursive:true});
const root=mkdtempSync(resolve('.local','qa-'));
const secret=randomUUID(), note=randomUUID();
const requests=[];
const essay='用低功耗电子纸显示下一班公交车的到站时间。';
const report={title:'电子纸公交到站屏',kind:'text',summary:essay,finding:'按分钟更新。',
  tags:['电子纸','公交'],markdown:'## 运行方式\n\n只更新有变化的数字。',repository:''};
const server=createServer(async(req,res)=>{
  let raw='';
  for await(const chunk of req)raw+=chunk;
  const data=JSON.parse(raw);
  requests.push({url:req.url,authenticated:req.headers.authorization==='Bearer '+secret,raw});
  if(data.model==='rejected'){
    res.writeHead(401);
    res.end('Not authorized: '+secret);
    return;
  }
  const result=data.max_tokens===128?{ok:true}:report;
  res.setHeader('Content-Type','application/json');
  res.end(JSON.stringify({choices:[{message:{content:JSON.stringify(result)}}],
    usage:{prompt_tokens:123,prompt_cache_hit_tokens:10,completion_tokens:37,total_tokens:160}}));
});
const listen=async server=>{
  server.listen(0,'127.0.0.1');
  await once(server,'listening');
  return server.address().port;
};
const mock='http://127.0.0.1:'+await listen(server)+'/v1';
const probe=createServer();
const port=await listen(probe);
await new Promise(resolve=>probe.close(resolve));
assert.notEqual(port,17361);
const addr='http://127.0.0.1:'+port;
const launch=arg=>spawn(exe,['--test','--data',root,'--port',String(port),arg],
  {stdio:'ignore',windowsHide:true});
async function api(path,method='GET',payload){
  const response=await fetch(addr+'/api/'+path,{method,headers:{'X-Shiye':'1','Content-Type':'application/json'},
    body:payload&&JSON.stringify(payload),signal:AbortSignal.timeout(5000)});
  assert.equal(response.status,200,path);
  const raw=await response.text();
  assert(!raw.includes(secret),'Key in an API response');
  return JSON.parse(raw);
}
async function until(fn){
  for(let i=0;i<100;i++){
    const value=await fn();
    if(value)return value;
    await delay(100);
  }
  throw Error('Timed out waiting for test app');
}
const app=launch('--background');
const exit=once(app,'exit');
let browser;
try{
  const initial=await until(()=>api('settings').catch(()=>null));
  assert.equal(initial.canStart,false);
  assert.equal(initial.root,root);
  await api('analysis','POST',{provider:'local'});
  await api('settings','PATCH',{theme:'light',autoAnalyze:true,notifications:false,autoClone:false,autoLink:false});
  browser=await chromium.launch({executablePath:chrome,headless:true});
  const page=await browser.newPage({viewport:{width:1280,height:920}});
  const errors=[];
  page.on('pageerror',e=>errors.push(e.message));
  page.setDefaultTimeout(6500);
  const button=(parent,name)=>parent.getByRole('button',{name,exact:true}).click();
  const settings=page.locator('.settings-dialog');
  const usage=page.locator('.usage-dialog');
  const footer=page.locator('footer.colophon');
  const ready=async()=>page.evaluate(()=>document.fonts.ready.then(()=>true));
  const shot=async(file)=>{await ready();await page.screenshot({path:join(root,file+'.png'),animations:'disabled'})};
  await page.goto(addr);
  await button(footer,'用量统计');
  await usage.getByText('这段时间暂无调用记录。').waitFor();
  await button(usage,'关闭');
  await button(footer,'设置');
  await button(settings,'DeepSeek');
  assert.equal(await settings.getByLabel('模型 ID').inputValue(),'deepseek-flash');
  await button(settings,'测试连接');
  await settings.getByText('请填写 API Key。').waitFor();
  assert.equal(requests.length,0);
  await button(settings,'兼容 API');
  await settings.getByLabel(/^基础地址/).fill(mock);
  await settings.getByLabel('模型 ID').fill('sample');
  await settings.getByLabel('API Key',{exact:true}).fill(secret);
  await button(settings,'测试连接');
  await settings.getByText('连接成功，保存后生效。').waitFor();
  assert.equal((await api('settings')).analysis.provider,'local');
  await button(settings,'保存设置');
  await settings.getByText('设置已保存。').waitFor();
  assert.equal(await settings.getByLabel('API Key',{exact:true}).inputValue(),'');
  const saved=await api('settings');
  assert.equal(saved.analysis.provider,'compatible');
  assert.equal(saved.analysis.compatible.hasKey,true);
  await button(settings,'关闭');
  const save=async content=>(await api('items','POST',{content,note})).items[0];
  const {id}=await save(essay);
  const item=await until(async()=>{
    const row=await api('items/'+id);
    return row.status==='ready'&&row;
  });
  assert.equal(item.analysisBy,'兼容 API · sample');
  assert.equal(item.usage.total,160);
  assert.equal(item.note,note);
  assert.equal((await save(essay)).duplicate,true);
  for(const period of ['today','month','all']){
    const totals=await api('usage?period='+period);
    assert.deepEqual(totals.totals,{calls:2,missing:0,input:246,output:74,cached:20,total:320});
    assert.deepEqual(totals.tasks.map(t=>t.name).sort(),['Report','Test']);
  }
  assert.equal(requests.length,2);
  assert(requests.every(r=>r.authenticated&&r.url==='/v1/chat/completions'&&!r.raw.includes(note)&&!r.raw.includes(secret)));
  await page.goto(addr+'/#item/'+id);
  await page.reload();
  await page.locator('.item-usage').filter({hasText:'160 tokens'}).waitFor();
  await page.goto(addr);
  await page.reload();
  await button(page,'更多菜单');
  await button(page.locator('.menu'),'用量统计');
  for(const name of ['今天','近 30 天','累计']){
    await button(usage,name);
    await usage.locator('.usage-number strong').filter({hasText:/^320$/}).waitFor();
    assert.deepEqual(await usage.locator('dd').allTextContents(),['246','74','20']);
  }
  await shot('usage');
  await button(usage,'关闭');
  await button(footer,'设置');
  await settings.getByLabel('模型 ID').fill('rejected');
  await button(settings,'测试连接');
  await settings.getByText(/密钥无效/).waitFor();
  assert(!(await page.content()).includes(secret));
  await button(settings,'用量统计');
  await usage.getByText(/1 次调用未返回用量/).waitFor();
  assert.equal(await usage.locator('.usage-number strong').textContent(),'320');
  await page.setViewportSize({width:395,height:810});
  await shot('narrow');
  assert(await usage.evaluate(el=>el.scrollWidth<=el.clientWidth));
  await button(usage,'关闭');
  await button(settings,'清除配置');
  await button(settings,'确认清除配置');
  await settings.getByText('已清除配置。').waitFor();
  const cleared=await api('settings');
  assert.equal(cleared.analysis.provider,'local');
  assert.equal(cleared.analysis.compatible.hasKey,false);
  const local=await save('仅保存在本机的文字。');
  await until(async()=>(await api('items/'+local.id)).status==='saved');
  await checkCollections({page,api,addr,until,button,shot,id,essay});
  assert.equal(requests.length,3);
  assert.deepEqual(errors,[]);
  console.log('PASS: settings, probe, report, deduplication, usage, errors, local mode.');
  console.log('Isolated test data:',root);
}finally{
  await browser?.close();
  server.close();
  if(app.exitCode===null){
    await once(launch('--quit'),'exit');
    await exit;
  }
}
for(const file of readdirSync(root,{recursive:true,withFileTypes:true})){
  if(!file.isFile()||file.name.endsWith('.png'))continue;
  const contents=readFileSync(join(file.parentPath,file.name));
  assert(!contents.includes(secret)&&!contents.includes(Buffer.from(secret,'utf16le')),'Plaintext key on disk');
}
console.log('PASS: no plaintext key persisted.');
