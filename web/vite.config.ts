/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { mockApiPlugin } from './mock/vitePlugin.ts';

// Modes:
//   vite              real API: /api is proxied to the New Day server (Aspire passes its URL)
//   vite --mode mock  local mock API and dev sign-in, no server needed (also NEWDAY_MOCK=1)
export default defineConfig(({ command, mode }) => {
  const useMock = mode === 'mock' || process.env.NEWDAY_MOCK === '1';
  // The mock and its dev sign-in exist only on the dev server. A production bundle with dev sign-in
  // would show a "pick a user" page against a real server, so building one is refused.
  if (command === 'build' && useMock) {
    throw new Error('Refusing to build with the mock API (mode "mock" or NEWDAY_MOCK=1): dev sign-in must never ship.');
  }
  // Aspire's WithReference(server) passes the server URL as services__server__http__0.
  const apiTarget = process.env.NEWDAY_API_URL ?? process.env.services__server__http__0 ?? 'http://localhost:5180';
  const port = Number(process.env.PORT ?? 5173);

  return {
    plugins: [react(), ...(useMock ? [mockApiPlugin()] : [])],
    define: {
      __NEWDAY_MOCK__: JSON.stringify(useMock),
    },
    server: {
      port,
      strictPort: true,
      proxy: useMock
        ? undefined
        : {
            '/api': {
              target: apiTarget,
              changeOrigin: true,
              rewrite: (path) => path.replace(/^\/api/, ''),
            },
          },
    },
    preview: { port },
    build: {
      rolldownOptions: {
        output: {
          // Third-party code in its own chunk: it changes less often than ours (better caching), and
          // neither chunk passes Vite's 500 kB warning.
          codeSplitting: { groups: [{ name: (id: string) => (id.includes('node_modules') ? 'vendor' : null) }] },
        },
      },
    },
    test: {
      environment: 'jsdom',
      globals: true,
      setupFiles: ['./vitest.setup.ts'],
      include: ['src/**/*.test.{ts,tsx}', 'mock/**/*.test.ts'],
      css: false,
      // Above the 4 s Testing Library wait (vitest.setup.ts), so a slow findBy fails with its own message, not a timeout.
      testTimeout: 15_000,
    },
  };
});
