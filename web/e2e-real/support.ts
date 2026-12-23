import { createHash, randomBytes } from 'node:crypto';
import { dirname, resolve } from 'node:path';
import { expect, test, type APIRequestContext, type Browser, type Locator, type Page } from '@playwright/test';

// Helpers of the Slice 1 acceptance test on the real stack (playwright.real.config.ts): the server and
// the web app the config started, signing in through the server's token service, REST and MCP calls.

/** The seeded demo company "Demo OÜ" of the dev tenant (DevTenant.DemoCompanyId). */
export const DEMO_COMPANY = '0d000000-0000-4000-8000-0000000000c1';

/** accountant@dev's person id and the MCP agent principal the accountant owns (DevTenant). */
export const ACCOUNTANT_PERSON = '0d000000-0000-4000-8000-0000000000a2';
export const MCP_AGENT = '0d000000-0000-4000-8000-0000000000b1';

export function servers() {
  const metadata = test.info().config.metadata as { server?: string; web?: string };
  if (!metadata.server || !metadata.web) throw new Error('playwright.real.config.ts must set metadata.server and metadata.web');
  return { server: metadata.server, web: metadata.web };
}

/** docs/design/screenshots/<name>.png at the repo root, wherever Playwright runs from. */
export function screenshotPath(name: string): string {
  const config = test.info().config.configFile;
  const webDir = config ? dirname(config) : process.cwd();
  return resolve(webDir, '..', 'docs', 'design', 'screenshots', `${name}.png`);
}

/** A name nobody else in this run uses (tests share the database). */
export function unique(prefix: string): string {
  return `${prefix} ${Date.now().toString(36)}${randomBytes(2).toString('hex')}`;
}

