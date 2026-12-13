import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// The API runs on 127.0.0.1:5080. Dev uses port 5174 on purpose: the orangecastle
// tunnel already sends tabletop.orangecastle.games to port 5173 with no sign-in.
export default defineConfig({
  plugins: [react()],
  server: {
    host: '127.0.0.1',
    port: 5174,
    strictPort: true,
    proxy: { '/api': 'http://127.0.0.1:5080' },
  },
  build: {
    outDir: '../src/FamilyDocs.Api/wwwroot',
    emptyOutDir: true,
  },
})
