import { expect, test, type Page } from '@playwright/test';

// Smoke test against the mock API (npm run test:e2e). Covers U1 (home, palette, et/en, company
// switch), U2 (palette "new customer" → generated form → customer.create) and U7 (refusal on the field
// with its next step), plus the live simulate preview of the designed invoice layout.
// The mock serves the real customer and sales contracts (#207): each invoice line takes a product posting
// group and a tax category, picked from their lookups.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Picks the line's product posting group SERVICES and tax category STANDARD from their lookups. */
async function pickLineCodes(page: Page, line = 1) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('sign in reaches the home queue; palette, language and company switch work (U1)', async ({ page }) => {
  await signIn(page);
  await expect(page.getByRole('cell', { name: /Proposal: create customer/ })).toBeVisible();
  await expect(page.getByText('Agent · Intake')).toBeVisible();

  // Estonian labels.
  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Töölaud' })).toBeVisible();
  await page.getByRole('group', { name: 'Keel' }).getByRole('button', { name: 'EN' }).click();

  // Company switch from the top bar.
  await page.getByRole('button', { name: /Company: Demo OÜ/ }).click();
  await page.getByRole('menuitemradio', { name: /Näidis Teenused OÜ/ }).click();
  await expect(page.getByRole('button', { name: /Company: Näidis Teenused OÜ/ })).toBeVisible();
  await expect(page.getByText('Nothing is waiting for you.')).toBeVisible();

  // Palette from the keyboard.
  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog', { name: 'Command palette' });
  await expect(palette).toBeVisible();
  await page.keyboard.type('switch demo');
  await page.keyboard.press('Enter');
  await expect(palette).toBeHidden();
  await expect(page.getByRole('button', { name: /Company: Demo OÜ/ })).toBeVisible();
});

test('palette "new customer" opens the generated form; save runs customer.create; refusal shows on the field (U2, U7)', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new customer');
  await expect(page.getByRole('option').first()).toContainText('Create customer');
  await page.keyboard.press('Enter');

  // A command with a form view is offered once, as that view (explain-palette-et E23).
  await expect(page).toHaveURL(/\/views\/customer\.create$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Create customer' })).toBeVisible();
  const name = page.getByLabel('Name', { exact: true });
  await expect(name).toBeVisible();
  await expect(page.getByLabel('Registration number')).toBeVisible();

  // Refusal: no name → customer.name-required on the Name field.
  await page.getByRole('combobox', { name: 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();
  await page.getByRole('button', { name: 'Create customer' }).click();
  await expect(name).toHaveAttribute('aria-invalid', 'true');
  await expect(page.getByText('The customer needs a name.')).toBeVisible();

  // Fixing the field and saving again creates the customer. (The real customer.create has no
  // duplicate-registration-number rule; the refusal with a next step is covered by period.closed below.)
  await name.fill('Saare Kala OÜ');
  await page.getByLabel('Registration number').fill('16000001');
  await page.getByRole('button', { name: 'Create customer' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible(); // ui-polish U51: lands on the record
  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeVisible();

  // The sidebar's link: since ui-polish U54 the record's breadcrumb links to Customers too.
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Customers' }).click();
  await expect(page.getByRole('gridcell', { name: 'Saare Kala OÜ' })).toBeVisible();
});

test('designed invoice layout simulates on leaving a field and posts (U4 preview, U7 period closed)', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new sales invoice');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();

  const customer = page.getByRole('combobox', { name: 'Customer' });
  await customer.fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('15.10.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await pickLineCodes(page);

  // The preview shows the refusal from simulate; posting shows it on the field with the next step.
  const preview = page.getByRole('complementary', { name: /Simulation/ });
  await expect(preview.getByText('Would be refused')).toBeVisible();
  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  await expect(page.getByLabel('Posting date')).toHaveAttribute('aria-invalid', 'true');
  const reopen = page.getByRole('form', { name: 'New sales invoice' }).getByRole('button', { name: 'Reopen period' });
  await expect(reopen).toBeVisible();

  // Input that does not parse is never posted with the previous value.
  await page.getByLabel('Quantity, line 1').fill('3,5,1');
  await page.keyboard.press('Control+Enter');
  await expect(page.getByText('Enter a number.')).toBeVisible();
  await expect(page.getByLabel('Quantity, line 1')).toBeFocused();
  await page.getByLabel('Quantity, line 1').fill('3');

  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Posting date').blur();
  await expect(preview.getByRole('table')).toContainText('372.00'); // 3 × 100.00 + 24% VAT
  await expect(preview.getByText('Balanced')).toBeVisible();
  await expect(preview.locator('.preview-number')).toContainText('SI-1');

  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  // ui-polish U50: posting lands on the posted invoice with a notice instead of a result page.
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(page.getByRole('status').filter({ hasText: 'Posted SI-1' })).toBeVisible();
});

test('screenshots for the pull request @screenshots', async ({ page }) => {
  await signIn(page);
  await page.screenshot({ path: '../docs/design/screenshots/web-shell-home.png' });

  await page.keyboard.press('Control+k');
  await page.keyboard.type('new cust');
  await page.screenshot({ path: '../docs/design/screenshots/web-shell-palette.png' });
  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: 'Create customer' }).click();
  await expect(page.getByText('The customer needs a name.')).toBeVisible();
  await page.screenshot({ path: '../docs/design/screenshots/web-shell-customer-form-error.png', fullPage: true });

  await page.goto('/views/sales.invoice');
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await pickLineCodes(page);
  await expect(page.getByText('Balanced')).toBeVisible();
  await page.screenshot({ path: '../docs/design/screenshots/web-shell-invoice-simulate.png', fullPage: true });
});
