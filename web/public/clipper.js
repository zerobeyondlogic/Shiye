function captureIntoShiye(destination){
  const url=location.href;
  if(!/^https?:/.test(url)){alert('请在普通网页上使用拾页书签。');return}
  const selected=String(window.getSelection()||'').trim();
  let content=selected;
  const host=location.hostname;
  const text=(el)=>el?.innerText?.trim()||'';
  if(!content&&/(^|\.)(x|twitter)\.com$/i.test(host)){
    const id=location.pathname.match(/\/status\/(\d+)/)?.[1];
    const post=Array.from(document.querySelectorAll('article[data-testid="tweet"]'))
        .find(a=>id&&Array.from(a.querySelectorAll('a[href]')).some(l=>l.pathname.endsWith('/status/'+id)&&l.querySelector('time')));
    if(post)content=[text(post.querySelector('[data-testid="User-Name"]')),text(post.querySelector('[data-testid="tweetText"]'))].filter(Boolean).join('\n');
  }else if(!content&&/(^|\.)xiaohongshu\.com$/i.test(host)){
    content=[text(document.querySelector('#detail-title,.note-content .title')),text(document.querySelector('#detail-desc,.note-content .desc'))].filter(Boolean).join('\n');
  }else if(!content){
    content=text(document.querySelector('#js_content,#article_content,[itemprop=articleBody],article'));
  }
  const payload=content?[url,content.slice(0,100000)].join('\n\n'):url;
  const params=new URLSearchParams({content:payload,source:'clipper'});
  window.open(destination+'/#add?'+params.toString(),'_blank','noopener,noreferrer');
}
const command='javascript:('+captureIntoShiye.toString()+')('+JSON.stringify(location.origin)+');void 0';
const link=document.getElementById('mark'),statusLine=document.getElementById('status');
link.setAttribute('href',command);
link.addEventListener('click',event=>{event.preventDefault();statusLine.textContent='把收藏按钮拖到书签栏，然后在你要收藏的页面点击该书签。'});
document.getElementById('copy').addEventListener('click',async()=>{
  try {await navigator.clipboard.writeText(command);statusLine.textContent='已复制。请将它粘贴到新书签的网址栏。'}
  catch{statusLine.textContent='请直接拖动收藏按钮到浏览器书签栏。'}
});
