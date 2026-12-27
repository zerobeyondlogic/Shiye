import {useEffect, useState} from 'react';
import {ArrowRight, ArrowUpRight, ChevronLeft, ChevronRight, Link2Off, Minus, Plus} from 'lucide-react';
import {safeUrl, type DetailData} from './model';
import {Dialog,IconButton} from './ui';
import type {CardActions} from './cards';

export function Gallery({data:d}:{data:DetailData}){
  const photos=d.photos||[];
  const [index,select]=useState(0);
  const [open,show]=useState(false);
  const [original,zoom]=useState(false);
  const [missing,failed]=useState('');
  const total=photos.length;
  const current=index<total?index:0;
  const photo=photos[current];
  const url=(i:number)=>'/api/items/'+d.id+'/photos/'+i;
  const name=photo?.caption || photo?.relation;
  function choose(i:number){select(i);zoom(false)}
  useEffect(()=>{
    if(!open||total<=1)return;
    const key=(e:KeyboardEvent)=>{
      if(e.key==='ArrowLeft'||e.key==='ArrowRight'){
        e.preventDefault();
        select(i=>(i+(e.key==='ArrowRight'?1:-1)+total)%total);
        zoom(false);
      }
    };
    window.addEventListener('keydown',key);
    return ()=>window.removeEventListener('keydown',key);
  },[open,total]);
  if(!photo)return null;
  const step=(delta:number)=>choose((current+delta+total)%total);
  return <figure className="post-gallery">
    {missing===photo.file ? <p className="hint">本地配图无法打开</p> :
      <button className="photo-stage" aria-label="放大配图" onClick={()=>{zoom(false);show(true)}}>
        <img src={url(current)} alt={name} onError={()=>failed(photo.file)}/>
      </button>}
    <figcaption>
      <div className="photo-caption">
        <a href={safeUrl(photo.postUrl)} target="_blank" rel="noreferrer">{name}<ArrowUpRight size={13}/></a>
        {total>1&&<span>{current+1} / {total}</span>}
      </div>
      {total>1&&<div className="thumbnails" role="group" aria-label="切换配图">
        {photos.map((p,i)=><button key={p.file} onClick={()=>choose(i)}
          aria-label={`第 ${i+1} 张 · ${p.caption||p.relation}`} aria-pressed={i===current} title={p.caption||p.relation}>
          <img src={url(i)} alt="" loading="lazy"/>
        </button>)}
      </div>}
    </figcaption>
    {open&&<Dialog title={name} className="image-viewer" onClose={()=>show(false)} tools={<>
      {total>1&&<>
        <IconButton icon={ChevronLeft} label="上一张" onClick={()=>step(-1)}/>
        <span aria-live="polite">{current+1} / {total}</span>
        <IconButton icon={ChevronRight} label="下一张" onClick={()=>step(1)}/>
      </>}
      <IconButton icon={original?Minus:Plus} label={original?'适应窗口':'原始尺寸'} onClick={()=>zoom(!original)}/>
    </>}>
      <button key={photo.file} className={'viewer-stage'+(original?' natural':'')} onClick={()=>zoom(!original)} aria-label="切换图片尺寸">
        <img src={url(current)} alt={name}/>
      </button>
    </Dialog>}
  </figure>
}

export function References({data:d,actions:a}:{data:DetailData;actions:CardActions}){
  const [expanded,toggle]=useState(false);
  if(!d.references?.length || d.trashed)return null;
  return <nav className="references" aria-label="相关收藏">
    <h3>相关收藏</h3>
    <div>
      {d.references.slice(0,expanded?undefined:3).map(r=><div className="reference" key={r.id}>
        <a href={'#item/'+r.id}><span>{r.title} <ArrowRight size={14}/></span><small>{r.reason}</small></a>
        <IconButton icon={Link2Off} size={15} label={'取消关联 · '+r.title} onClick={()=>a.unlink(d.id,r.id)}/>
      </div>)}
      {d.references.length>3 && <button className="inline" onClick={()=>toggle(!expanded)}>
        {expanded?'收起':`另有 ${d.references.length-3} 条`}</button>}
    </div>
  </nav>
}
