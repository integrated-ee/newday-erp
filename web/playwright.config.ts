import { defineConfig, devices } from '@playwright/test';

// Smoke tests run against the Vite dev server in mock mode: no .NET server, no token service.
const port = Number(process.env.E2E_PORT ?? 5199);

export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  retries: process.env.CI ? 1 : 0,
  forbidOnly: Boolean(process.env.CI),
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: `http://localhost:${port}`,
    locale: 'en-GB',
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
  },
  projects: [
    { name: 'chromium', grepInvert: /@screenshots/, use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
    // npm run screenshots: images for pull requests, written to docs/design/screenshots.
    { name: 'screenshots', grep: /@screenshots/, use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
  ],
  webServer: {
    command: `npx vite --mode mock --port ${port} --strictPort`,
    url: `http://localhost:${port}`,
    reuseExistingServer: !process.env.CI,
    timeout: 120_000,
  },
});
