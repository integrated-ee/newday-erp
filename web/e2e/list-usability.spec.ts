import { randomUUID } from 'node:crypto';
import { expect, test, type Locator, type Page } from '@playwright/test';

// docs/specs/slice-4/list-usability.md against the mock API (npm run test:e2e): what a person sees of #245 on Sales
// invoices. Search (LU50), sortable headers with the default newest first (LU51, LU52), the status and posting date
// filters (LU53, LU55), rows as real links that Ctrl+click and the middle button open in a new tab (LU56), one Tab stop
// with the arrow keys (LU57), the title once (LU58), the state in the address (LU59, LU60), Estonian (LU63).
// The mock answers q, sort, status and posting date ranges as the server does (spec section 2).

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

/** Posts an invoice through REST: one line of 1 × amount at 24% VAT. */
async function seedInvoice(page: Page, customerId: string, postingDate: string, amount: number) {
  const response = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"${customerId}","postingDate":"${postingDate}","currency":"EUR","lines":[{"description":"Consulting","quantity":1,"unitPrice":${amount}.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(response.ok(), 'seeding an invoice must succeed').toBe(true);
}

async function seedCreditMemo(page: Page, invoiceNo: string) {
  const response = await page.request.post('/api/commands/sales.post-credit-memo', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","invoiceNo":"${invoiceNo}","postingDate":"2026-11-20"}`,
  });
  expect(response.ok(), `crediting ${invoiceNo} must succeed`).toBe(true);
}

/**
 * SI-1 Põhja Puit OÜ 2026-11-02, SI-2 Aknad ja Uksed AS 2026-11-05, SI-3 Põhja Puit OÜ 2026-11-03, SI-4 Aknad ja Uksed
 * AS 2026-11-10; SI-2 credited. Newest first: SI-4, SI-2, SI-3, SI-1.
 */
async function seedInvoices(page: Page) {
  await seedInvoice(page, 'cust-1', '2026-11-02', 100);
  await seedInvoice(page, 'cust-2', '2026-11-05', 200);
  await seedInvoice(page, 'cust-1', '2026-11-03', 300);
  await seedInvoice(page, 'cust-2', '2026-11-10', 400);
  await seedCreditMemo(page, 'SI-2');
}

const table = (page: Page) => page.getByRole('grid', { name: /^(Sales invoices|Müügiarved)$/ });
const bodyRows = (page: Page) => table(page).locator('tbody tr');
/** The numbers in the list, top to bottom: the first cell of each row. */
const numbers = async (page: Page) => (await bodyRows(page).locator('td:first-child').allTextContents()).map((t) => t.trim());
const header = (page: Page, name: RegExp) => table(page).getByRole('columnheader', { name });
const NUMBER = /^(No\.|Number)/;
const CUSTOMER = /^Customer/;
const POSTING_DATE = /^(Date|Posting date)/;
const query = (page: Page) => new URL(page.url()).searchParams;

async function openInvoices(page: Page, search = '') {
  await page.goto('/views/sales.invoice-list' + search);
  await expect(page.getByRole('heading', { level: 1, name: 'Sales invoices' })).toBeVisible();
  await expect(bodyRows(page).first()).toBeVisible();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('LU51, LU58: newest first with Posting date marked descending, and the title shown once', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);

  await expect.poll(() => numbers(page)).toEqual(['SI-4', 'SI-2', 'SI-3', 'SI-1']);
  await expect(header(page, POSTING_DATE)).toHaveAttribute('aria-sort', 'descending');
  // Once in the page's content: the heading, no table caption repeating it (the sidebar link is outside main).
  await expect(page.locator('main').getByText('Sales invoices', { exact: true })).toHaveCount(1);
  await expect(page.locator('main caption')).toHaveCount(0);
});

test('LU50, LU60: typing in Search asks the server and the address follows', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);

  await page.getByRole('searchbox', { name: 'Search' }).fill('aknad');

  await expect.poll(() => numbers(page)).toEqual(['SI-4', 'SI-2']);
  await expect.poll(() => query(page).get('q')).toBe('aknad');

  await page.getByRole('searchbox', { name: 'Search' }).fill('si-3');
  await expect.poll(() => numbers(page)).toEqual(['SI-3']);

  await page.getByRole('searchbox', { name: 'Search' }).fill('');
  await expect.poll(() => numbers(page)).toEqual(['SI-4', 'SI-2', 'SI-3', 'SI-1']);
  await expect.poll(() => query(page).has('q')).toBe(false);
});

test('LU52: clicking Customer sorts by customer, again reverses; the default order leaves the address', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);

  await header(page, CUSTOMER).getByRole('button').click();
  await expect.poll(() => numbers(page)).toEqual(['SI-2', 'SI-4', 'SI-1', 'SI-3']);
  await expect(header(page, CUSTOMER)).toHaveAttribute('aria-sort', 'ascending');
  await expect.poll(() => query(page).get('sort')).toBe('customerName');

  await header(page, CUSTOMER).getByRole('button').click();
  await expect.poll(() => numbers(page)).toEqual(['SI-3', 'SI-1', 'SI-4', 'SI-2']);

  await header(page, NUMBER).getByRole('button').click();
  await expect.poll(() => numbers(page)).toEqual(['SI-1', 'SI-2', 'SI-3', 'SI-4']);

  await header(page, POSTING_DATE).getByRole('button').click();
  await expect.poll(() => numbers(page)).toEqual(['SI-1', 'SI-3', 'SI-2', 'SI-4']);
  await header(page, POSTING_DATE).getByRole('button').click();
  await expect.poll(() => numbers(page)).toEqual(['SI-4', 'SI-2', 'SI-3', 'SI-1']);
  await expect.poll(() => query(page).has('sort')).toBe(false);
});

