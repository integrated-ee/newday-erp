import { randomUUID } from 'node:crypto';
import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { openSection, rest, servers, signInUi, tallinnDate, useEnglish, webToken } from './support';

// docs/specs/planning.md (#492) MRP88 on the real stack (Docker, the acceptance flow): G-PLAN and G-PATTERNS in a fresh
// company with the EE pack (set up over REST, as the person's own setup would be); the admin opens Planned orders for
// DOOR at PLANT, saves the proposals (PLN-1), opens PLN-1 and accepts it. Three draft production orders exist (MRP73:
// DOOR 4, BLANK B 2 batches, BLANK A 2 batches, with sourceRef PLN-1/P-k), the set lists them as created orders, and
// Material requirements shows no proposals (MRP75).
//
// Reading (SCENARIOS-P3.md, erratum PE47): the plan grids' `asOf` is today ($today), and the address keeps only the
// view's filters, so the web cannot read the plan of a fixed 7 Dec. G-PLAN's dates are therefore moved by whole days so
// that the planning date 7 Dec is today: every date below is `day(n)` = today + (n − 7) for 7 Dec's month day n. The
// netting, lot classes and cuts depend on dates only through their differences, so the plan is MRP51's, shifted. The BOM,
// routing and work-center dates (1 Oct, 4 Nov) stay as given: they lie before any shifted date.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

const SCOPES = [
  'openid', 'setup.admin', 'inventory.setup', 'manufacturing.setup', 'stock.post', 'production.order', 'purchase.order', 'purchase.receive',
  'sales.order', 'customer.write', 'vendor.write', 'planning.setup', 'planning.propose', 'planning.approve', 'reporting.read',
].join(' ');

const company = randomUUID();
const V1 = randomUUID();
const V2 = randomUUID();
const C1 = randomUUID();

/** 7 Dec's day `n` of December, moved so that 7 Dec is today (Europe/Tallinn). */
const day = (n: number) => tallinnDate(n - 7);

type Json = Record<string, unknown>;

