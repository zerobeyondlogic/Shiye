import {readFileSync, readdirSync} from 'node:fs';
import {join, relative} from 'node:path';

// Compilers can embed an absolute CodeView path even when the .pdb is omitted.
const root=process.argv[2];
const paths=[process.cwd(),process.env.USERPROFILE].filter(Boolean)
  .flatMap(p=>[p,p.replaceAll('\\','/'),p.replaceAll('\\','\\\\')])
  .flatMap(p=>[Buffer.from(p),Buffer.from(p,'utf16le')]);
for(const file of readdirSync(root,{withFileTypes:true,recursive:true})){
  if(!file.isFile())continue;
  const path=join(file.parentPath,file.name);
  const contents=readFileSync(path);
  if(paths.some(pattern=>contents.includes(pattern))){
    throw new Error('Local path in '+relative(root,path));
  }
}
