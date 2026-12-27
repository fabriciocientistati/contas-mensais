import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { VitePWA } from 'vite-plugin-pwa'

const proxy = {
  '/api': {
    target: 'http://127.0.0.1:5179',
    changeOrigin: false,
    rewrite: (path: string) => path.replace(/^\/api/, ''),
  },
}
export default defineConfig({
  server: { host: '127.0.0.1', port: 3000, proxy },
  preview: { host: '127.0.0.1', proxy },
  build: {
    rollupOptions: {
      output: {
        assetFileNames: (asset) =>
          asset.names.includes('por.traineddata.gz')
            ? 'assets/ocr-v7/por.traineddata.gz'
            : 'assets/[name]-[hash][extname]',
      },
    },
  },
  plugins: [
    react(),
    VitePWA({
      registerType: 'prompt',
      includeAssets: ['contas-mensais-icon.svg', 'apple-touch-icon.png'],
      workbox: {
        importScripts: ['due-push.js'],
        navigateFallbackDenylist: [/^\/api\//, /^\/_local/],
        globPatterns: ['**/*.{js,css,html,svg,png,woff2}'],
        globIgnores: ['**/tesseract-core-*', '**/pdf.worker-*', '**/worker.min-*'],
        cleanupOutdatedCaches: true,
      },
      manifest: {
        name: 'Contas Mensais',
        short_name: 'Contas',
        lang: 'pt-BR',
        description: 'Controle suas finanças pessoais.',
        theme_color: '#08785f',
        background_color: '#f5f7f9',
        display: 'standalone',
        start_url: '/',
        icons: [
          { src: '/pwa-192x192.png', sizes: '192x192', type: 'image/png' },
          { src: '/pwa-512x512.png', sizes: '512x512', type: 'image/png' },
          { src: '/contas-mensais-icon.svg', sizes: 'any', type: 'image/svg+xml' },
        ],
      },
    }),
  ],
})
