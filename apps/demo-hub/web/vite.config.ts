import path from 'node:path'
import tailwindcss from '@tailwindcss/vite'
import vue from '@vitejs/plugin-vue'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [vue(), tailwindcss()],
  resolve: {
    alias: {
      '@': path.resolve(import.meta.dirname, './src'),
    },
  },
  build: {
    outDir: path.resolve(import.meta.dirname, '../wwwroot'),
    emptyOutDir: true,
  },
  server: {
    proxy: {
      '/api': 'http://localhost:8094',
      '/auth': 'http://localhost:8094',
    },
  },
})