async function command(request: APIRequestContext, token: string, name: string, input: Json, companyId: string | null = company): Promise<Json> {
  const response = await request.post(`${servers().server}/commands/${name}`, { headers: rest(token, companyId), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  expect(response.status(), `${name}: ${await response.text()}`).toBe(200);
  return (await response.json()) as Json;
}

/** A create that may find the record already there (the EE pack may bring a currency): refused only with an "exists" code. */
async function ensure(request: APIRequestContext, token: string, name: string, input: Json) {
  const response = await request.post(`${servers().server}/commands/${name}`, { headers: rest(token, company), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  if (response.status() === 200) return;
  expect(await response.text(), `${name} may only be refused because it exists`).toMatch(/exists/);
}

/** The first number a command's result drew (a document number), wherever the result shape keeps it. */
function drawn(result: unknown): string {
  const found: string[] = [];
  const walk = (value: unknown) => {
    if (Array.isArray(value)) value.forEach(walk);
    else if (value !== null && typeof value === 'object') {
      const o = value as Json;
      if (typeof o.series === 'string' && typeof o.value === 'string') found.push(o.value);
      Object.values(o).forEach(walk);
    }
  };
  walk(result);
  expect(found.length, `the result must draw a number: ${JSON.stringify(result)}`).toBeGreaterThan(0);
  return found[0]!;
}

async function rows(request: APIRequestContext, token: string, path: string): Promise<Json[]> {
  const response = await request.get(`${servers().server}/queries/${path}`, { headers: rest(token, company) });
  expect(response.ok(), `${path}: ${await response.text()}`).toBe(true);
  const body = (await response.json()) as Json[] | { rows: Json[] };
  return Array.isArray(body) ? body : body.rows;
}

const coil = (width: number, length: number, weight: number) => ({ width, thickness: 2, length, weight });

/** G-PLAN (planning.md Givens) on G-DOOR's master data without GR-80, and G-PATTERNS; dates moved as `day`. */
async function setUp(request: APIRequestContext, token: string) {
  // Every posting lies between day(1) (today − 6) and today. The company starts in day(1)'s year; when that is the
  // previous calendar year (a run in the first days of January), the current year is opened too, so every posting
  // lands in an open fiscal year whatever the run date.
  const firstYear = day(1).slice(0, 4);
  const currentYear = tallinnDate().slice(0, 4);
  await command(request, token, 'company.create', { companyId: company, name: `Planning ${company.slice(0, 8)}`, registrationNo: '10000000', baseCurrency: 'EUR', country: 'EE', fiscalYearStart: `${firstYear}-01-01` }, null);
  if (currentYear !== firstYear) await command(request, token, 'company.open-fiscal-year', { start: `${currentYear}-01-01` });
  await command(request, token, 'countrypack.apply', { packCode: 'EE' });
  await command(request, token, 'location.create', { code: 'PLANT', name: 'Plant' });

  // G-DOOR's items, work centers, BOMs and routings (manufacturing.md §13b), all certified from 1 Oct.
  const coilAttributes = { lotAttributes: ['width', 'thickness', 'length', 'weight'], lengthIsQuantity: true };
  await command(request, token, 'item.create', { no: 'COIL-2000', description: 'Steel coil 2 mm × 2000 mm', unit: 'M', productGroup: 'GOODS', tracking: 'lot', costingMethod: 'specific', ...coilAttributes });
  await command(request, token, 'item.create', { no: 'COIL-1000', description: 'Steel coil 2 mm × 1000 mm', unit: 'M', productGroup: 'GOODS', tracking: 'lot', costingMethod: 'specific', ...coilAttributes });
  await command(request, token, 'item.create', { no: 'COIL-1250', description: 'Steel coil 2 mm × 1250 mm', unit: 'M', productGroup: 'GOODS', tracking: 'lot', costingMethod: 'specific', ...coilAttributes });
  await command(request, token, 'item.create', { no: 'BLANK', description: 'Door blank 1 × 3 m, 2 mm', unit: 'PCS', productGroup: 'PRODUCTS', tracking: 'lot', costingMethod: 'specific', defaultBomAlternative: 'A' });
  await command(request, token, 'item.create', { no: 'STRIP', description: 'Strip 250 mm', unit: 'M', productGroup: 'GOODS', tracking: 'lot', costingMethod: 'fifo', lotAttributes: ['width', 'length'], lengthIsQuantity: true });
  await command(request, token, 'item.create', { no: 'DOOR', description: 'Door', unit: 'PCS', productGroup: 'PRODUCTS', tracking: 'serial', costingMethod: 'specific' });
  await command(request, token, 'work-center.create', { code: 'CUT', name: 'Cutting', rates: [{ validFrom: '2026-10-01', labourRate: 30, machineRate: 0 }] });
  await command(request, token, 'work-center.create', { code: 'ASSY', name: 'Assembly', rates: [{ validFrom: '2026-10-01', labourRate: 30, machineRate: 0 }, { validFrom: '2026-11-04', labourRate: 32, machineRate: 0 }] });
  const area = { method: 'physical' };
  for (const [alternative, input, outputs] of [
    ['A', 'COIL-2000', [{ itemNo: 'BLANK', quantityPerBatch: 2, weight: 3.0 }]],
    ['B', 'COIL-1000', [{ itemNo: 'BLANK', quantityPerBatch: 1, weight: 3.0 }]],
    ['C', 'COIL-1250', [{ itemNo: 'BLANK', quantityPerBatch: 1, weight: 3.0 }, { itemNo: 'STRIP', quantityPerBatch: 3, role: 'by-product', fixedValue: 2.0 }]],
  ] as const) {
    await command(request, token, 'bom.save-version', { itemNo: 'BLANK', versionCode: 'V1', validFrom: '2026-10-01', lines: [{ componentItemNo: input, quantityPer: 3 }], kind: 'co-product', outputs, allocation: area, alternative });
    await command(request, token, 'bom.certify', { itemNo: 'BLANK', versionCode: 'V1', alternative });
  }
  await command(request, token, 'routing.save-version', { itemNo: 'BLANK', versionCode: 'V1', validFrom: '2026-10-01', standardLotSize: 1, operations: [{ operationNo: 10, workCenterCode: 'CUT', description: 'Cutting', runHours: 0.1 }] });
  await command(request, token, 'routing.certify', { itemNo: 'BLANK', versionCode: 'V1' });
  await command(request, token, 'bom.save-version', { itemNo: 'DOOR', versionCode: 'V1', validFrom: '2026-10-01', lines: [{ componentItemNo: 'BLANK', quantityPer: 1 }] });
  await command(request, token, 'bom.certify', { itemNo: 'DOOR', versionCode: 'V1' });
  await command(request, token, 'routing.save-version', { itemNo: 'DOOR', versionCode: 'V1', validFrom: '2026-10-01', standardLotSize: 1, operations: [{ operationNo: 10, workCenterCode: 'ASSY', description: 'Assembly', runHours: 1.0 }] });
  await command(request, token, 'routing.certify', { itemNo: 'DOOR', versionCode: 'V1' });

  // Parties and currencies: V1 "Tarnija OÜ" (EUR), V2 "Supplier Inc" (USD), C1 "Klient AS"; USD's rates; GBP without a rate.
  await command(request, token, 'vendor.create', { vendorId: V1, name: 'Tarnija OÜ', postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  await command(request, token, 'vendor.create', { vendorId: V2, name: 'Supplier Inc', postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  await command(request, token, 'customer.create', { customerId: C1, name: 'Klient AS', postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  await ensure(request, token, 'currency.create', { code: 'USD', name: 'US dollar', decimals: 2 });
  await ensure(request, token, 'currency.create', { code: 'GBP', name: 'Pound sterling', decimals: 2 });
  await command(request, token, 'currency.set-exchange-rate', { currency: 'USD', validFrom: tallinnDate(-27), rate: 0.9 });
  await command(request, token, 'currency.set-exchange-rate', { currency: 'USD', validFrom: tallinnDate(-17), rate: 0.92 });
  await command(request, token, 'currency.set-exchange-rate', { currency: 'USD', validFrom: day(1), rate: 0.9259259259 });

  // G-PLAN stock: PO-1 received on GR-1 (1 Dec) as K-21 … K-25; the 2 Dec issues; BL-90, D-1 and D-2.
  const po1 = drawn(await command(request, token, 'purchase.create-order', {
    vendorId: V1, orderDate: day(1), locationCode: 'PLANT',
    lines: [
      { itemNo: 'COIL-2000', quantity: 60, unitPrice: 32.0 },
      { itemNo: 'COIL-1000', quantity: 30, unitPrice: 16.0 },
      { itemNo: 'COIL-1000', quantity: 30, unitPrice: 16.0 },
      { itemNo: 'COIL-1250', quantity: 24, unitPrice: 20.0 },
      { itemNo: 'COIL-2000', quantity: 12, unitPrice: 32.0 },
    ],
  }));
  await command(request, token, 'purchase.issue-order', { orderNo: po1 });
  await command(request, token, 'purchase.post-receipt', {
    orderNo: po1, postingDate: day(1),
    lines: [
      { orderLineNo: 1, quantity: 60, lot: 'K-21', lotAttributes: coil(2000, 60, 1884) },
      { orderLineNo: 2, quantity: 30, lot: 'K-22', lotAttributes: coil(1000, 30, 471) },
      { orderLineNo: 3, quantity: 30, lot: 'K-23', lotAttributes: coil(1000, 30, 471) },
      { orderLineNo: 4, quantity: 24, lot: 'K-24', lotAttributes: coil(1250, 24, 471) },
      { orderLineNo: 5, quantity: 12, lot: 'K-25', lotAttributes: coil(1000, 12, 188.4) },
    ],
  });
  await command(request, token, 'stock.post-issue', { postingDate: day(2), locationCode: 'PLANT', lines: [{ itemNo: 'COIL-2000', quantity: 27, lot: 'K-21' }, { itemNo: 'COIL-1000', quantity: 23, lot: 'K-23' }] });
  await command(request, token, 'stock.post-receipt', {
    postingDate: day(2), locationCode: 'PLANT',
    lines: [{ itemNo: 'BLANK', quantity: 1, unitCost: 49.5, lot: 'BL-90' }, { itemNo: 'DOOR', quantity: 2, unitCost: 81.5, serials: ['D-1', 'D-2'] }],
  });

  // G-PLAN orders: MO-1 (released), MO-2 (B, released, line 1 reserved on K-22), PO-2 (issued), SO-1 (released).
  const mo1 = drawn(await command(request, token, 'production.create-order', { itemNo: 'DOOR', locationCode: 'PLANT', startDate: day(9), quantity: 4, dueDate: day(10) }));
  await command(request, token, 'production.release-order', { orderNo: mo1, postingDate: day(3) });
  const mo2 = drawn(await command(request, token, 'production.create-order', { itemNo: 'BLANK', locationCode: 'PLANT', startDate: day(8), quantity: 0, batches: 2, bomAlternative: 'B', dueDate: day(8) }));
  await command(request, token, 'production.release-order', { orderNo: mo2, postingDate: day(3) });
  await command(request, token, 'production.reserve', { orderNo: mo2, componentLineNo: 1, quantity: 6, lot: 'K-22' });
  const po2 = drawn(await command(request, token, 'purchase.create-order', { vendorId: V1, orderDate: day(3), locationCode: 'PLANT', lines: [{ itemNo: 'COIL-1000', quantity: 30, unitPrice: 16.5, expectedDate: day(16) }] }));
  await command(request, token, 'purchase.issue-order', { orderNo: po2 });
  const so1 = drawn(await command(request, token, 'sales.create-order', { customerId: C1, orderDate: day(3), locationCode: 'PLANT', lines: [{ itemNo: 'DOOR', quantity: 10, unitPrice: 250.0 }], requestedDate: day(14) }));
  await command(request, token, 'sales.release-order', { orderNo: so1 });

  // G-PLAN parameters, G-SOURCING (from 1 Dec) and G-PATTERNS.
  for (const [itemNo, replenishment, leadTimeDays, batchWindowDays, nominalLength, nominalWidth, remnantLength] of [
    ['DOOR', 'production', 2, 0, null, null, null],
    ['BLANK', 'production', 1, 3, null, null, null],
    ['COIL-2000', 'purchase', 14, 0, 60, 2000, 10],
    ['COIL-1000', 'purchase', 7, 0, 30, 1000, 10],
    ['COIL-1250', 'purchase', 10, 0, 24, 1250, 10],
  ] as const)
    await command(request, token, 'planning.set-item-parameters', { itemNo, locationCode: 'PLANT', replenishment, leadTimeDays, batchWindowDays, nominalLength, nominalWidth, remnantLength });
  for (const [itemNo, vendorId, unitPrice, currency, leadTimeDays] of [
    ['COIL-1000', V1, 16.5, 'EUR', 7],
    ['COIL-1000', V2, 16.2, 'USD', 21],
    ['COIL-2000', V1, 33.0, 'EUR', 14],
    ['COIL-1250', V2, 20.52, 'USD', 10],
  ] as const) {
    const lot = itemNo === 'COIL-2000' ? 60 : itemNo === 'COIL-1250' ? 24 : 30;
    await command(request, token, 'planning.set-sourcing', { itemNo, vendorId, validFrom: day(1), unitPrice, currency, leadTimeDays, minimumQuantity: lot, orderMultiple: lot });
  }
  await command(request, token, 'planning.set-cut-pattern', { itemNo: 'BLANK', alternative: 'A', pieces: [{ itemNo: 'BLANK', width: 1000, count: 2 }] });
  await command(request, token, 'planning.set-cut-pattern', { itemNo: 'BLANK', alternative: 'B', pieces: [{ itemNo: 'BLANK', width: 1000, count: 1 }] });
  await command(request, token, 'planning.set-cut-pattern', { itemNo: 'BLANK', alternative: 'C', pieces: [{ itemNo: 'BLANK', width: 1000, count: 1 }, { itemNo: 'STRIP', width: 250, count: 1 }] });
  return { mo1, mo2, so1 };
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

async function openPlanGrid(page: Page, entry: string) {
  await openSection(page, 'Manufacturing');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: entry, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: entry })).toBeVisible();
  await pick(page, 'Item', 'Door');
  await pick(page, 'Location', 'Plant');
}

test('MRP88: the admin saves the planned orders, accepts PLN-1, three draft production orders exist and no proposal is left', async ({ page, browser, request }) => {
  test.setTimeout(300_000);
  const token = await webToken(browser, request, 'admin@dev', SCOPES);
  const { mo1, mo2, so1 } = await setUp(request, token);
  const planned = await rows(request, token, 'planning.proposals?itemNo=DOOR&locationCode=PLANT');
  expect(planned.map((p) => p.id), "the plan is MRP51's: P-1 DOOR, P-2 BLANK B, P-3 BLANK A").toEqual(['P-1', 'P-2', 'P-3']);

  await useEnglish(page);
  await page.addInitScript((id) => window.localStorage.setItem('newday.company', id), company);
  await signInUi(page, 'admin@dev');

  // Planned orders for DOOR at PLANT, then Save proposals (simulated first), executed: the set record PLN-1 opens.
  await openPlanGrid(page, 'Planned orders');
  const proposalsGrid = page.getByRole('grid', { name: 'Planned orders' });
  for (const id of ['P-1', 'P-2', 'P-3']) await expect(proposalsGrid.getByRole('row').filter({ hasText: id }).first()).toBeVisible({ timeout: 30_000 });
  await page.getByRole('button', { name: 'Save proposals', exact: true }).or(page.getByRole('link', { name: 'Save proposals', exact: true })).first().click();
  await expect(page.getByRole('heading', { level: 1, name: /Save proposals/ })).toBeVisible();
  await expect(page.getByRole('complementary', { name: /Simulation|Preview/ })).toContainText('PLN-1', { timeout: 30_000 });
  await page.getByRole('button', { name: 'Save proposals', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /PLN-1/ })).toBeVisible({ timeout: 30_000 });

  // Accept on the record: its form simulates the root and the follow-ups; Accept proposals commits them together.
  await page.getByRole('button', { name: 'Accept', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: /Accept/ })).toBeVisible();
  await expect(page.getByRole('complementary', { name: /Simulation|Preview/ })).toBeVisible();
  await page.getByRole('button', { name: 'Accept proposals', exact: true }).last().click();
  await expect(page.getByRole('heading', { level: 1, name: /PLN-1/ })).toBeVisible({ timeout: 30_000 });
  await expect(page.getByText('Accepted', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Accept', exact: true })).toHaveCount(0);

  // Three draft production orders: MRP73's DOOR 4, BLANK B 2 batches, BLANK A 2 batches, each with its sourceRef.
  const orders = await rows(request, token, 'production.order-list');
  const drafts = orders.filter((o) => o.status === 'draft').sort((a, b) => String(a.orderNo).localeCompare(String(b.orderNo), 'en', { numeric: true }));
  expect(drafts.map((o) => o.itemNo)).toEqual(['DOOR', 'BLANK', 'BLANK']);
  expect(drafts.map((o) => o.orderNo)).not.toContain(mo1);
  expect(drafts.map((o) => o.orderNo)).not.toContain(mo2);
  const sourceRefs: unknown[] = [];
  for (const o of drafts) {
    const response = await request.get(`${servers().server}/records/production-order/${String(o.orderNo)}`, { headers: rest(token, company) });
    expect(response.ok()).toBe(true);
    sourceRefs.push(((await response.json()) as { values: Json }).values.sourceRef);
  }
  expect(sourceRefs).toEqual(['PLN-1/P-1', 'PLN-1/P-2', 'PLN-1/P-3']);

  // The set lists them as created orders once its read model has applied the acceptance.
  const created = page.getByRole('region', { name: 'Created orders' });
  await expect
    .poll(async () => {
      await page.reload();
      return [...new Set(((await created.textContent()) ?? '').match(/MO-\d+/g) ?? [])].sort();
    }, { timeout: 60_000 })
    .toEqual(drafts.map((o) => String(o.orderNo)).sort());

  // Material requirements shows no proposals: every row is covered without a proposed part (MRP75).
  await openPlanGrid(page, 'Material requirements');
  const requirements = page.getByRole('grid', { name: 'Material requirements' });
  await expect(requirements.getByRole('row').filter({ hasText: `${so1}/1` })).toContainText('Covered', { timeout: 30_000 });
  await expect(requirements.getByRole('cell', { name: 'Proposed', exact: true })).toHaveCount(0);
  expect(await rows(request, token, 'planning.proposals?itemNo=DOOR&locationCode=PLANT')).toEqual([]);
  const left = await rows(request, token, 'planning.requirements?itemNo=DOOR&locationCode=PLANT');
  expect(left.length).toBeGreaterThan(0);
  expect(left.filter((r) => Number(r.proposed) !== 0 || r.status === 'proposed').map((r) => r.document)).toEqual([]);
});
