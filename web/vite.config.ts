import { fileURLToPath, URL } from 'node:url'
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// 開發：/api 轉到 ASP.NET Core（:5080）。build：輸出到 API 的 wwwroot，由後端一起提供。
export default defineConfig({
  // 相對路徑：資源位置由 index.html 的 <base href> 決定，同一份建置可放在任何子路徑（IIS 虛擬目錄）
  base: './',
  plugins: [vue()],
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
