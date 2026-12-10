import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';

// docs/specs/filter-pickers.md section 6 (#367) against the mock API (npm run test:e2e): open items filtered by customer
// (the Party picker) and by receivables / payables, purchase invoices filtered by vendor. The chosen record's id, never
// its name, goes to the address; a reload shows the name again; emptying the picker removes the filter.
//
// The mock seeds vendors vend-1 Tarnija AS and vend-2 Kontoritarbed OÜ and their purchase invoices PI-1 (vend-1,
// 2026-11-04), PI-2 (vend-2, 2026-11-06), PI-3 (vend-1, 2026-11-08) on reset; each sales invoice is an open item of its
// customer; each purchase invoice one of its vendor (spec section 6).

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

/** Posts a sales invoice through REST: one line of 1 × amount at 24% VAT. */
async function seedInvoice(page: Page, customerId: string, postingDate: string, amount: number) {
  const response = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"${customerId}","postingDate":"${postingDate}","currency":"EUR","lines":[{"description":"Consulting","quantity":1,"unitPrice":${amount}.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(response.ok(), 'seeding an invoice must succeed').toBe(true);
}

/** SI-1 Põhja Puit OÜ, SI-2 Aknad ja Uksed AS, SI-3 Põhja Puit OÜ. */
async function seedSalesInvoices(page: Page) {
  await seedInvoice(page, 'cust-1', '2026-11-02', 100);
  await seedInvoice(page, 'cust-2', '2026-11-05', 200);
  await seedInvoice(page, 'cust-1', '2026-11-07', 300);
}

const table = (page: Page, name: RegExp) => page.getByRole('grid', { name });
/** The numbers in the list, top to bottom: the first cell of each body row. */
const numbers = async (page: Page, name: RegExp) => (await table(page, name).locator('tbody tr').locator('td:first-child').allTextContents()).map((t) => t.trim());
const sorted = async (page: Page, name: RegExp) => (await numbers(page, name)).sort();
const query = (page: Page) => new URL(page.url()).searchParams;
/** The address as a person could share it, decoded: no name may appear in it. */
const address = (page: Page) => decodeURIComponent(page.url());

const OPEN_ITEMS = /^(Open items|Avatud kanded)$/;
const PURCHASE_INVOICES = /^(Purchase invoices|Ostuarved)$/;

async function openList(page: Page, view: string, heading: string, search = '') {
  await page.goto(`/views/${view}${search}`);
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('FP60: open items by customer; the id goes to the address, the name comes back after a reload; emptying removes it', async ({ page }) => {
  await signIn(page);
  await seedSalesInvoices(page);
  await openList(page, 'open-item.list', 'Open items');
  await expect.poll(() => sorted(page, OPEN_ITEMS)).toEqual(['PI-1', 'PI-2', 'PI-3', 'SI-1', 'SI-2', 'SI-3']);

  const party = page.getByRole('combobox', { name: 'Party' });
  await party.fill('akn');
  await page.getByRole('option', { name: /Aknad ja Uksed AS/ }).click();

  await expect.poll(() => numbers(page, OPEN_ITEMS)).toEqual(['SI-2']);
  await expect.poll(() => query(page).get('partyId')).toBe('cust-2');
  expect(address(page)).not.toMatch(/aknad|uksed/i);
  await expect(party).toHaveValue('Aknad ja Uksed AS');

  await page.reload();
  await expect(page.getByRole('combobox', { name: 'Party' })).toHaveValue('Aknad ja Uksed AS');
  await expect.poll(() => numbers(page, OPEN_ITEMS)).toEqual(['SI-2']);
  expect(address(page)).not.toMatch(/aknad|uksed/i);

  await page.getByRole('combobox', { name: 'Party' }).fill('');
  await page.keyboard.press('Tab');
  await expect.poll(() => query(page).has('partyId')).toBe(false);
  await expect.poll(() => sorted(page, OPEN_ITEMS)).toEqual(['PI-1', 'PI-2', 'PI-3', 'SI-1', 'SI-2', 'SI-3']);
});

test('FP61: open items by receivables or payables', async ({ page }) => {
  await signIn(page);
  await seedSalesInvoices(page);
  await openList(page, 'open-item.list', 'Open items');

  await page.getByRole('combobox', { name: 'Receivables / payables' }).selectOption({ label: 'Payables' });

  await expect.poll(() => sorted(page, OPEN_ITEMS)).toEqual(['PI-1', 'PI-2', 'PI-3']);
  expect(query(page).get('partyKind')).toBe('vendor');

  await page.getByRole('combobox', { name: 'Receivables / payables' }).selectOption({ label: 'Receivables' });
  await expect.poll(() => sorted(page, OPEN_ITEMS)).toEqual(['SI-1', 'SI-2', 'SI-3']);
  expect(query(page).get('partyKind')).toBe('customer');
});

test('FP62: purchase invoices by vendor, newest first; Status keeps the vendor', async ({ page }) => {
  await signIn(page);
  await openList(page, 'purchase.invoice-list', 'Purchase invoices');
  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-3', 'PI-2', 'PI-1']);

  const vendor = page.getByRole('combobox', { name: 'Vendor' });
  await vendor.fill('tarn');
  await page.getByRole('option', { name: /Tarnija AS/ }).click();

  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-3', 'PI-1']);
  expect(query(page).get('vendorId')).toBe('vend-1');
  expect(address(page)).not.toMatch(/tarnija/i);

  await page.getByRole('combobox', { name: 'Status' }).selectOption({ label: 'Posted' });
  await expect.poll(() => query(page).get('status')).toBe('posted');
  expect(query(page).get('vendorId')).toBe('vend-1');
  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-3', 'PI-1']);
  await expect(vendor).toHaveValue('Tarnija AS');
});

test('FP37: the vendor picker by keyboard only; Escape keeps the choice', async ({ page }) => {
  await signIn(page);
  await openList(page, 'purchase.invoice-list', 'Purchase invoices');
  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-3', 'PI-2', 'PI-1']);

  await page.getByRole('combobox', { name: 'Vendor' }).focus();
  await page.keyboard.type('kont');
  await expect(page.getByRole('option', { name: /Kontoritarbed OÜ/ })).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');

  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-2']);
  expect(query(page).get('vendorId')).toBe('vend-2');

  await page.keyboard.type('x');
  await page.keyboard.press('Escape');
  await expect(page.getByRole('combobox', { name: 'Vendor' })).toHaveValue('Kontoritarbed OÜ');
  expect(query(page).get('vendorId')).toBe('vend-2');
});

test('FP33: an address with a vendor id opens filtered and names the vendor', async ({ page }) => {
  await signIn(page);
  await openList(page, 'purchase.invoice-list', 'Purchase invoices', '?vendorId=vend-2');

  await expect(page.getByRole('combobox', { name: 'Vendor' })).toHaveValue('Kontoritarbed OÜ');
  await expect.poll(() => numbers(page, PURCHASE_INVOICES)).toEqual(['PI-2']);
});

test('FP63: Estonian labels of the pickers and the receivables / payables filter', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page);

  await openList(page, 'purchase.invoice-list', 'Ostuarved');
  await expect(page.getByRole('combobox', { name: 'Hankija' })).toBeVisible();

  await openList(page, 'open-item.list', 'Avatud kanded');
  await expect(page.getByRole('combobox', { name: 'Osapool' })).toBeVisible();
  const side = page.getByRole('combobox', { name: 'Nõuded / võlad' });
  await expect(side.getByRole('option')).toHaveText(['Kõik', 'Nõuded', 'Võlad']);
});
