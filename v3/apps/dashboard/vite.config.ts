import { defineConfig } from 'vite';
import preact from '@preact/preset-vite';
import { fileURLToPath } from 'node:url';

// base './' keeps asset URLs relative so the build works from the WebView2 virtual host and from the host's Kestrel root.
export default defineConfig({
  base: './',
  plugins: [preact()],
  resolve: { alias: { '@ui': fileURLToPath(new URL('../../packages/ui/src', import.meta.url)) } },
  server: { fs: { allow: ['../..'] } },
  build: { outDir: 'dist', emptyOutDir: true, target: 'es2022' },
});
