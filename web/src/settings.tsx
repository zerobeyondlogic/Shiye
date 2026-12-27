import { useState } from 'react';
import { Bell, BookOpen, Bot, BookmarkPlus, ChevronRight, Download, FileUp, FolderOpen, GitFork, Image,
  ChartNoAxesColumn, Power, RefreshCw, Palette, MessagesSquare, Link2, type LucideIcon } from 'lucide-react';
import { api, codexNames, explain, post, type CodexState, type Settings, type Theme, type Toast } from './model';
import {ProviderPanel} from './provider';
import { Dialog, IconButton } from './ui';

function Toggle({checked, name, note, disabled, onChange, icon:Icon}:{
  checked:boolean;name:string;note:string;disabled?:boolean;onChange:()=>void;icon:LucideIcon
}){
  return <button className="pref-row" aria-label={name} role="switch" aria-checked={checked} disabled={disabled} onClick={onChange}>
    <Icon size={19}/><span><strong>{name}</strong><small>{note}</small></span><span className={'switch '+(checked?'on':'')}><i/></span>
  </button>
}
export function SettingsDialog({settings:s,setSettings,onClose,openFolder,checkCodex,codex,theme,setTheme,toast,importFile,showUsage}:{
 showUsage:()=>void;settings:Settings;setSettings:(s:Settings)=>void;onClose:()=>void;openFolder:()=>void;checkCodex:()=>void;
 codex:CodexState;theme:Theme;setTheme:(t:Theme)=>void;toast:Toast;importFile:()=>void;
}){
  const local=s.analysis.provider==='local',cli=s.analysis.provider==='codex';
  const [pending,working]=useState(false);
  const [destination,setDest]=useState('');
  const [exporting,write] = useState(false);
  const toggle=async (k:keyof Settings)=>{
    working(true);
    try {setSettings(await api<Settings>('/settings','PATCH',{[k]:!s[k]}))}
    catch(e){toast(explain(e))}finally{working(false)}
  };
  const save=async ()=>{
    write(true);
    try {const result=await post<{folder:string}>('/export'); setDest(result.folder)}
    catch(e){toast(explain(e))}finally{write(false)}
  };
  return <Dialog title="设置" onClose={onClose} wide className="settings-dialog">
    <section className="settings-section">
      <div className="health-row">
        <span className="health-label"><i className={'status-dot '+(cli?codex:local?'checking':'connected')}/>{cli?codexNames[codex]:s.analysis.label}</span>
        <span className="health-label"><i className={'status-dot '+(s.git?'connected':'missing')}/>{s.git?'Git 可用':'未找到 Git'}</span>
        <div className="spacer"/><button className="inline" onClick={showUsage}><ChartNoAxesColumn size={16}/>用量统计</button>
        {cli&&<IconButton label="重新检测" icon={RefreshCw} size={16} onClick={checkCodex} className={codex==='checking'?'checking':''}/>}
      </div>
      <ProviderPanel settings={s} update={setSettings}/>
      <h3>常规</h3>
      <div className="pref-box">
        <Toggle name="开机自启动" note="登录 Windows 后在托盘静默运行" checked={s.autoStart} disabled={!s.canStart||pending} icon={Power} onChange={()=>toggle('autoStart')}/>
        <Toggle name="完成通知" note="在后台完成处理时显示桌面通知" checked={s.notifications} disabled={pending} icon={Bell} onChange={()=>toggle('notifications')}/>
        <div className="pref-row appearance">
          <Palette size={19}/><span><strong>外观</strong></span>
          <div className="segmented">
            {([['system','跟随系统'],['light','日间'],['dark','夜间']] as [Theme,string][]).map(([v,label])=>
              <button key={v} title={label} aria-label={label} aria-pressed={v===theme} className={v===theme?'on':''} onClick={()=>setTheme(v)}>{label}</button>)}
          </div>
        </div>
      </div>
      <h3>内容处理</h3>
      <div className="pref-box">
        <Toggle name="自动分析" note={local?'选择分析服务后可用':`由 ${s.analysis.label} 分析正文、分享文案和源码节选`} checked={s.autoAnalyze} icon={Bot} disabled={pending||local} onChange={()=>toggle('autoAnalyze')}/>
        <Toggle name="关联收藏" note="分析后自动关联同一仓库，内容相近时由模型比对摘要和关键词" checked={s.autoLink} icon={Link2} disabled={pending||local} onChange={()=>toggle('autoLink')}/>
        <Toggle name="自动克隆公开仓库" note="保存默认分支。GitHub 仓库过大时尝试跳过大文件，不运行下载的代码" checked={s.autoClone} icon={GitFork} disabled={pending} onChange={()=>toggle('autoClone')}/>
        <Toggle name="读取 X 引用与回复" note={cli?'查询公开讨论索引和 FxTwitter，必要时由 Codex 查找来源':'查询公开讨论索引，用 FxTwitter 补全截断的长文'} checked={s.readXThread} icon={MessagesSquare} disabled={pending} onChange={()=>toggle('readXThread')}/>
        <Toggle name="读取 B 站置顶评论" note="核对视频和 UP 主身份，提取作者置顶的项目链接" checked={s.readBiliPins} icon={MessagesSquare} disabled={pending} onChange={()=>toggle('readBiliPins')}/>
        <Toggle name="保存封面和配图" note="X 配图通过公开帖号向 FxTwitter 查询，原图保存在本机" checked={s.captureCovers} icon={Image} disabled={pending} onChange={()=>toggle('captureCovers')}/>
      </div>
      <h3>收藏库</h3>
      <div className="pref-box">
        <button className="pref-row" onClick={openFolder}><FolderOpen size={19}/><span><strong>本地目录</strong><small>{s.root}</small></span><ChevronRight size={18}/></button>
        <button className="pref-row" onClick={()=>post('/clipper').catch(e=>toast(explain(e)))}><BookmarkPlus size={19}/><span><strong>浏览器收藏按钮</strong>
          <small>从正在浏览的页面提取选区或可见正文，适合需要登录的帖子</small></span><ChevronRight size={18}/></button>
        <button className="pref-row" onClick={importFile}><FileUp size={19}/><span><strong>导入内容</strong><small>浏览器书签 HTML、纯文本或 Markdown 文件</small></span><ChevronRight size={18}/></button>
        <button className="pref-row" onClick={save} disabled={exporting}><Download size={19}/><span><strong>导出书签与报告</strong>
          <small>生成 HTML 书签和包含原始输入、报告及笔记的 JSON，跳过回收站</small></span><ChevronRight size={18}/></button>
        {destination && <div className="export-ok">已导出到 {destination}<button className="inline" onClick={()=>post('/exports/open').catch(e=>toast(explain(e)))}>打开目录</button></div>}
      </div>
      <details className="help-more">
        <summary><BookOpen size={16}/>快捷操作与数据说明</summary>
        <p>按 Ctrl + K 搜索，Ctrl + N 添加收藏。在列表中按 Ctrl + V 可以预填剪贴板里的内容。编辑时按 Ctrl + Enter 保存。</p>
        <p>右键托盘图标可直接收藏剪贴板文字或链接。关闭窗口不会退出程序。点击托盘菜单里的“退出拾页”会停止处理，下次启动时继续。</p>
        <p>正文和原始输入在本地保存。分析和关联会使用所选服务的额度，私人笔记不参与。请勿提交凭据或机密资料。</p>
        <p>长文可能节选分析。公开帖子若需登录，可手动补充原文。回收站不删除本地文件。备份请退出应用后复制整个收藏库，包含隐藏目录 .拾页。</p>
      </details>
      <p className="version">拾页 · v{s.version}</p>
    </section>
  </Dialog>
}
