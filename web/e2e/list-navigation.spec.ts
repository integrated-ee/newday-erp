import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';

// docs/specs/slice-4/list-usability.md LU56 against the mock API: a plain click on a list row's link opens the record
// inside the app (client-side routing), never a full page load. A marker on `window` survives only without a reload.

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

test.beforeEach(async ({ page }) => {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('LU56: a plain click on a row link routes to the record without reloading the page', async ({ page }) => {
  const seeded = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"cust-1","postingDate":"2026-11-02","currency":"EUR","lines":[{"description":"Consulting","quantity":1,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(seeded.ok(), 'seeding an invoice must succeed').toBe(true);

  await page.goto('/');
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
  await page.goto('/views/sales.invoice-list');
  const grid = page.getByRole('grid', { name: 'Sales invoices' });
  await expect(grid.getByRole('link', { name: 'SI-1', exact: true })).toBeVisible();

  await page.evaluate(() => {
    (window as unknown as { __listMarker?: string }).__listMarker = 'still here';
  });
  await grid.getByRole('link', { name: 'SI-1', exact: true }).click();

  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
  expect(await page.evaluate(() => (window as unknown as { __listMarker?: string }).__listMarker)).toBe('still here');
});
