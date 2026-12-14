import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { resolve } from 'path';

// Pages served by the relay at cardroid.leesugano.space (see relay/Dockerfile):
//   guest.html    → /          passengers (search & queue songs)
//   controle.html → /controle  the owner's full remote (same RemoteApp as the MI 8 Lite, over the internet)
// `npm run dev:guest` proxies /guest and /api to a relay running locally on :3000.
export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    outDir: 'dist/guest',
    emptyOutDir: true,
    target: 'es2019',
    rollupOptions: {
      input: {
        guest: resolve(__dirname, 'guest.html'),
        controle: resolve(__dirname, 'controle.html'),
      },
    },
  },
  server: {
    proxy: {
      '/guest': { target: 'ws://localhost:3000', ws: true },
      '/api': 'http://localhost:3000',
      '/healthz': 'http://localhost:3000',
    },
  },
});
