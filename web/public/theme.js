(()=>{
  let value;
  try {value=localStorage.getItem('shiye.theme')}catch{}
  document.documentElement.dataset.theme = (value==='dark'||value==='light') ? value :
    matchMedia('(prefers-color-scheme: dark)').matches?'dark':'light';
})();
