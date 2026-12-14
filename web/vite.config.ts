import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// The API runs on 127.0.0.1:5080. Dev uses port 5174 because 5173 is already taken
// on MIRIAM by another app.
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
