import { expect, test, type Page, type Request } from '@playwright/test';

// docs/specs/price-rules.md (#549) against the mock API (npm run test:e2e): PR55 (the sales order form leaves Unit price
// optional, and the simulated line shows the rule's price and "Price rule: Toy list price"), PR56 (the sales order record
// shows the marker under the unit price, en and et; a line without one shows nothing) and the web half of PR38 (Save
// proposals sends no unitPrice for a purchase proposal whose price is the read's sourcing price, and the typed price of
// another).
//
// Test-first: the mock's sales orders arrive with the implementation. The mock must serve PR10's world: Demo OÜ with
// sales.price bound to toy.list-price, WIDGET listed at 20.00 EUR (so a W line without a price simulates to 20.000000
// with priceRule toy.list-price, titled "Toy list price" / et the same title), a sales order SO-n of PR10 (line 1 W 8 ×
// 20.000000, priceRule toy.list-price) and OR100's SO-1 (W 8 × 20.00, no marker). Readings:
// - the form is the generated form of sales.create-order, opened from the palette ("Create sales order"); its lines are
//   labelled "<field>, Line <n>"; the form simulates when a field is left (Tab);
// - the record ids of the two orders are their numbers; SO-n is found from the sales order list;
// - the provider title comes from the UI metadata's rules (rules[].providers), which the record and the form show as
//   "Price rule: {title}" / "Hinnareegel: {title}" (Labels, "line marker").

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

/** The bodies of POSTs to a command, simulated (`/simulate`) or executed. */
function posted(page: Page, name: string, simulate: boolean): Record<string, unknown>[] {
  const bodies: Record<string, unknown>[] = [];
  const re = new RegExp(`/commands/${name.replace(/\./g, '\\.')}${simulate ? '/simulate' : ''}$`);
  page.on('request', (request: Request) => {
    if (request.method() === 'POST' && re.test(new URL(request.url()).pathname)) bodies.push(request.postDataJSON() as Record<string, unknown>);
  });
  return bodies;
}

async function pick(page: Page, picker: string, label: string) {
  await page.getByRole('combobox', { name: picker, exact: true }).fill(label);
  await page.getByRole('option').filter({ has: page.locator('.lookup-option-label', { hasText: new RegExp(`^${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`) }) }).first().click();
}

type Row = Record<string, unknown>;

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

test('PR55: Unit price is optional with the hint; the simulated line shows the rule\'s price and Price rule: Toy list price', async ({ page }) => {
  const simulated = posted(page, 'sales.create-order', true);
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('create sales order');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: /sales order/i })).toBeVisible();

  // Unit price is optional and carries the sales hint (Labels).
  const price = page.getByLabel('Unit price, Line 1', { exact: true });
  await expect(price).toBeVisible();
  await expect(price).not.toHaveAttribute('aria-required', 'true');
  await expect(page.getByText("Left empty, the company's price rule sets it; without a rule the price is required.").first()).toBeVisible();

  await pick(page, 'Customer', 'C1');
  await pick(page, 'Location', 'MAIN');
  await pick(page, 'Item no., Line 1', 'WIDGET');
  const quantity = page.getByLabel('Quantity, Line 1', { exact: true });
  await quantity.fill('8');
  // The form simulates when a field is left.
  await quantity.press('Tab');

  // The form simulates: the line shows the price from the simulated event's line and its rule's title.
  const line = page.locator('.lines-grid').getByRole('row').filter({ has: price });
  await expect(line).toContainText(/20\.00(0000)?/);
  await expect(page.getByText('Price rule: Toy list price').first()).toBeVisible();
  await expect.poll(() => simulated.length).toBeGreaterThan(0);

  // Nothing new goes over the wire (decision 10): the line has no unitPrice and no priceRule.
  const sentLine = ((simulated.at(-1)!.lines as Row[]) ?? [])[0]!;
  expect(sentLine.unitPrice ?? null).toBeNull();
  expect(sentLine).not.toHaveProperty('priceRule');
  // Price rule is not an input.
  await expect(page.getByLabel(/^Price rule, Line 1$/)).toHaveCount(0);
  // The unit price input stays empty: the shown price is the simulation's, not a typed value.
  await expect(price).toHaveValue('');
});

/** SO-n of PR10: the order whose line has priceRule toy.list-price; SO-1: OR100's order without one. */
async function pr10Order(page: Page): Promise<string> {
  const orders = await apiRows(page, 'sales.order-list');
  const so1 = orders.find((o) => o.no === 'SO-1');
  expect(so1, 'the mock serves OR100\'s SO-1').toBeDefined();
  const other = orders.find((o) => o.no !== 'SO-1');
  expect(other, 'the mock serves PR10\'s order').toBeDefined();
  return String(other!.no);
}