test('LU53, LU55: Status Credited and a posting date range; Clear filters brings every invoice back', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);

  await page.getByRole('combobox', { name: 'Status' }).selectOption({ label: 'Credited' });
  await expect.poll(() => numbers(page)).toEqual(['SI-2']);

  await page.getByRole('combobox', { name: 'Status' }).selectOption({ label: 'All' });
  const range = page.getByRole('group', { name: /^(Date|Posting date)$/ });
  await range.getByLabel('From').fill('2026-11-03');
  await range.getByLabel('To').fill('2026-11-05');
  await range.getByLabel('To').press('Tab');
  await expect.poll(() => numbers(page)).toEqual(['SI-2', 'SI-3']);
  await expect.poll(() => [query(page).get('postingDateFrom'), query(page).get('postingDateTo')]).toEqual(['2026-11-03', '2026-11-05']);

  await page.getByRole('searchbox', { name: 'Search' }).fill('zzz');
  await expect(page.getByText('No rows match the search or filters.')).toBeVisible();
  await page.getByRole('button', { name: 'Clear filters' }).click();
  await expect.poll(() => numbers(page)).toEqual(['SI-4', 'SI-2', 'SI-3', 'SI-1']);
});

test('LU59: an address with a search, sort and filters opens the list that way (a reload keeps it)', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page, '?q=puit&sort=number&postingDateFrom=2026-11-03');

  await expect.poll(() => numbers(page)).toEqual(['SI-3']);
  await expect(page.getByRole('searchbox', { name: 'Search' })).toHaveValue('puit');
  await expect(header(page, NUMBER)).toHaveAttribute('aria-sort', 'ascending');

  await page.reload();
  await expect.poll(() => numbers(page)).toEqual(['SI-3']);
});

test('LU56: the number is a link; Ctrl+click and the middle button open the record in a new tab and the list stays', async ({ page, context }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);
  const link = table(page).getByRole('link', { name: 'SI-3', exact: true });
  await expect(link).toHaveAttribute('href', '/records/sales-invoice/SI-3');

  const [tab] = await Promise.all([context.waitForEvent('page'), link.click({ modifiers: ['ControlOrMeta'] })]);
  await tab.waitForLoadState();
  expect(new URL(tab.url()).pathname).toBe('/records/sales-invoice/SI-3');
  await expect(page).toHaveURL(/\/views\/sales\.invoice-list/);
  await tab.close();

  const [middle] = await Promise.all([context.waitForEvent('page'), table(page).getByRole('link', { name: 'SI-1', exact: true }).click({ button: 'middle' })]);
  await middle.waitForLoadState();
  expect(new URL(middle.url()).pathname).toBe('/records/sales-invoice/SI-1');
  await expect(page).toHaveURL(/\/views\/sales\.invoice-list/);
  await middle.close();

  await link.click();
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-3$/);
});

test('LU57: the list is one Tab stop; ↓ moves to the next row and Enter opens it', async ({ page }) => {
  await signIn(page);
  await seedInvoices(page);
  await openInvoices(page);
  const rows = bodyRows(page);
  const isFocused = (row: Locator) => row.evaluate((el) => el === document.activeElement);

  // The last header button is the last Tab stop before the rows.
  await table(page).locator('thead button').last().focus();
  await page.keyboard.press('Tab');
  await expect.poll(() => isFocused(rows.nth(0))).toBe(true);

  await page.keyboard.press('ArrowDown');
  await expect.poll(() => isFocused(rows.nth(1))).toBe(true);
  await page.keyboard.press('End');
  await expect.poll(() => isFocused(rows.nth(3))).toBe(true);
  await page.keyboard.press('ArrowUp');
  await expect.poll(() => isFocused(rows.nth(2))).toBe(true);

  // One more Tab leaves the list: focus is no longer inside the table.
  await page.keyboard.press('Tab');
  await expect.poll(() => table(page).evaluate((el) => el.contains(document.activeElement))).toBe(false);
  await page.keyboard.press('Shift+Tab');
  await expect.poll(() => isFocused(rows.nth(2))).toBe(true);

  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-3$/);
});

test('LU63: in Estonian the controls are Otsi, Olek (Kõik), Alates and Kuni', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page);
  await seedInvoices(page);
  await page.goto('/views/sales.invoice-list');
  await expect(page.getByRole('heading', { level: 1, name: 'Müügiarved' })).toBeVisible();

  await expect(page.getByRole('searchbox', { name: 'Otsi' })).toBeVisible();
  const status = page.getByRole('combobox', { name: 'Olek' });
  await expect(status.locator('option').first()).toHaveText('Kõik');
  const range = page.getByRole('group', { name: /^(Kuupäev|Kande kuupäev)$/ });
  await expect(range.getByLabel('Alates')).toBeVisible();
  await expect(range.getByLabel('Kuni')).toBeVisible();

  await page.getByRole('searchbox', { name: 'Otsi' }).fill('zzz');
  await expect(page.getByText('Otsingule või filtritele vastavaid ridu pole.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Tühjenda filtrid' })).toBeVisible();
});
