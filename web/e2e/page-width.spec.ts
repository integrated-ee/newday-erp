import { readFileSync } from 'node:fs';
import { expect, test, type Page } from '@playwright/test';

// #935 against the mock API (npm run test:e2e): no page scrolls sideways on a 320 px screen, in English and in Estonian,
// with a wide fallback font as on the Linux runner. It opens every command's form, every list, every record type with its
// tabs and its actions, every report, and every route of App.tsx. A new route without a parameter is opened without a change
// here; one with a parameter fails the test until it has a sample address in SAMPLES. The lists and records the mock has no
// data for are made up from the contract. A table wider than the screen scrolls in its own box. The failure lists every page
// that is too wide, that shows nothing or is still loading after 5 seconds, and that shows only a notice.
// #955: a table's box that scrolls can be scrolled with the keyboard, also in a browser that does not make such a box a Tab
// stop by itself (Safari; Chromium, used here, does): it has a control inside, or is a Tab stop with a role and a name.

const WIDTH = 320;

const API = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

interface Field {
  name: string;
  type: string;
  options?: { value: string }[];
  hints?: { hidden?: boolean };
  fields?: Field[];
}
interface Metadata {
  commands: { name: string }[];
  queries: { name: string; label: Record<string, string>; columns: Field[]; filters?: string[]; filterLookups?: Record<string, unknown> }[]; // prettier-ignore
  records: { entity: string; fields: Field[]; actions?: { command: string }[] }[];
}
const METADATA = JSON.parse(readFileSync(new URL('../../contracts/ui-metadata.json', import.meta.url), 'utf8')) as Metadata;

const source = (path: string) => readFileSync(new URL(`../src/${path}`, import.meta.url), 'utf8');

/** Every route of App.tsx, as `/reports/aged/:kind`; the home page has `index` instead of a path. */
const APP_ROUTES = ['/', ...[...source('App.tsx').matchAll(/<Route\s+path="([^"]+)"/g)].map((m) => `/${m[1]!.replace(/^\//, '')}`)];

/** The pages a page view can name (APP_PAGES). */
const APP_PAGES = [...(/APP_PAGES[^=]*=\s*Object\.freeze\(\{([^}]*)\}/.exec(source('views/viewDefinition.ts'))?.[1] ?? '').matchAll(/:\s*'([^']+)'/g)].map((m) => m[1]!);

/** Routes outside the app's frame: they sign in or out. */
const SIGN_IN = ['/signin', '/signin-callback', '/signout'];

/** Addresses of the routes with a parameter, or of any address, that the app's own lists do not lead to. */
const SAMPLES = ['/reports/aged/receivables', '/reports/aged/payables', '/approvals/5a1e0000-0000-4000-8000-000000000001', '/no-such-page'];

/** Whether `path` is an address of `route`; the last route, `*`, takes what no other does. */
const isOf = (route: string, path: string) => new RegExp(`^${route.replace(/:[^/]+/g, '[^/]+')}$`).test(path.split('?')[0]!);
const hasParameter = (route: string) => /[:*]/.test(route);

/** A value of the contract's type, long enough to look like a real one. */
function sample(field: Field): unknown {
  switch (field.type) {
    case 'text': return 'Sample value 12345'; // prettier-ignore
    case 'date': return '2026-11-05'; // prettier-ignore
    case 'money': return '12345.67'; // prettier-ignore
    case 'decimal': return '1234.5'; // prettier-ignore
    case 'integer': return '12'; // prettier-ignore
    case 'boolean': return true; // prettier-ignore
    case 'enum': return field.options?.[0]?.value ?? null; // prettier-ignore
    case 'reference': return { id: 'SAMPLE-1', label: 'Sample Company Ltd' }; // prettier-ignore
    case 'lines': return [Object.fromEntries((field.fields ?? []).map((f) => [f.name, sample(f)]))]; // prettier-ignore
    default: return null; // prettier-ignore
  }
}
const sampleRow = (fields: Field[]) => Object.fromEntries(fields.map((f) => [f.name, sample(f)]));

/** Pages with nothing but a notice, so their layout is not checked: a wrong address, and a report the mock lists without its figures. */
const ONLY_NOTICE = ['/no-such-page', '/reports/run/PL'];

/** Sales invoices: a record type the mock has none of at the start. And one an agent asks for, the mock's first request: its card is in SAMPLES. */
async function seed(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: API.Authorization } });
  const invoice = (n: number) => ({ commandId: `6f1d2c3b-0000-4000-8000-00000000093${n}`, customerId: 'cust-1', postingDate: '2026-11-05', currency: 'EUR', lines: [{ description: 'Consulting', quantity: 3, unitPrice: 100, productGroup: 'SERVICES', taxCategory: 'STANDARD' }] }); // prettier-ignore
  for (const n of [1, 2]) expect((await page.request.post('/api/commands/sales.post-invoice', { headers: API, data: invoice(n) })).ok()).toBe(true);
  const rules = [{ code: 'agent-invoices', actorKind: 'agent', command: 'sales.post-invoice', level: 'approval-required' }];
  expect((await page.request.post('/api/commands/policy.update', { headers: API, data: { commandId: '6f1d2c3b-0000-4000-8000-000000000116', rules } })).ok()).toBe(true);
  expect((await page.request.post('/api/commands/sales.post-invoice', { headers: { ...API, Authorization: 'Bearer dev:intake' }, data: invoice(3) })).ok()).toBe(true);
}

