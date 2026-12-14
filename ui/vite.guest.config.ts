import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { resolve } from 'path';

// Passenger page served by the relay at cardroid.leesugano.space (see relay/Dockerfile).
// `npm run dev:guest` proxies /guest and /api to a relay running locally on :3000.
export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    outDir: 'dist/guest',
    emptyOutDir: true,
    target: 'es2019',
    rollupOptions: {
      input: resolve(__dirname, 'guest.html'),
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
