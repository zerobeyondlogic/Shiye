import {defineConfig} from 'vite';
export default defineConfig({
  build:{
    assetsInlineLimit:0,
    reportCompressedSize:false,
    rolldownOptions:{
      onLog(level,log,handler){
        // This client-only application has no React server component boundary.
        if (log.code==='MODULE_LEVEL_DIRECTIVE' && log.message.includes('use client')) return;
        handler(level,log);
      }
    }
  }
});
