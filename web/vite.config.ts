import { copyFileSync, mkdirSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath, URL } from 'node:url'
import { defineConfig, type Plugin } from 'vite'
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

// 開發：/api 轉到 ASP.NET Core（:5080）。build：輸出到 API 的 wwwroot，由後端一起提供。
export default defineConfig({
  // 相對路徑：資源位置由 index.html 的 <base href> 決定，同一份建置可放在任何子路徑（IIS 虛擬目錄）
  base: './',
  plugins: [vue(), vendorEcharts()],
  resolve: {
    alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
  },
  server: {
    port: 5173,
    proxy: { '/api': 'http://localhost:5080', '/healthz': 'http://localhost:5080' },
  },
  build: {
    outDir: '../src/FusionBI.Api/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 2000,
  },
})
