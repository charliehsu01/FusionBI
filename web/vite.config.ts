import { copyFileSync, existsSync, mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath, URL } from 'node:url'
import { build, defineConfig, type Plugin } from 'vite'
import vue from '@vitejs/plugin-vue'

/** 把 echarts.min.js 複製到 wwwroot/vendor，後端匯出「獨立 HTML」時會內嵌它（離線也能開）。 */
function vendorEcharts(): Plugin {
  return {
    name: 'fusionbi-vendor-echarts',
    apply: 'build',
    closeBundle() {
      const src = createRequire(import.meta.url).resolve('echarts/dist/echarts.min.js')
      const dir = fileURLToPath(new URL('../src/FusionBI.Api/wwwroot/vendor/', import.meta.url))
      mkdirSync(dir, { recursive: true })
      copyFileSync(src, dir + 'echarts.min.js')
    },
  }
}

/**
 * 內建組件（熱力圖、甘特圖…）的繪圖程式另外打包成 wwwroot/vendor/fusion-visuals.js，
 * 後端匯出「獨立 HTML」時內嵌它，畫面和報表上完全一樣。開發模式下改了 src/visuals 會自動重新打包。
 */
function fusionVisuals(): Plugin {
  const entry = fileURLToPath(new URL('./src/visuals/export.ts', import.meta.url))
  const outDir = fileURLToPath(new URL('../src/FusionBI.Api/wwwroot/vendor/', import.meta.url))
  // 檔案還沒寫完（例如剛 git pull）時先跳過，等檔案出現再打包
  const bundle = () => !existsSync(entry) ? Promise.resolve() : build({
    configFile: false,
    logLevel: 'warn',
    build: {
      lib: { entry, name: 'FusionVisualsBundle', formats: ['iife'], fileName: () => 'fusion-visuals.js' },
      outDir,
      emptyOutDir: false,
      minify: true,
      copyPublicDir: false,
    },
  }).catch(e => console.error('[fusion-visuals]', e))
  return {
    name: 'fusionbi-visuals-bundle',
    async closeBundle() { if (this.environment?.config.command !== 'serve') await bundle() },
    configureServer(server) {
      void bundle()
      const onFile = (f: string) => { if (f.replace(/\\/g, '/').includes('/src/visuals/')) void bundle() }
      server.watcher.on('change', onFile)
      server.watcher.on('add', onFile)
    },
  }
}

// 開發：/api 轉到 ASP.NET Core（:5080）。build：輸出到 API 的 wwwroot，由後端一起提供。
export default defineConfig({
  // 相對路徑：資源位置由 index.html 的 <base href> 決定，同一份建置可放在任何子路徑（IIS 虛擬目錄）
  base: './',
  plugins: [vue(), vendorEcharts(), fusionVisuals()],
  resolve: {
    alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
  },
  server: {
    port: 5173,
    // 開發用：讓同網段的其他電腦也能連進來（用 IP 或主機名稱都可以）。只影響 npm run dev，正式部署不會用到
    host: '0.0.0.0',
    allowedHosts: true,
    proxy: { '/api': 'http://localhost:5080', '/healthz': 'http://localhost:5080' },
  },
  build: {
    outDir: '../src/FusionBI.Api/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 2000,
  },
})