/** Signs in with every list of the contract as a view, and rows and records for what the mock does not know. */
async function signIn(page: Page) {
  await page.route('**/api/contracts', async (route) => {
    const response = await route.fetch();
    const known = (await response.json()) as Metadata;
    known.queries.push(...METADATA.queries.filter((q) => !known.queries.some((k) => k.name === q.name)));
    known.records.push(...METADATA.records.filter((r) => !known.records.some((k) => k.entity === r.entity)));
    // The mock's own customer, invoice and credit memo offer fewer actions than the contract.
    for (const r of known.records) r.actions = METADATA.records.find((c) => c.entity === r.entity)?.actions ?? r.actions;
    await route.fulfill({ response, json: known });
  });
  await page.route('**/api/views', async (route) => {
    const response = await route.fetch();
    const views = (await response.json()) as { query?: string }[];
    const shown = new Set(views.map((v) => v.query));
    const more = METADATA.queries
      .filter((q) => !shown.has(q.name))
      .map((q) => ({
        id: q.name,
        version: 1,
        kind: 'grid',
        title: { en: q.label['en'], et: q.label['et'] ?? q.label['en'] },
        query: q.name,
        columns: q.columns.filter((c) => !c.hints?.hidden && c.type !== 'lines').map((c) => ({ field: c.name })),
        // Only a filter with values to choose from can be shown (validateView).
        filters: (q.filters ?? [])
          .filter((f) => q.filterLookups?.[f] !== undefined || q.columns.some((c) => c.name === f && /^(enum|boolean|date)$/.test(c.type)))
          .map((field) => ({ field })),
      }));
    await route.fulfill({ response, json: [...views, ...more] });
  });
  await page.route('**/api/queries/**', async (route) => {
    const response = await route.fetch();
    const query = METADATA.queries.find((q) => new URL(route.request().url()).pathname.endsWith(`/${q.name}`));
    if (response.status() === 404 && query) await route.fulfill({ json: [sampleRow(query.columns)] });
    else await route.fulfill({ response });
  });
  await page.route('**/api/records/**', async (route) => {
    const response = await route.fetch();
    const [entity, id] = new URL(route.request().url()).pathname.split('/').slice(3).map(decodeURIComponent) as [string, string];
    const record = METADATA.records.find((r) => r.entity === entity);
    if (response.status() === 404 && record) await route.fulfill({ json: { id, entity, stream: `sample.${entity}/${id}`, version: 1, values: sampleRow(record.fields) } });
    else await route.fulfill({ response });
  });

  // The mock has no logo route: a wide picture, and the person may replace and remove it.
  await page.route('**/api/documents/logo', (route) => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="1200" height="200"/>' }));
  await page.route('**/api/me/commands', async (route) => {
    const response = await route.fetch();
    const body = (await response.json()) as { commands?: string[] };
    await route.fulfill({ response, json: { ...body, commands: [...(body.commands ?? []), 'documents.upload-logo', 'documents.clear-company-logo'] } });
  });

  await page.addInitScript(() => {
    window.localStorage.setItem('newday.locale', 'en');
    // Verdana is on Windows and macOS, DejaVu Sans (as wide) on Linux.
    const style = document.createElement('style');
    style.textContent = `* { font-family: Verdana, 'DejaVu Sans' !important; }`;
    document.addEventListener('DOMContentLoaded', () => document.head.append(style));
    // What the page still waits for, so that a page is measured when it is complete.
    const state = window as unknown as { pendingFetches: number };
    state.pendingFetches = 0;
    const original = window.fetch;
    window.fetch = async (...args) => {
      state.pendingFetches++;
      try {
        return await original(...args);
      } finally {
        state.pendingFetches--;
      }
    };
  });
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

/** Waits until nothing is loading and the page has not changed for a moment; false when that takes more than 5 seconds. */
async function settled(page: Page): Promise<boolean> {
  return page.evaluate(
    () =>
      new Promise<boolean>((resolve) => {
        const state = window as unknown as { pendingFetches: number };
        const start = performance.now();
        let last = start;
        const observer = new MutationObserver(() => (last = performance.now()));
        observer.observe(document.body, { subtree: true, childList: true, characterData: true, attributes: true });
        const timer = setInterval(() => {
          const now = performance.now();
          const quiet = state.pendingFetches === 0 && document.querySelector('main h1, main h2, main .notice') !== null && now - last > 60;
          if (!quiet && now - start < 5000) return;
          clearInterval(timer);
          observer.disconnect();
          resolve(quiet);
        }, 20);
      }),
  );
}

/** Opens a page inside the running app: loading the app again for each page would take minutes. */
async function open(page: Page, path: string): Promise<boolean> {
  await page.evaluate((to) => {
    // The state the router keeps for its own pages, so that it takes this one as its own.
    const state = { usr: null, key: to, idx: ((window.history.state as { idx?: number } | null)?.idx ?? 0) + 1 };
    window.history.pushState(state, '', to);
    window.dispatchEvent(new PopStateEvent('popstate', { state }));
  }, path);
  const complete = await settled(page);
  // The fields behind "More fields" count too.
  await page.evaluate(async () => {
    const more = document.querySelectorAll('main details:not([open])');
    more.forEach((d) => d.setAttribute('open', ''));
    // The boxes shown now measure themselves in the next frame.
    if (more.length > 0) await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  });
  return complete;
}

/** What is wrong with the page at this width: how wide it is, controls that are outside the screen, cut or too small, and boxes the keyboard cannot scroll. */
async function problems(page: Page): Promise<string[]> {
  return page.evaluate((width) => {
    const found: string[] = [];
    const wide = document.documentElement.scrollWidth;
    if (wide > width) found.push(`${wide} px wide`);
    const scrolls = (e: Element) => {
      for (let p = e.parentElement; p; p = p.parentElement) if (/auto|scroll/.test(getComputedStyle(p).overflowX)) return true;
      return false;
    };
    for (const e of document.querySelectorAll<HTMLElement>('main :is(button, a.button, input, select, textarea, summary)')) {
      const box = e.getBoundingClientRect();
      if (box.width === 0 || e.closest('.visually-hidden')) continue;
      const name = `${e.tagName.toLowerCase()} "${(e.getAttribute('aria-label') ?? e.textContent?.trim()) || e.id}"`;
      if (!scrolls(e) && (box.right > width + 0.5 || box.left < -0.5)) found.push(`${name} is outside the screen (${Math.round(box.left)}-${Math.round(box.right)})`);
      if (!scrolls(e) && /^(BUTTON|A|SUMMARY)$/.test(e.tagName) && e.scrollWidth > e.clientWidth + 1 && e.clientWidth > 0) found.push(`${name} has cut text`);
      const text = e.matches('input:not([type=checkbox], [type=radio], [type=file]), select, textarea');
      if (text && box.width < 72) found.push(`${name} is only ${Math.round(box.width)} px wide`);
    }
    for (const box of document.querySelectorAll<HTMLElement>('main :is(.grid-scroll, .table-scroll)')) {
      if (box.getBoundingClientRect().width === 0) continue;
      const style = getComputedStyle(box);
      const moves = (/auto|scroll/.test(style.overflowX) && box.scrollWidth > box.clientWidth) || (/auto|scroll/.test(style.overflowY) && box.scrollHeight > box.clientHeight);
      const control = [...box.querySelectorAll<HTMLElement>('a[href], button, input, select, textarea, summary, [tabindex]')].some((e) => e.tabIndex >= 0 && !e.matches(':disabled, [type=hidden]'));
      const name = box.getAttribute('aria-label') ?? document.getElementById(box.getAttribute('aria-labelledby') ?? '')?.textContent;
      const text = `the box of "${box.querySelector('th')?.textContent}"`;
      if (moves && !control && (box.getAttribute('tabindex') !== '0' || box.getAttribute('role') !== 'region' || !name?.trim())) found.push(`${text} scrolls but is no Tab stop with a role and a name`);
      if ((!moves || control) && box.hasAttribute('tabindex')) found.push(`${text} is a Tab stop without need`);
    }
    return found;
  }, WIDTH);
}

/** The notice a page shows instead of its content (a table, facts or tabs; a report's parameters are not content), or null. */
async function onlyNotice(page: Page): Promise<string | null> {
  return page.evaluate(() => {
    const main = document.querySelector('main')!;
    if (main.querySelector('table, dl, [role=tab]') !== null) return null;
    return main.querySelector('.notice-danger, .notice-warning, [role=alert]')?.textContent ?? null;
  });
}

const REGION = 'main :is(.grid-scroll, .table-scroll)[role=region]';

/** How many tabs of the browser share the pages. */
const TABS = 4;

test(`#935 no page is wider than a ${WIDTH} px screen, in English and in Estonian`, async ({ context }) => {
  test.setTimeout(600_000);
  const pages = await Promise.all(Array.from({ length: TABS }, () => context.newPage()));
  await seed(pages[0]!);

  const checked = new Set<string>();
  const tooWide: string[] = [];
  const notOpened: string[] = [];
  const onlyNotices = new Map<string, string>();
  const opened = new Set<string>();
  /** Pages with a box that is scrolled with the keyboard by itself. */
  const regions = new Set<string>();
  /** One record of each type, found in the lists. */
  const records = new Map<string, string>();

  /** Checks the open page in English, then in Estonian (the top bar's switch, much faster than opening it again). */
  const check = async (page: Page, what: string) => {
    checked.add(what);
    const notice = await onlyNotice(page);
    if (notice !== null) onlyNotices.set(what, notice);
    if (opened.has(what) && (await page.locator(REGION).evaluateAll((all) => all.some((e) => e.scrollWidth > e.clientWidth)))) regions.add(what);
    // Two pages the mock has no data for show what is made up above.
    if (what === '/crm/follow-ups') await expect(page.locator('main table .group-row')).toHaveCount(1);
    if (what === '/setup/company-logo') await expect(page.locator('main .company-logo-picture')).toHaveCount(1);
    for (const [language, other] of [['en', 'ET'], ['et', 'EN']] as const) {
      const found = await problems(page);
      if (found.length > 0) tooWide.push(`${what} (${language}): ${found.slice(0, 4).join('; ')}`);
      await page.evaluate(async (label) => {
        [...document.querySelectorAll<HTMLElement>('.topbar .segmented button')].find((b) => b.textContent === label)!.click();
        await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
      }, other);
    }
  };
  const links = (page: Page, start: string) => page.locator(`main a[href^="${start}"]`).evaluateAll((all) => all.map((a) => a.getAttribute('href')!));
  /** The page, then each of its tabs; notes the records it links to. */
  const visit = async (page: Page, path: string) => {
    opened.add(path);
    if (!(await open(page, path))) notOpened.push(`${path} (still loading after 5 s)`);
    await check(page, path);
    if (!ONLY_NOTICE.includes(path) && (await page.locator('main h1').count()) === 0) notOpened.push(path);
    // The lists, not the reports: those name customers the mock does not have.
    for (const href of path.startsWith('/views/') ? await links(page, '/records/') : []) {
      const entity = href.split('/')[2]!;
      if (!records.has(entity)) records.set(entity, href.split('?')[0]!);
    }
    const tabs = page.locator('main').getByRole('tab');
    for (let i = 1; i < (await tabs.count()); i++) {
      const name = (await tabs.nth(i).textContent()) ?? '';
      await tabs.nth(i).click();
      if (!(await settled(page))) notOpened.push(`${path} (${name}) (still loading after 5 s)`);
      await check(page, `${path} (${name})`);
    }
  };
  const visitAll = async (paths: Iterable<string>) => {
    const queue = [...new Set(paths)];
    await Promise.all(
      pages.map(async (page) => {
        for (let path = queue.shift(); path !== undefined; path = queue.shift()) await visit(page, path);
      }),
    );
  };

  await Promise.all(
    pages.map(async (page) => {
      await page.setViewportSize({ width: WIDTH, height: 740 });
      await signIn(page);
    }),
  );
  const views = await pages[0]!.evaluate(async (headers) => (await (await fetch('/api/views', { headers })).json()) as { id: string }[], API);
  const found: string[] = [];
  for (const start of ['/reports', '/vat-returns']) {
    await open(pages[0]!, start);
    found.push(...(await links(pages[0]!, `${start}/`)));
  }
  const own = APP_ROUTES.filter((route) => !hasParameter(route) && !SIGN_IN.includes(route));
  await visitAll([...own, ...APP_PAGES, ...SAMPLES, ...found, ...views.map((v) => `/views/${v.id}`)]);
  const actual = records.size;
  for (const { entity } of METADATA.records) if (!records.has(entity)) records.set(entity, `/records/${entity}/SAMPLE-1`);
  await visitAll(records.values());
  await visitAll(METADATA.records.flatMap((r) => (r.actions ?? []).map((a) => `${records.get(r.entity)!}/do/${a.command}`)));
  await visitAll(METADATA.commands.map((c) => `/commands/${c.name}`));

  // Which pages were seen: every command, list and record type, and records of the mock itself.
  expect(checked.size).toBeGreaterThan(METADATA.commands.length + METADATA.queries.length + METADATA.records.length);
  expect(actual).toBeGreaterThan(15);
  expect(APP_PAGES.length).toBeGreaterThan(5);
  const unseen = APP_ROUTES.filter((route) => route !== '/*' && !SIGN_IN.includes(route) && ![...opened].some((path) => isOf(route, path)));
  expect.soft(unseen, 'routes of App.tsx that were not opened: add a sample address to SAMPLES').toEqual([]);
  expect.soft(APP_PAGES.filter((path) => !APP_ROUTES.includes(path)), 'APP_PAGES without a route in App.tsx').toEqual([]);
  expect.soft(notOpened, 'pages that show nothing, or are not complete').toEqual([]);
  expect.soft([...onlyNotices.keys()].sort(), `pages that show only a notice:\n${[...onlyNotices].map((n) => n.join(': ')).join('\n')}\n`).toEqual(ONLY_NOTICE);
  expect(tooWide.sort(), `${tooWide.length} of ${checked.size} pages:\n${tooWide.join('\n')}\n`).toEqual([]);

  // #955 on one of them: Tab gets to the box, and an arrow key scrolls it.
  const [path] = [...regions].sort();
  expect(path, 'a page whose table scrolls and has no control').toBeDefined();
  const page = pages[0]!;
  await page.bringToFront();
  await open(page, path!);
  const scrolled = () => page.evaluate((region) => (document.activeElement?.matches(region) ? document.activeElement.scrollLeft : -1), REGION);
  for (let i = 0; i < 200 && (await scrolled()) < 0; i++) await page.keyboard.press('Tab');
  expect(await scrolled(), `${path}: Tab gets to the box`).toBe(0);
  await page.keyboard.press('ArrowRight');
  await expect.poll(scrolled, `${path}: the arrow key scrolls the box`).toBeGreaterThan(0);
});

test(`#935 the shop floor's touch buttons stay 44 px high on a ${WIDTH} px screen`, async ({ page }) => {
  await page.setViewportSize({ width: WIDTH, height: 740 });
  await seed(page);
  await signIn(page);
  await open(page, '/manufacturing/shop-floor?order=MO-1');
  const tabs = page.locator('.shop-floor-tabs').getByRole('tab');
  await expect(tabs).toHaveCount(3);
  const heights: Record<string, number> = {};
  for (let i = 0; i < 3; i++) {
    await tabs.nth(i).click();
    await settled(page);
    for (const button of await page.locator('main').locator('.shop-floor-submit, .shop-floor-quick-btn').all()) {
      heights[`${await tabs.nth(i).textContent()}: ${await button.textContent()}`] = (await button.boundingBox())!.height;
    }
  }
  // A submit button on each tab, and the quick hours.
  expect(Object.keys(heights).length).toBeGreaterThan(3);
  expect(Object.entries(heights).filter(([, height]) => height < 44)).toEqual([]);
});
