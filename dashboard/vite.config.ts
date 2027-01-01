import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig, loadEnv } from 'vite';

export default defineConfig(({ mode }) => {
  // 127.0.0.1 rather than localhost: on Windows a refused IPv6 attempt delays every new connection.
  const api = loadEnv(mode, '.', 'OMNIGATE_').OMNIGATE_API_URL ?? 'http://127.0.0.1:5080';
  return {
    plugins: [react(), tailwindcss()],
    // The API sends no CORS headers, so the browser must see a single origin. nginx does the same in Docker.
    server: { proxy: { '/admin': api, '/v1': api } },
  };
});
