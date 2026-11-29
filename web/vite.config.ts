import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import path from 'path';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: path.resolve(__dirname, '../server/Lumina.Server/wwwroot'),
    emptyOutDir: true
  },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: 'http://localhost:8096', changeOrigin: true },
      '/hubs': { target: 'http://localhost:8096', ws: true, changeOrigin: true }
    }
  }
});