test('PR56: the record shows Price rule: Toy list price under the unit price; SO-1 shows none', async ({ page }) => {
  await signIn(page);
  const son = await pr10Order(page);

  await page.goto(`/records/sales-order/${son}`);
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(son) })).toBeVisible();
  await expect(page.getByText('Price rule: Toy list price', { exact: true })).toHaveCount(1);
  await expect(page.getByText(/20\.00(0000)?/).first()).toBeVisible();

  await page.goto('/records/sales-order/SO-1');
  await expect(page.getByRole('heading', { level: 1, name: /SO-1/ })).toBeVisible();
  await expect(page.getByText(/^Price rule:/)).toHaveCount(0);
});

test('PR56 in Estonian: Hinnareegel: Toy list price', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'admin@dev', 'Töölaud');
  const son = await pr10Order(page);

  await page.goto(`/records/sales-order/${son}`);
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(son) })).toBeVisible();
  await expect(page.getByText(/^Hinnareegel: /)).toHaveCount(1);
  await expect(page.getByText(/^Price rule:/)).toHaveCount(0);

  await page.goto('/records/sales-order/SO-1');
  await expect(page.getByText(/^Hinnareegel:/)).toHaveCount(0);
});

test('PR38 (web): Save proposals sends no unitPrice for a purchase proposal at its read price, and the typed price of another', async ({ page }) => {
  // The mock's read (MRP51) has no purchase proposal, so this test adds two purchase rows to planning.proposals for DOOR:
  // P-4 WIDGET 5 at V1, EUR, order 12 Nov, read price 11.80 (left as read), and P-5 KNOB 2 at V1, read price 9.00, where
  // the person types 8.00. They are lines 4 and 5 of the form's proposals (the spec's P-1 and P-2).
  const simulated = posted(page, 'planning.save-proposals', true);
  const executed = posted(page, 'planning.save-proposals', false);
  await page.route(/\/api\/queries\/planning\.proposals(\?|$)/, async (route) => {
    const response = await route.fetch();
    const body = (await response.json()) as Row[] | { rows: Row[] };
    const rows = Array.isArray(body) ? body : body.rows;
    const header = rows[0] ?? {};
    const purchase = (id: string, itemNo: string, quantity: number, unitPrice: number): Row => ({
      ...header,
      id,
      kind: 'purchase',
      itemNo,
      alternative: null,
      vendorId: '00000000-0000-4000-8000-0000000000a1',
      vendorName: 'Tarnija OÜ',
      currency: 'EUR',
      unitPrice,
      quantity,
      batches: null,
      excess: 0,
      startDate: null,
      orderDate: '2026-11-12',
      dueDate: '2026-11-20',
      late: false,
      pegging: [],
      excessPieces: [],
      cuts: [],
      materialCost: null,
      byProductValue: 0,
      operationCost: null,
      totalCost: null,
      costPerUnit: null,
    });
    const added = [...rows, purchase('P-4', 'WIDGET', 5, 11.8), purchase('P-5', 'KNOB', 2, 9)];
    await route.fulfill({ response, json: Array.isArray(body) ? added : { ...body, rows: added } });
  });

  await signIn(page);
  await page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name: 'Manufacturing', exact: true }).click();
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Planned orders', exact: true }).click();
  await pick(page, 'Item', 'Door');
  await pick(page, 'Location', 'Plant');
  await expect(page.getByRole('grid', { name: 'Planned orders' }).getByRole('row').filter({ hasText: 'P-5' }).first()).toBeVisible();

  await page.getByRole('button', { name: 'Save proposals', exact: true }).or(page.getByRole('link', { name: 'Save proposals', exact: true })).first().click();
  await expect(page.getByRole('heading', { level: 1, name: /Save proposals/ })).toBeVisible();
  const typed = page.getByLabel('Unit price, Line 5', { exact: true });
  await typed.fill('8.00');
  await typed.press('Tab');
  await expect.poll(() => simulated.length).toBeGreaterThan(0);

  const check = (body: Record<string, unknown>) => {
    const proposals = body.proposals as Row[];
    const p4 = proposals.find((p) => p.id === 'P-4')!;
    const p5 = proposals.find((p) => p.id === 'P-5')!;
    expect([p4.kind, p4.itemNo, p4.currency, p4.vendorId]).toEqual(['purchase', 'WIDGET', 'EUR', '00000000-0000-4000-8000-0000000000a1']);
    expect(p4.unitPrice ?? null, 'P-4 keeps the read\'s sourcing price, so it is left out').toBeNull();
    expect(Number(p5.unitPrice), 'P-5\'s typed price is sent').toBe(8);
  };
  await expect.poll(() => (simulated.at(-1)?.proposals as Row[] | undefined)?.find((p) => p.id === 'P-5')?.unitPrice).toBeDefined();
  check(simulated.at(-1)!);

  await page.getByRole('button', { name: 'Save proposals', exact: true }).last().click();
  await expect.poll(() => executed.length).toBe(1);
  check(executed[0]!);
});
