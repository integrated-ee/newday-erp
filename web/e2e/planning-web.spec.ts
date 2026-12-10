import { expect, test, type Page, type Request } from '@playwright/test';

// docs/specs/planning.md (#492) section 8 against the mock API (npm run test:e2e): MRP81 (Material requirements),
// MRP82 (Planned orders, Save proposals) and the web half of MRP83 (Accept on the set record), on the mock data of
// MRP87 (MRP51's rows and proposals, the set PLN-1). The mock's own answers are pinned in mock/planning.test.ts.
// Test-first: the mock data and the web's Save proposals arrive with the implementation.
//
// Readings (SCENARIOS-P3.md, erratum PE47): the Save proposals form takes `asOf` from the read it saves (the rows'
// `asOf`, PE1), not from the browser's today, so its proposals and basis stay the plan of that date; with no `setId`
// typed, the set is keyed by the command id (P3 model), so the record the form opens is that id.

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev', heading = 'Queue') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
}

/** The sidebar, in either language. */
const nav = (page: Page) => page.getByRole('navigation', { name: /^(Main|Põhimenüü)$/ });

/** Opens a sidebar section unless it is open (RN65). */
async function openSection(page: Page, name: string) {
  const heading = nav(page).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

async function openEntry(page: Page, section: string, entry: string) {
  await openSection(page, section);
  await nav(page).getByRole('link', { name: entry, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: entry })).toBeVisible();
}

/** Every GET of a query, as the address the browser asked for. */
function queryRequests(page: Page, query: string): URL[] {
  const urls: URL[] = [];
  page.on('request', (request: Request) => {
    const url = new URL(request.url());
    if (request.method() === 'GET' && url.pathname.endsWith(`/queries/${query}`)) urls.push(url);
  });
  return urls;
}

/** The bodies of executed (not simulated) commands of `name`. */
function executed(page: Page, name: string): Record<string, unknown>[] {
  const bodies: Record<string, unknown>[] = [];
  const re = new RegExp(`/commands/${name.replace(/\./g, '\\.')}$`);
  page.on('request', (request: Request) => {
    if (request.method() === 'POST' && re.test(new URL(request.url()).pathname)) bodies.push(request.postDataJSON() as Record<string, unknown>);
  });
  return bodies;
}

/**
 * Picks an option of a picker by its label: the server labels an item option by its description (the unit is the
 * detail) and a location option by its name, as production-web.spec.ts relies on. Types the label, then clicks the
 * option whose label is exactly it.
 */
