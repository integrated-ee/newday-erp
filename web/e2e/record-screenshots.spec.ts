import { expect, test, type Page } from '@playwright/test';

// Images of the record view, History, explain panel and credit memo flow for pull requests
// (npm run screenshots → docs/design/screenshots). Runs against the mock API only.

test.use({ timezoneId: 'Europe/Tallinn' });

const API = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };
const shot = (name: string) => `../docs/design/screenshots/${name}.png`;

async function signIn(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

async function postInvoice(page: Page) {
  const body =
    '{"commandId":"6f1d2c3b-0000-4000-8000-000000000001","customerId":"cust-1","postingDate":"2026-11-05","currency":"EUR",' +
    '"lines":[{"description":"Consulting","quantity":3,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"},' +
    '{"description":"Travel","quantity":1.5,"unitPrice":40.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}';
  const response = await page.request.post('/api/commands/sales.post-invoice', { headers: API, data: body });
  expect(response.ok()).toBe(true);
}

test('record view, history, explain and credit memo screenshots @screenshots', async ({ page }) => {
  await signIn(page);

  // U4: the designed invoice layout with currency defaulted, totals and journal lines; no trailing zeros on quantity.
  await page.goto('/views/sales.invoice');
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await page.getByRole('combobox', { name: 'Product posting group, line 1' }).fill('serv');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: 'Tax category, line 1' }).fill('stand');
  await page.getByRole('option', { name: /STANDARD/ }).click();
  await expect(page.getByText('Balanced')).toBeVisible();
  await page.screenshot({ path: shot('invoice-simulate-totals'), fullPage: true });

  // U3: the customer record and its History tab (an agent's change for a person).
  await page.goto('/views/customer.list');
  await page.getByRole('cell', { name: 'Aknad ja Uksed AS' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Aknad ja Uksed AS' })).toBeVisible();
  await page.screenshot({ path: shot('customer-record'), fullPage: true });
  await page.getByRole('tab', { name: 'History' }).click();
  await expect(page.getByText('Agent · intake')).toBeVisible();
  await page.screenshot({ path: shot('customer-history'), fullPage: true });

  // U5: a posted invoice; explain its VAT line (E2), then the customer's balance (E1).
  await postInvoice(page);
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
  await page.screenshot({ path: shot('invoice-record'), fullPage: true });
  await page.getByRole('button', { name: 'Explain account 2410: 86.40' }).click();
  await expect(page.getByRole('dialog', { name: 'Explain' }).getByText('Tax category')).toBeVisible();
  await page.screenshot({ path: shot('explain-vat-line') });
  await page.keyboard.press('Escape');

  // U6: credit it; the preview shows the reversing lines before anything is typed.
  await page.getByRole('button', { name: 'Credit' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Credit memo' })).toBeVisible();
  await expect(page.getByText('Balanced')).toBeVisible();
  await page.screenshot({ path: shot('credit-memo-preview'), fullPage: true });
  await page.getByLabel('Reason').fill('Goods returned'); // a credit memo needs its reason (#368, PV52)
  await page.getByRole('button', { name: 'Post credit memo' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Posted SC-\d+$/ })).toBeVisible(); // ui-polish U50

  await page.goto('/records/customer/cust-1');
  await page.getByRole('button', { name: /^Explain Balance/ }).click();
  await expect(page.getByRole('dialog', { name: 'Explain' }).getByRole('link', { name: 'SC-1' })).toBeVisible();
  await page.screenshot({ path: shot('explain-balance') });
  await page.keyboard.press('Escape');

  // Estonian: dates as 05.11.2026, decimal commas.
  await page.goto('/records/sales-invoice/SI-1');
  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();
  await expect(page.getByText('05.11.2026').first()).toBeVisible();
  await page.screenshot({ path: shot('invoice-record-et'), fullPage: true });
});
