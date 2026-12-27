import {copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync} from 'node:fs';
import {join} from 'node:path';

// Only copy license texts. Never include source trees, user configs or absolute cache paths.
const output=process.argv[2];
if(!output || !existsSync(join(output,'拾页.exe')))throw Error('Missing publish directory');
const dest=join(output,'licenses');
mkdirSync(dest,{recursive:true});
const read=path=>readFileSync(path,'utf8').replace(/^\uFEFF/,'');
const frontend=[];
const packages=JSON.parse(read('package-lock.json')).packages;
for(const [dir,pkg] of Object.entries(packages)){
  if(!dir||pkg.dev) continue;
  const name=dir.split('node_modules/').at(-1);
  const texts=readdirSync(dir,{withFileTypes:true})
    .filter(f=>f.isFile()&&/^(licen[cs]e|notice|copyright)([.-]|$)/i.test(f.name))
    .map(f=>read(join(dir,f.name)).trim());
  if(!texts.length)throw Error('Missing license for '+name);
  frontend.push(name+' '+pkg.version+' · '+pkg.license+'\n\n'+texts.join('\n\n'));
}
writeFileSync(join(dest,'Frontend.txt'),frontend.join('\n\n'+'='.repeat(72)+'\n\n')+'\n');

const assets=JSON.parse(read(process.argv[3]||'src/Shiye/obj/project.assets.json'));
const dirs=Object.keys(assets.packageFolders);
const packageDir=path=>{
  const dir=dirs.map(d=>join(d,path.toLowerCase())).find(existsSync);
  if(!dir)throw Error('Missing package '+path);
  return dir;
};
function copyNotices(name,path){
  const dir=packageDir(path);
  const names=readdirSync(dir).filter(f=>/^(license|notice|third-party-notices)(\.txt)?$/i.test(f));
  if(!names.length)throw Error('Missing notices for '+name);
  for(const f of names)copyFileSync(join(dir,f),join(dest,name+'-'+f.replace(/\.txt$/i,'')+'.txt'));
}
const webview=Object.keys(assets.libraries).find(k=>k.startsWith('Microsoft.Web.WebView2/'));
if(!webview)throw Error('Missing WebView2 package');
copyNotices('WebView2',webview);
if(existsSync(join(output,'coreclr.dll'))){
  const runtimes=Object.values(assets.project.frameworks)
    .flatMap(f=>f.downloadDependencies||[]).filter(p=>p.name.endsWith('.Runtime.win-x64'));
  if(!runtimes.length)throw Error('Missing runtime packages');
  for(const item of runtimes){
    const version=item.version.match(/[\d.]+/)[0];
    copyNotices(item.name,item.name+'/'+version);
  }
}
copyFileSync('docs/licenses/Apache-2.0.txt',join(dest,'Apache-2.0.txt'));
copyFileSync('THIRD_PARTY_NOTICES.md',join(dest,'THIRD_PARTY_NOTICES.md'));
copyFileSync('LICENSE',join(dest,'Shiye-MIT.txt'));
