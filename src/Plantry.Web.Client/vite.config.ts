import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

const apiTarget =
  process.env['services__plantry-web__https__0'] ??
  process.env['services__plantry-web__http__0'] ??
  'https://localhost:7083';

export default defineConfig(({ command }) => ({
  plugins: [react()],
  base: command === 'build' ? '/spa/' : '/',
  build: {
    outDir: '../Plantry.Web/wwwroot/spa',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: Number(process.env.PORT ?? 5173),
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true, secure: false },
      '/openapi': { target: apiTarget, changeOrigin: true, secure: false },
      '/fonts': { target: apiTarget, changeOrigin: true, secure: false },
      '/Dev': { target: apiTarget, changeOrigin: true, secure: false },
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test/setup.ts'],
  },
}));
