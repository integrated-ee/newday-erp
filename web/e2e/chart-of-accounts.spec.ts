import { randomUUID } from 'node:crypto';
import { expect, test, type Locator, type Page } from '@playwright/test';

// docs/specs/chart-of-accounts.md against the mock API (npm run test:e2e). Villem's #220: the simulation showed
// account numbers only, and the chart of accounts was nowhere in the app.
//   A1/A2/A10  open Kontoplaan from the navigation and from Ctrl+K; accounts by number with names and balances;
//   A6/A8      open 1200 and see its journal lines (the drill-down from the balance);
//   A12/A13    simulate a sales invoice and see "1200 Nõuded ostjate vastu"; the posted invoice's journal too.

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Posts SI-1 (3 x 100.00 at VAT 24% = 372.00) through the REST route. */
async function seedInvoice(page: Page) {
  const response = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"cust-1","postingDate":"2026-11-05","currency":"EUR","lines":[{"description":"Consulting","quantity":3,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(response.ok(), 'seeding SI-1 must succeed').toBe(true);
}

/**
 * Opens a sidebar section unless it is open (spec reports-and-navigation-ui RN65): its heading is a button with
 * aria-expanded, and a closed section does not show its links.
 */
async function openSection(page: Page, name: string, within?: Locator) {
  const heading = (within ?? page.getByRole('navigation', { name: 'Main' })).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('A1/A10: Kontoplaan is found with Ctrl+K and lists the accounts by number with names and balances', async ({ page }) => {
  await seedInvoice(page);
  await signIn(page);

  // RN60/RN65: the chart of accounts is under Finance.
  await openSection(page, 'Finance');
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Chart of accounts' })).toBeVisible();
  await page.keyboard.press('Control+k');
  await page.keyboard.type('kontoplaan');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Chart of accounts' })).toBeVisible();

  const grid = page.getByRole('grid', { name: 'Chart of accounts' });
  const receivables = grid.getByRole('row', { name: /1200/ });
  await expect(receivables).toContainText('Nõuded ostjate vastu');
  await expect(receivables).toContainText('372.00');
  await expect(grid.getByRole('row', { name: /3000/ })).toContainText('Müügitulu');
  // Sorted by number: 1200 comes before 2410 and 3000.
  const numbers = await grid.getByRole('row').allInnerTexts();
  const at = (no: string) => numbers.findIndex((text) => text.includes(no));
  expect(at('1200')).toBeLessThan(at('2410'));
  expect(at('2410')).toBeLessThan(at('3000'));
  // The admin may create accounts (setup.admin).
  await expect(page.getByRole('link', { name: 'Create G/L account' }).or(page.getByRole('button', { name: 'Create G/L account' }))).toBeVisible();
});

test('A6/A8: opening 1200 shows its details, balance and the journal lines behind it', async ({ page }) => {
  await seedInvoice(page);
  await signIn(page);
  await openSection(page, 'Finance');
  await page.getByRole('link', { name: 'Chart of accounts' }).click();

  await page.getByRole('gridcell', { name: 'Nõuded ostjate vastu' }).click();
  await expect(page).toHaveURL(/\/records\/account\/1200$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Nõuded ostjate vastu' })).toBeVisible();
  await expect(page.getByText('372.00').first()).toBeVisible();

  await expect(page.getByRole('heading', { name: 'Journal lines' })).toBeVisible();
  const line = page.getByRole('row', { name: /SI-1/ });
  await expect(line).toBeVisible();
  await expect(line).toContainText('372.00');
  // A journal line is not a record: clicking it explains that line, and the page stays on the account (#258 M1).
  await line.click();
  const panel = page.getByRole('dialog', { name: 'Explain' });
  await expect(panel).toBeVisible();
  await expect(panel).toContainText('1200 Nõuded ostjate vastu');
  await expect(page).toHaveURL(/\/records\/account\/1200$/);
  await panel.getByRole('button', { name: 'Close' }).click();

  const tabs = page.getByRole('tablist', { name: 'Record sections' });
  await expect(tabs.getByRole('tab', { name: 'History' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Edit' })).toBeVisible();
});

test('A12/A13: the simulation and the posted invoice name every account', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new sales invoice');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();

  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await page.getByRole('combobox', { name: 'Product posting group, line 1' }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: 'Tax category, line 1' }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();

  const preview = page.getByRole('complementary', { name: /Simulation/ });
  const journal = preview.getByRole('table').filter({ hasText: '2410' });
  await expect(journal).toContainText('1200 Nõuded ostjate vastu');
  await expect(journal).toContainText('3000 Müügitulu');
  await expect(journal).toContainText('2410 Käibemaks');

  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Posted SI-1' })).toBeVisible(); // ui-polish U50
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { name: 'Journal entries' })).toBeVisible();
  const posted = page.getByRole('table').filter({ hasText: 'SI-1 · ' });
  await expect(posted).toContainText('1200 Nõuded ostjate vastu');
  await expect(posted).toContainText('2410 Käibemaks');
});
