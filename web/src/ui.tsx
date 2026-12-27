import { useEffect, useLayoutEffect, useRef, useState, type ReactNode, type ButtonHTMLAttributes } from 'react';
import { createPortal } from 'react-dom';
import { AlertCircle, CheckCircle2, CircleDashed, Clock3, LoaderCircle, X, type LucideIcon } from 'lucide-react';
import { busy, kinds, stages, type Kind, type Stage } from './model';

export function IconButton({icon:Icon, label, className='',size=18,...props}:
    ButtonHTMLAttributes<HTMLButtonElement> & {icon:LucideIcon; label:string;size?:number}) {
  return <button type="button" className={'icon-button '+className} title={label} aria-label={label} {...props}>
    <Icon size={size}/></button>;
}

export function Dialog({title, children, onClose, wide=false, sheet=false, footer, tools, className=''}:{
  title:string; children:ReactNode; onClose:()=>void; wide?:boolean; sheet?:boolean; footer?:ReactNode;
  tools?:ReactNode; className?:string
}) {
  const el = useRef<HTMLDialogElement>(null);
  const outside = useRef(false);
  useLayoutEffect(()=>{
    const modal = el.current!;
    modal.showModal();
    return ()=>modal.close();
  },[]);
  return createPortal(<dialog ref={el} aria-label={title} className={`dialog ${sheet?'sheet':''} ${wide?'wide':''} ${className}`}
      onCancel={e=>{e.preventDefault();e.stopPropagation();onClose()}}
      onMouseDown={e=>{outside.current=e.target===el.current}}
      onClick={e=>{if(outside.current && e.target===el.current)onClose(); outside.current=false}}>
    <div className="dialog-inner">
      {!sheet&&<header className="dialog-head">
        <h2>{title}</h2><div className="spacer"/>{tools}
        <IconButton icon={X} label="关闭" onClick={onClose} size={20}/>
      </header>}
      <div className="dialog-body">{children}</div>
      {footer && <div className="dialog-foot">{footer}</div>}
    </div>
  </dialog>,document.body);
}

export function Popover({button, children, label, className='', align='right', active=false}:{
  button:ReactNode; children:(close:()=>void)=>ReactNode; label:string; className?:string;align?:'left'|'right'; active?:boolean
}){
  const trigger = useRef<HTMLButtonElement>(null);
  const popup = useRef<HTMLDivElement>(null);
  const [show,set] = useState(false);
  const close = ()=> set(false);
  useLayoutEffect(()=>{
    if(!show || !trigger.current || !popup.current) return;
    const box = trigger.current.getBoundingClientRect(), dest=popup.current, rect=dest.getBoundingClientRect();
    const y = box.bottom + rect.height + 14 > window.innerHeight && box.top > rect.height + 14 ? box.top - rect.height - 5 : box.bottom+6;
    const x = align==='left' ? box.left : box.right-rect.width;
    dest.style.top = Math.max(8,Math.min(y,window.innerHeight-rect.height-8))+'px';
    dest.style.left = Math.max(8,Math.min(x,window.innerWidth-rect.width-8))+'px';
    const pointer=(e:Event)=>{
      if(!trigger.current?.contains(e.target as Node) && !dest.contains(e.target as Node))close();
    };
    const esc=(e:KeyboardEvent)=>{if(e.key==='Escape'){close();e.preventDefault();e.stopPropagation();trigger.current?.focus()}};
    const scroll=(e:Event)=>{
      if(dest.contains(e.target as Node))return;
      const moved=trigger.current?.getBoundingClientRect();
      if(!moved || Math.abs(moved.top-box.top)>1)close();
    };
    document.addEventListener('pointerdown',pointer,true);
    document.addEventListener('keydown',esc,true);
    window.addEventListener('scroll',scroll,true);
    window.addEventListener('resize',close);
    return ()=>{
      document.removeEventListener('pointerdown',pointer,true);
      document.removeEventListener('keydown',esc,true);
      window.removeEventListener('scroll',scroll,true);
      window.removeEventListener('resize',close);
    };
  },[show,align]);
  return <>
    <button type="button" ref={trigger} title={label} aria-label={label} aria-expanded={show}
      className={className + (show || active ? ' active':'')} onClick={e=>{e.stopPropagation();set(!show)}}>{button}</button>
    {show && createPortal(<div ref={popup} className="popover" onClick={e=>e.stopPropagation()}>{children(close)}</div>,
      trigger.current?.closest('dialog') || document.body)}
  </>;
}

export function Pill({stage}:{stage:Stage}) {
  const Icon = stage==='queued' ? Clock3 : busy(stage) ? LoaderCircle :
    stage==='ready' ? CheckCircle2 : stage==='saved' ? CircleDashed : AlertCircle;
  return <span className={'stage '+stage}><Icon size={14} className={busy(stage)&&stage!=='queued' ? 'spin':''}/>{stages[stage]}</span>;
}
export function KindIcon({kind,size=18}:{kind:Kind;size?:number}) {
  const Icon = kinds[kind].icon;
  return <span className={'kind-icon '+kind}><Icon size={size}/></span>
}

export function Tag({tag, choose, selected=false}:{tag:string;choose?:(v:string)=>void;selected?:boolean}) {
  const cls = 'tag'+(selected?' selected':'');
  return choose ? <button type="button" title={tag} className={cls} onClick={e=>{e.stopPropagation(); choose(tag)}}>{tag}</button>
    : <span title={tag} className={cls}>{tag}</span>;
}

export function Mark({value, query}:{value:string; query:string}) {
  const terms = query.trim().split(/\s+/).slice(0,12).map(v=>v.replace(/[.*+?^${}()|[\]\\]/g,'\\$&'));
  if(!query.trim())return <>{value}</>;
  return <>{value.split(new RegExp('('+terms.join('|')+')','gi')).map((v,i)=>i%2?<mark key={i}>{v}</mark>:v)}</>;
}

export function Empty({icon:Icon,title,note,children}:{icon:LucideIcon; title:string; note:string;children?:ReactNode}) {
  return <div className="empty"><div className="empty-icon"><Icon size={34} strokeWidth={1.6}/></div>
    <h3>{title}</h3><p>{note}</p>{children}</div>;
}

export type Notice = {message:string;action?:string;click?:()=>void;id:number};
export function ToastView({current, clear}:{current:Notice;clear:()=>void}) {
  const [parent,setParent] = useState<Element>(document.body);
  useEffect(()=>{
    const select = ()=>setParent(Array.from(document.querySelectorAll('dialog[open]')).pop() || document.body);
    select();
    const observer = new MutationObserver(select);
    observer.observe(document.body,{childList:true,subtree:false});
    return ()=>observer.disconnect();
  },[current]);
  return createPortal(<div key={current.id} className="toast" role="status">
    <span>{current.message}</span>
    {current.action && <button onClick={()=>{clear();current.click?.()}}>{current.action}</button>}
    <IconButton icon={X} label="关闭提示" onClick={clear} size={15}/>
  </div>,parent);
}
