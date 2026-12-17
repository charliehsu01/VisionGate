import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath, URL } from 'node:url'

const api = process.env.VISIONGATE_API ?? 'http://localhost:5090'

export default defineConfig({
  plugins: [vue()],
  // 相對路徑：站台可以放在根目錄或子路徑（IIS 虛擬目錄），實際路徑由後端換掉 index.html 的 <base href>
  base: './',
  resolve: {
    alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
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
    chunkSizeWarningLimit: 800,
  },
})
