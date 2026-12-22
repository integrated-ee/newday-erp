import { defineConfig, devices } from '@playwright/test';

// The Slice 1 acceptance test (docs/specs/slice-1.md) on the real stack: the shipped server
// (tools/NewDay.E2EHost: the server Aspire runs, on a throwaway PostgreSQL 17 in Docker, seeded with
// the dev tenant, its users, the demo company and its demo data) and the web app (Vite, no mock)
// signing in with the server's token service. Needs the .NET 10 SDK, Node and Docker.
//
//   npm run test:e2e:real
//
// The server starts on E2E_SERVER_PORT (5181) and the web app on E2E_WEB_PORT (5174), so a local
// `aspire run` on 5180/5173 can keep running.
const serverPort = Number(process.env.E2E_SERVER_PORT ?? 5181);
const webPort = Number(process.env.E2E_WEB_PORT ?? 5174);
// Extra `dotnet run` arguments: local CI passes `-c Release --no-build` to run the host from its Release build instead
// of building it again in Debug (#422).
const hostRunArgs = process.env.E2E_HOST_RUN_ARGS ? `${process.env.E2E_HOST_RUN_ARGS} ` : '';
const server = `http://localhost:${serverPort}`;
const web = `http://localhost:${webPort}`;

export default defineConfig({
  testDir: './e2e-real',
  // Throwaway (#116): only the look at the approval card.
  testMatch: 'approval-card-look.spec.ts',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: Boolean(process.env.CI),
  timeout: 180_000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['list'], ['html', { open: 'never', outputFolder: 'playwright-report-real' }]] : 'list',
  outputDir: 'test-results-real',
  use: {
    baseURL: web,
    locale: 'en-GB',
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  metadata: { server, web },
  projects: [{ name: 'real', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } }],
  webServer: [
    {
      // Builds and runs the E2E host; the first run pulls postgres:17.
      command: `dotnet run --project ../tools/NewDay.E2EHost ${hostRunArgs}-- --urls ${server} --web-origin ${web}`,
      url: `${server}/health`,
      reuseExistingServer: false,
      timeout: 600_000,
      stdout: 'ignore',
      stderr: 'pipe',
      env: {
        Identity__Entra__Fake__Enabled: 'true',
        Identity__Entra__Fake__Tenants__0__Id: '11111111-1111-4111-8111-111111111111',
        Identity__Entra__Fake__Tenants__0__Name: 'Example',
        Identity__Entra__Fake__Tenants__0__Users__0__ObjectId: '22222222-2222-4222-8222-222222222221',
        Identity__Entra__Fake__Tenants__0__Users__0__Email: 'mari@example.test',
        Identity__Entra__Fake__Tenants__0__Users__0__Name: 'Mari Kask',
        Identity__Entra__Fake__Tenants__0__Users__0__Amr__0: 'pwd',
        Identity__Entra__Fake__Tenants__0__Users__0__Amr__1: 'mfa',
        Identity__Entra__Fake__Tenants__0__Users__1__ObjectId: '22222222-2222-4222-8222-222222222222',
        Identity__Entra__Fake__Tenants__0__Users__1__Email: 'peeter@example.test',
        Identity__Entra__Fake__Tenants__0__Users__1__Name: 'Peeter Saar',
        Identity__Entra__Fake__Tenants__0__Users__1__Amr__0: 'pwd',
        Identity__Entra__Fake__Tenants__0__Users__1__Amr__1: 'mfa',
      },
    },
    {
      command: `npx vite --port ${webPort} --strictPort`,
      url: web,
      reuseExistingServer: false,
      timeout: 120_000,
      env: {
        NEWDAY_MOCK: '0',
        NEWDAY_API_URL: server,
        VITE_OIDC_AUTHORITY: server,
      },
    },
  ],
});
