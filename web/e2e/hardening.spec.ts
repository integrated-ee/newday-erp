import { expect, test, type Page, type Request } from '@playwright/test';

// docs/specs/slice-1-hardening.md end to end on the mock API (npm run test:e2e):
//   H11 + H15 (#231, #233): Edit of a customer cannot switch the customer; emptying VAT number and payment
//              terms clears them (explicit nulls on the wire), the record shows "—" and 14 days, History shows it;
//   H16 + H17 (#233): History rows show versions; "Restore this version" opens customer.restore-version
//              prefilled and locked, and restoring version 1 brings its data back as a new change;
//   H1 + H4 (#234): in English, a unit price "0,125" is 0.125 on screen and on the wire; a quantity "1,500"
//              is refused as ambiguous with both readings, and nothing is posted.
// The mock serves the real customer and sales contracts; Aknad ja Uksed AS (cust-2) is at version 2
// (created with 14 days, changed to 21 days by an agent), VAT number EE101122334.

test.use({ timezoneId: 'Europe/Tallinn' });

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Collects the bodies of POST /api/commands/{name} (execute only, not simulate). */
function executed(page: Page, name: string): Record<string, unknown>[] {
  const bodies: Record<string, unknown>[] = [];
  page.on('request', (request: Request) => {
    if (request.method() === 'POST' && new URL(request.url()).pathname === `/api/commands/${name}`) {
      bodies.push(JSON.parse(request.postData() ?? '{}') as Record<string, unknown>);
    }
  });
  return bodies;
}

/** Picks the line's product posting group SERVICES and tax category STANDARD (as e2e/smoke.spec.ts does):
 *  sales.post-invoice requires both before the form simulates. */
async function pickLineCodes(page: Page, line = 1) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

const historyTab = (page: Page) => page.getByRole('tablist', { name: 'Record sections' }).getByRole('tab', { name: 'History' });

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('H11, H15: Edit keeps to its customer; emptied VAT number and payment terms are cleared and shown in History', async ({ page }) => {
  const updates = executed(page, 'customer.update');
  await signIn(page);
  await page.goto('/records/customer/cust-2');
  await expect(page.getByRole('heading', { level: 1, name: 'Aknad ja Uksed AS' })).toBeVisible();
  await page.getByRole('button', { name: 'Edit' }).click();

  // H15: the customer is shown, not offered as a picker.
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Aknad ja Uksed AS');
  await expect(page.getByRole('combobox', { name: 'Customer' })).toHaveCount(0);

  // H11: empty two fields and save.
  await page.getByLabel('VAT number').fill('');
  await page.getByLabel('Payment terms (days)').fill('');
  await page.getByRole('button', { name: 'Change customer' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible(); // ui-polish U51: lands on the record

  expect(updates).toHaveLength(1);
  expect(updates[0]!['customerId']).toBe('cust-2');
  expect(updates[0]).toHaveProperty('vatNumber', null);
  expect(updates[0]).toHaveProperty('paymentTermsDays', null);
  expect(updates[0]!['registrationNumber']).toBe('11223344');

  await page.goto('/records/customer/cust-2');
  await expect(page.getByRole('heading', { level: 1, name: 'Aknad ja Uksed AS' })).toBeVisible();
  await expect(page.getByText('EE101122334')).toHaveCount(0);
  await historyTab(page).click();
  const change = page.getByRole('row', { name: /VAT number: EE101122334 →/ });
  await expect(change).toBeVisible();
  await expect(change).toContainText('Payment terms (days): 21 → 14');
  await expect(change).toContainText('Change customer');
});

test('H16, H17: History shows versions; restoring version 1 issues customer.restore-version and brings 14 days back', async ({ page }) => {
  const restores = executed(page, 'customer.restore-version');
  await signIn(page);
  await page.goto('/records/customer/cust-2');
  await historyTab(page).click();

  const rows = page.getByRole('tabpanel', { name: 'History' }).getByRole('row').filter({ has: page.getByRole('cell') });
  await expect(rows).toHaveCount(2);
  await expect(rows.nth(0).getByRole('cell').first()).toHaveText('1');
  await expect(rows.nth(1).getByRole('cell').first()).toHaveText('2');
  await expect(rows.nth(1).getByRole('button', { name: 'Restore this version' }), 'the current version cannot be restored').toHaveCount(0);

  await rows.nth(0).getByRole('button', { name: 'Restore this version' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Restore customer version' })).toBeVisible();
  await expect(page.getByRole('combobox', { name: 'Customer' })).toHaveCount(0);
  const version = page.getByLabel('Version', { exact: true });
  await expect(version).toHaveValue('1');
  await expect(version).not.toBeEditable();

  await page.getByRole('button', { name: 'Restore customer version' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible(); // ui-polish U51: lands on the record
  expect(restores).toHaveLength(1);
  expect(restores[0]).toMatchObject({ customerId: 'cust-2', version: 1, expectedVersion: 2 });

  await page.goto('/records/customer/cust-2');
  await historyTab(page).click();
  const restored = page.getByRole('row', { name: /Payment terms \(days\): 21 → 14/ });
  await expect(restored).toBeVisible();
  await expect(restored).toContainText('Restore customer version');
  await expect(restored.getByRole('cell').first()).toHaveText('3');
});

test('H1, H4: in English "0,125" is 0.125 and "1,500" is refused as ambiguous; nothing is posted', async ({ page }) => {
  const posts = executed(page, 'sales.post-invoice');
  const simulated: string[] = [];
  page.on('request', (request) => {
    if (request.method() === 'POST' && new URL(request.url()).pathname === '/api/commands/sales.post-invoice/simulate') {
      simulated.push(request.postData() ?? '');
    }
  });
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new sales invoice');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();

  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Screws');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('0,125');
  await pickLineCodes(page);
  await page.getByLabel('Description, line 1').focus();

  // H1: 0.125, not 125.00.
  await expect(page.getByLabel('Unit price, line 1')).toHaveValue('0.125');
  await expect.poll(() => simulated.some((body) => /"unitPrice":0\.125\b/.test(body))).toBe(true);
  expect(simulated.some((body) => /"unitPrice":125\b/.test(body))).toBe(false);

  // H4: "1,500" is refused on the field, naming both readings.
  const quantity = page.getByLabel('Quantity, line 1');
  await quantity.fill('1,500');
  await page.getByLabel('Description, line 1').focus();
  await expect(quantity).toHaveAttribute('aria-invalid', 'true');
  const describedBy = (await quantity.getAttribute('aria-describedby')) ?? '';
  const message = (await Promise.all(describedBy.split(/\s+/).filter(Boolean).map((id) => page.locator(`[id="${id}"]`).textContent()))).join(' ');
  expect(message).toContain('1.5');
  expect(message).toContain('1500');

  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  await expect(page.getByText('Done')).toHaveCount(0);
  expect(posts, 'an ambiguous quantity must never be posted').toHaveLength(0);
  expect(simulated.some((body) => /"quantity":1500\b/.test(body))).toBe(false);
});
