import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath, URL } from 'node:url'

const api = process.env.VISIONGATE_API ?? 'http://localhost:5090'

export default defineConfig({
  plugins: [vue()],
  // 相對路徑：站台可以放在根目錄或子路徑（IIS 虛擬目錄），實際路徑由後端換掉 index.html 的 <base href>
  base: './',
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
      // 直接引用 Monaco 的 ESM 原始檔，只打包需要的功能（略過 package exports 的限制）
      'monaco-esm': fileURLToPath(new URL('./node_modules/monaco-editor/esm/vs', import.meta.url)),
    },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: api, changeOrigin: false },
      '/openapi': { target: api, changeOrigin: false },
      '/healthz': { target: api, changeOrigin: false },
    },
  },
  build: {
    outDir: '../src/VisionGate.Api/wwwroot',
    emptyOutDir: true,
    // Monaco 編輯器約 3 MB，只在辨識設定頁才載入
    chunkSizeWarningLimit: 4000,
  },
})