async function pick(page: Page, picker: string, label: string) {
  await page.getByRole('combobox', { name: picker, exact: true }).fill(label);
  await page.getByRole('option').filter({ has: page.locator('.lookup-option-label', { hasText: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) }).first().click();
}

const grid = (page: Page, name: string) => page.getByRole('grid', { name });
const row = (page: Page, name: string, text: string) => grid(page, name).getByRole('row').filter({ hasText: text });

type Row = Record<string, unknown>;

/** The mock's rows of a query (the e2e checks what the web sends against what the read returned). */
async function apiRows(page: Page, path: string): Promise<Row[]> {
  const response = await page.request.get(`/api/queries/${path}`, { headers: API_HEADERS });
  expect(response.ok(), `${path} must answer`).toBe(true);
  const body = (await response.json()) as Row[] | { rows: Row[] };
  return Array.isArray(body) ? body : body.rows;
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('MRP81: Material requirements asks for Item first and sends nothing, then shows MRP51\'s rows; a row opens the item', async ({ page }) => {
  const requests = queryRequests(page, 'planning.requirements');
  await signIn(page);
  await openEntry(page, 'Manufacturing', 'Material requirements');

  await expect(page.getByText('Fill in Item to see this.')).toBeVisible();
  await page.waitForTimeout(300); // let a wrongly sent request arrive before checking that none was sent
  expect(requests).toHaveLength(0);

  await pick(page, 'Item', 'Door');
  await expect(page.getByText('Fill in Location to see this.')).toBeVisible();
  expect(requests).toHaveLength(0);
  await pick(page, 'Location', 'Plant');

  const name = 'Material requirements';
  for (const document of ['SO-1/1', 'MO-1/1', 'P-1/1', 'MO-2/1', 'P-2/1', 'P-3/1']) await expect(row(page, name, document)).toHaveCount(1);
  await expect(row(page, name, 'SO-1/1')).toContainText('Proposed');
  await expect(row(page, name, 'P-3/1')).toContainText('Covered');
  // The status is shown as its option's label, never the raw value.
  await expect(grid(page, name).getByRole('cell', { name: 'proposed', exact: true })).toHaveCount(0);
  await expect(grid(page, name).getByRole('cell', { name: 'covered', exact: true })).toHaveCount(0);
  const sent = requests.at(-1)!;
  expect([sent.searchParams.getAll('itemNo'), sent.searchParams.get('locationCode')]).toEqual([['DOOR'], 'PLANT']);

  // With a second item the request carries both as one parameter.
  await pick(page, 'Item', 'Blank') // the mock's BLANK is labelled Blank;
  await expect.poll(() => requests.at(-1)?.searchParams.getAll('itemNo')).toEqual(['DOOR,BLANK']);
  await expect(page.getByRole('button', { name: 'Remove Door', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Remove Blank', exact: true })).toBeVisible();

  // A row opens the item (OpenField itemNo).
  await row(page, name, 'SO-1/1').first().click();
  await expect(page).toHaveURL(/\/records\/item\/DOOR$/);
  await expect(page.getByRole('heading', { level: 1, name: /DOOR|Door/ })).toBeVisible();
});

test('MRP81 in Estonian: Materjalivajadus shows the planning date as 07.12.2026 and the status options in Estonian', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'admin@dev', 'Töölaud');
  await openEntry(page, 'Tootmine', 'Materjalivajadus');
  await expect(page.getByText('Selle nägemiseks täida Kaup.')).toBeVisible();

  await pick(page, 'Kaup', 'Door');
  await pick(page, 'Ladu', 'Plant');

  const name = 'Materjalivajadus';
  await expect(row(page, name, 'SO-1/1')).toContainText('Ettepanekuga');
  await expect(row(page, name, 'SO-1/1')).toContainText('07.12.2026');
  await expect(row(page, name, 'P-3/1')).toContainText('Kaetud');
  await expect(grid(page, name).getByText('2026-12-07', { exact: true })).toHaveCount(0);
});

test("MRP82: Save proposals is prefilled with the read's location, date, scope, proposals and basis, previews PLN, and opens the set", async ({ page }) => {
  const save = executed(page, 'planning.save-proposals');
  const proposals = await apiRows(page, 'planning.proposals?itemNo=DOOR&locationCode=PLANT');
  expect(proposals.map((p) => p.id), 'the mock serves MRP51\'s proposals (MRP87)').toEqual(['P-1', 'P-2', 'P-3']);
  const basis = proposals[0]!.basis;

  await signIn(page);
  await openEntry(page, 'Manufacturing', 'Planned orders');
  await expect(page.getByText('Fill in Item to see this.')).toBeVisible();
  await pick(page, 'Item', 'Door');
  await pick(page, 'Location', 'Plant');
  for (const id of ['P-1', 'P-2', 'P-3']) await expect(row(page, 'Planned orders', id).first()).toBeVisible();

  await page.getByRole('button', { name: 'Save proposals', exact: true }).or(page.getByRole('link', { name: 'Save proposals', exact: true })).first().click();
  await expect(page.getByRole('heading', { level: 1, name: /Save proposals/ })).toBeVisible();

  // Simulated first, like any form: the preview shows the set's number to be drawn and the proposals.
  const simulation = page.getByRole('complementary', { name: /Simulation|Preview/ });
  await expect(simulation).toBeVisible();
  await expect(simulation).toContainText(/PLN-\d+/);
  for (const id of ['P-1', 'P-2', 'P-3']) await expect(simulation).toContainText(id);
  const previewed = /PLN-\d+/.exec((await simulation.textContent()) ?? '')![0];

  await page.getByRole('button', { name: 'Save proposals', exact: true }).last().click();
  await expect.poll(() => save.length).toBe(1);
  const body = save[0]!;
  expect([body.locationCode, body.asOf, body.scope, body.basis]).toEqual(['PLANT', '2026-12-07', { itemNo: ['DOOR'], horizonDays: 90 }, basis]);
  const sent = body.proposals as Row[];
  expect(sent.map((p) => [p.id, p.kind, p.itemNo, p.startDate, p.dueDate])).toEqual([
    ['P-1', 'production', 'DOOR', '2026-12-12', '2026-12-14'],
    ['P-2', 'production', 'BLANK', '2026-12-08', '2026-12-09'],
    ['P-3', 'production', 'BLANK', '2026-12-11', '2026-12-12'],
  ]);
  // PE40's mapping: a production proposal with batches sends its batches, otherwise its quantity; a lot cut sends `lot`.
  expect(Number(sent[0]!.quantity)).toBe(4);
  expect([sent[1]!.bomAlternative, Number(sent[1]!.batches), sent[1]!.cuts]).toEqual(['B', 2, [expect.objectContaining({ batches: 2, lot: 'K-23' })]]);
  expect([sent[2]!.bomAlternative, Number(sent[2]!.batches), sent[2]!.cuts]).toEqual(['A', 2, [expect.objectContaining({ batches: 2, lot: 'K-21' })]]);
  // price-rules decision 14 (#549): the web sends no unitPrice for a purchase proposal whose price is the read's sourcing
  // default. MRP51's read has no purchase proposal, so this holds trivially here; e2e/price-rules.spec.ts (PR38) checks it
  // on a read that has one.
  for (const p of sent) if (p.kind === 'purchase') expect(p.unitPrice ?? null, String(p.id)).toBeNull();

  // Execute opens the set record: keyed by the command id (no setId typed), with the number the simulation showed.
  await expect(page).toHaveURL(new RegExp(`/records/planning-proposal-set/${String(body.setId ?? body.commandId)}$`));
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(previewed) })).toBeVisible();
  await expect(page.getByText('Saved', { exact: true }).first()).toBeVisible();
});

