import { Resvg } from '@resvg/resvg-js';
import { readFileSync, writeFileSync } from 'node:fs';
const svg = readFileSync('web/public/mark.svg');
const sizes = [16,20,24,32,40,48,64,128,256];
const frames = sizes.map(width => new Resvg(svg,{fitTo:{mode:'width', value:width}}).render().asPng());
const header = Buffer.alloc(6 + sizes.length*16);
header.writeUInt16LE(1,2);
header.writeUInt16LE(sizes.length,4);
let start = header.length;
frames.forEach((frame, i) => {
  const offset = 6+i*16;
  header[offset]=header[offset+1]=sizes[i] % 256;
  header.writeUInt16LE(1,offset+4);
  header.writeUInt16LE(32,offset+6);
  header.writeUInt32LE(frame.length,offset+8);
  header.writeUInt32LE(start,offset+12);
  start+=frame.length;
});
writeFileSync('assets/shiye.ico',Buffer.concat([header,...frames]));
