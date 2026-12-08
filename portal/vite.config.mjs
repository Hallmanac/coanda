import { defineConfig } from 'vite';

// The bundle is served under /portal/ by the daemon, so every address it names is relative to the page. No asset is
// inlined as a data: address and no inline script is added, because the daemon's content security policy allows only
// files of the page's own origin.
export default defineConfig({
  base: './',
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    assetsInlineLimit: 0,
    modulePreload: { polyfill: false },
    sourcemap: false,
  },
  test: {
    environment: 'happy-dom',
    setupFiles: ['src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}', 'scripts/**/*.test.mjs'],
  },
});