test('MRP83 (web): PLN-1 from Planning proposals; Accept simulates the root and three draft orders with their numbers, then commits', async ({ page }) => {
  const accept = executed(page, 'planning.accept-proposals');
  await signIn(page);
  await openEntry(page, 'Manufacturing', 'Planning proposals');
  await row(page, 'Planning proposals', 'PLN-1').first().click();
  await expect(page).toHaveURL(/\/records\/planning-proposal-set\//);
  await expect(page.getByRole('heading', { level: 1, name: /PLN-1/ })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Discard', exact: true })).toBeVisible();

  await page.getByRole('button', { name: 'Accept', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: /Accept/ })).toBeVisible();
  const simulation = page.getByRole('complementary', { name: /Simulation|Preview/ });
  await expect(simulation).toBeVisible();
  // MRP73's three follow-ups, each with its order number preview.
  await expect.poll(async () => new Set(((await simulation.textContent()) ?? '').match(/MO-\d+/g) ?? []).size).toBe(3);

  await page.getByRole('button', { name: 'Accept proposals', exact: true }).last().click();
  await expect.poll(() => accept.length).toBe(1);
  // proposalIds is prefilled with all of the set's proposals.
  expect(accept[0]!.proposalIds).toEqual(['P-1', 'P-2', 'P-3']);

  await expect(page.getByRole('heading', { level: 1, name: /PLN-1/ })).toBeVisible();
  await expect(page.getByText('Accepted', { exact: true }).first()).toBeVisible();
  // Both actions are offered only while the set is saved.
  await expect(page.getByRole('button', { name: 'Accept', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Discard', exact: true })).toHaveCount(0);
  const created = page.getByRole('region', { name: 'Created orders' });
  await expect.poll(async () => new Set(((await created.textContent()) ?? '').match(/MO-\d+/g) ?? []).size).toBe(3);
});