/** Today as the web app sees it (Europe/Tallinn), YYYY-MM-DD, plus `days`. */
export function tallinnDate(days = 0): string {
  const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Tallinn', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
  const date = new Date(`${today}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}

/** English UI in every test. */
export async function useEnglish(page: Page) {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
}

/** The web app's sign-in: "Sign in" → the server's dev sign-in page → back home, signed in. */
export async function signInUi(page: Page, user = 'accountant@dev') {
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Sign in to New Day' })).toBeVisible();
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await page.getByRole('button', { name: new RegExp(user.replace('.', '\\.')) }).click();
  // The Home link is always shown; the lists sit in collapsible sections (reports-and-navigation-ui RN60, #365).
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Home', exact: true })).toBeVisible({ timeout: 30_000 });
}

/** Opens a section of the main navigation (RN60): clicks its heading only when it is not open yet. */
export async function openSection(page: Page, name: string) {
  const heading = page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

/** A link, or a link-styled button, with this name. */
export const linkOrButton = (scope: Page | Locator, name: string | RegExp) =>
  scope
    .getByRole('link', { name, exact: typeof name === 'string' })
    .or(scope.getByRole('button', { name, exact: typeof name === 'string' }));

/** A journal-lines table row by account: cells are account, description, debit, credit. */
export function journalRow(table: Locator, account: string): Locator {
  return table.getByRole('row').filter({ has: table.page().getByRole('cell', { name: new RegExp(`^${account}\\b`) }) });
}

// ---- OAuth (authorization code + PKCE) without the web app ---------------------------------------------

interface AuthorizeOptions {
  clientId: string;
  redirectUri: string;
  scope: string;
  user: string;
  resource?: string;
  /** Click "Allow" on the consent page (MCP clients). */
  consent?: boolean;
}

/**
 * Drives the server's authorize endpoint in a fresh browser context (no shared cookies): signs in on the dev
 * page, accepts consent if asked, captures the code from the redirect to `redirectUri` (nothing needs to
 * listen there) and redeems it at /connect/token.
 */
export async function accessToken(browser: Browser, request: APIRequestContext, options: AuthorizeOptions): Promise<string> {
  const { server } = servers();
  const verifier = randomBytes(32).toString('base64url');
  const challenge = createHash('sha256').update(verifier).digest('base64url');
  const authorize = new URL('/connect/authorize', server);
  authorize.searchParams.set('client_id', options.clientId);
  authorize.searchParams.set('redirect_uri', options.redirectUri);
  authorize.searchParams.set('response_type', 'code');
  authorize.searchParams.set('scope', options.scope);
  authorize.searchParams.set('state', randomBytes(8).toString('hex'));
  authorize.searchParams.set('code_challenge', challenge);
  authorize.searchParams.set('code_challenge_method', 'S256');
  if (options.resource) authorize.searchParams.set('resource', options.resource);

  const context = await browser.newContext();
  try {
    const page = await context.newPage();
    const atCallback = (url: string) => url.startsWith(options.redirectUri);
    await page.route((url) => atCallback(url.href), (route) => route.fulfill({ status: 200, contentType: 'text/plain', body: 'callback' }));
    const callback = page.waitForRequest((r) => atCallback(r.url()), { timeout: 30_000 });
    await page.goto(authorize.toString());
    await page.getByRole('button', { name: new RegExp(options.user.replace('.', '\\.')) }).click();
    if (options.consent) {
      await expect(page.getByText(/Allow .* to act for you\?/)).toBeVisible();
      await page.getByRole('button', { name: 'Allow', exact: true }).click();
    }
    const code = new URL((await callback).url()).searchParams.get('code');
    expect(code, 'the authorize endpoint must redirect back with a code').toBeTruthy();

    const token = await request.post(new URL('/connect/token', server).toString(), {
      form: {
        grant_type: 'authorization_code',
        code: code!,
        redirect_uri: options.redirectUri,
        client_id: options.clientId,
        code_verifier: verifier,
      },
    });
    const body = (await token.json()) as { access_token?: string };
    expect(token.ok(), `the token endpoint must redeem the code; got ${token.status()} ${JSON.stringify(body)}`).toBe(true);
    return body.access_token!;
  } finally {
    await context.close();
  }
}

/** accountant@dev on the web client (first party: no consent page). */
export function webToken(browser: Browser, request: APIRequestContext, user = 'accountant@dev', scope = 'openid customer.write sales.post') {
  return accessToken(browser, request, { clientId: 'newday-web', redirectUri: `${servers().web}/signin-callback`, scope, user });
}

/**
 * accountant@dev's MCP agent (newday-mcp, loopback redirect on any port, consent). This waits for the page that asks for the
 * consent, and the server remembers one for its scopes: each test needs a `scope` that no test before it was allowed.
 */
export function mcpToken(browser: Browser, request: APIRequestContext, scope = 'openid customer.write sales.post') {
  const { server } = servers();
  return accessToken(browser, request, {
    clientId: 'newday-mcp',
    redirectUri: 'http://127.0.0.1:53682/callback',
    scope,
    resource: `${server}/mcp`,
    user: 'accountant@dev',
    consent: true,
  });
}

// ---- REST and MCP -----------------------------------------------------------------------------------

export function rest(token: string, company: string | null = DEMO_COMPANY) {
  const headers: Record<string, string> = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
  if (company) headers['X-Company-Id'] = company;
  return headers;
}

export interface McpResponse {
  result?: { structuredContent?: any; content?: { type: string; text?: string }[]; isError?: boolean; tools?: { name: string }[] };
  error?: { code: number; message: string };
}

let mcpId = 0;

/** One JSON-RPC call over Streamable HTTP (stateless); the answer is JSON or SSE `data:` lines. */
export async function mcp(request: APIRequestContext, token: string, method: string, params: unknown): Promise<McpResponse> {
  const { server } = servers();
  const response = await request.post(`${server}/mcp`, {
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json', Accept: 'application/json, text/event-stream' },
    data: JSON.stringify({ jsonrpc: '2.0', id: ++mcpId, method, params }),
  });
  const text = await response.text();
  expect(response.ok(), `MCP ${method} must answer 200; got ${response.status()}: ${text}`).toBe(true);
  if ((response.headers()['content-type'] ?? '').includes('application/json')) return JSON.parse(text) as McpResponse;
  const data = text
    .split(/\r?\n/)
    .filter((line) => line.startsWith('data:'))
    .map((line) => line.slice(5).trim())
    .filter((line) => line !== '');
  expect(data.length, `MCP ${method} must answer with a data line; got: ${text}`).toBeGreaterThan(0);
  return JSON.parse(data[data.length - 1]!) as McpResponse;
}

/** tools/call; fails unless the tool succeeded, and returns its structured result. */
export async function callTool(request: APIRequestContext, token: string, name: string, args: unknown): Promise<any> {
  const answer = await mcp(request, token, 'tools/call', { name, arguments: args });
  expect(answer.error, `tool ${name} must not be a protocol error: ${JSON.stringify(answer.error)}`).toBeUndefined();
  expect(answer.result?.isError ?? false, `tool ${name} must succeed; got ${JSON.stringify(answer.result?.content)}`).toBe(false);
  return answer.result!.structuredContent;
}
