import { expect, test, type Locator, type Page } from '@playwright/test';

// Against the mock API (npm run test:e2e), spec docs/specs/form-usability.md end to end, the way a Business
// Central user enters an invoice: Ctrl+K → New sales invoice → the cursor is in Customer (F29) with today's
// posting date (F18) → type the beginning of the name + Tab (F10) → lines with Enter, typed codes in the
// pickers (F26, F6/F7) → a long description fits (F28) → post with an empty line: every missing cell at once
// (F30) → Ctrl+Delete the empty line (F27) → leave by the sidebar and by Back: the in-app question (F12, F13).
// And sign out shows Sign in at once (F2, dev sign-in in mock mode).

test.use({ timezoneId: 'Europe/Tallinn' });

const NOW = new Date('2026-11-10T10:00:00Z');
const TODAY = '2026-11-10';
const LONG_DESCRIPTION = 'Konsultatsioonid ja projektijuhtimine, november';

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'accountant@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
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
  await page.clock.setFixedTime(NOW);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('BC keyboard flow: Ctrl+K, typed codes, Enter through the lines, all errors at once, leave asks', async ({ page }) => {
  await signIn(page);

  // F29 + F18: from the palette the form opens with the cursor in Customer and today's posting date.
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new sales invoice');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer).toBeFocused();
  await expect(page.getByLabel('Posting date', { exact: true })).toHaveValue(TODAY);
  await expect(page.getByLabel('Supply date', { exact: true }), 'F21: the supply date is on the form').toBeVisible();

  // F10: the beginning of the name + Tab takes it and moves on.
  await page.keyboard.type('põhja');
  await page.keyboard.press('Tab');
  await expect(customer).toHaveValue('Põhja Puit OÜ');
  await expect(customer).not.toBeFocused();

  // F26: Enter moves through the line; pickers take the typed code; the last cell starts line 2.
  await page.getByLabel('Description, line 1').focus();
  await page.keyboard.type(LONG_DESCRIPTION);
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('Quantity, line 1')).toBeFocused();
  await page.keyboard.type('3');
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('Unit price, line 1')).toBeFocused();
  await page.keyboard.type('100');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('combobox', { name: 'Product posting group, line 1' })).toBeFocused();
  await page.keyboard.type('serv');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('combobox', { name: 'Product posting group, line 1' })).toHaveValue('SERVICES');
  await expect(page.getByRole('combobox', { name: 'Tax category, line 1' })).toBeFocused();
  await page.keyboard.type('STAN');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('combobox', { name: 'Tax category, line 1' })).toHaveValue('STANDARD');
  await expect(page.getByLabel('Description, line 2')).toBeFocused();

  // F28: the whole description is visible at 1440 px.
  const description = page.getByLabel('Description, line 1');
  await expect(description).toHaveValue(LONG_DESCRIPTION);
  const fits = await description.evaluate((el) => (el as HTMLInputElement).scrollWidth <= (el as HTMLInputElement).clientWidth + 1);
  expect(fits, 'the description column must show the whole text').toBe(true);
  const descriptionWidth = (await description.boundingBox())!.width;
  const pickerWidth = (await page.getByRole('combobox', { name: 'Tax category, line 1' }).boundingBox())!.width;
  expect(descriptionWidth, 'the description takes the free width; pickers keep theirs').toBeGreaterThan(pickerWidth);

  // F25: the line amount from the simulation.
  await expect(page.locator('.lines-grid').getByRole('columnheader', { name: /^Amount/ })).toBeVisible();
  await expect(page.locator('.lines-grid').getByRole('row').filter({ has: description })).toContainText('300.00');

  // F30: posting with a half-filled line 2 marks all its empty required cells at once and puts the cursor in
  // the first. (Review M2: a line left completely blank is ignored, as in Business Central, so only the
  // quantity is typed here.)
  await page.keyboard.press('Enter');
  await expect(page.getByLabel('Quantity, line 2')).toBeFocused();
  await page.keyboard.type('2');
  await page.keyboard.press('Control+Enter');
  for (const label of ['Description, line 2', 'Unit price, line 2']) {
    await expect(page.getByLabel(label), label).toHaveAttribute('aria-invalid', 'true');
  }
  for (const name of ['Product posting group, line 2', 'Tax category, line 2']) {
    await expect(page.getByRole('combobox', { name }), name).toHaveAttribute('aria-invalid', 'true');
  }
  await expect(page.getByLabel('Description, line 2')).toBeFocused();

  // F27: Ctrl+Delete removes the empty line.
  await page.keyboard.press('Control+Delete');
  await expect(page.getByLabel('Description, line 2')).toHaveCount(0);
  await expect(page.getByLabel('Description, line 1')).toHaveValue(LONG_DESCRIPTION);

  // F12: a sidebar link asks; Stay keeps everything.
  let dialogs = 0;
  page.on('dialog', async (d) => {
    dialogs++;
    await d.dismiss();
  });
  // A form is in no section (RN65), so open Sales first; the heading is a button, not a navigation, so nothing asks yet.
  await openSection(page, 'Sales');
  await page.getByRole('navigation').getByRole('link', { name: 'Customers', exact: true }).click();
  const leave = page.getByRole('alertdialog', { name: 'Leave without posting?' });
  await expect(leave).toBeVisible();
  await expect(leave.getByRole('button', { name: 'Stay' })).toBeFocused();
  await leave.getByRole('button', { name: 'Stay' }).click();
  await expect(leave).toBeHidden();
  await expect(page).toHaveURL(/\/views\/sales\.invoice$/);
  await expect(page.getByLabel('Description, line 1')).toHaveValue(LONG_DESCRIPTION);
  await expect(customer).toHaveValue('Põhja Puit OÜ');

  // F13: Back asks the same; Leave goes.
  await page.goBack();
  await expect(leave).toBeVisible();
  await leave.getByRole('button', { name: 'Leave' }).click();
  await expect(page).not.toHaveURL(/\/views\/sales\.invoice$/);
  expect(dialogs, 'F17: no browser alert or confirm').toBe(0);
});

test('F16: a form with only its defaults leaves without a question', async ({ page }) => {
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
  await openSection(page, 'Sales');
  await page.getByRole('navigation').getByRole('link', { name: 'Customers', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Customers' })).toBeVisible();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
});

test('F14: closing a dirty form is held by the browser beforeunload prompt', async ({ page }) => {
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Description, line 1').press('Tab');
  const dialog = page.waitForEvent('dialog');
  await page.close({ runBeforeUnload: true });
  const shown = await dialog;
  expect(shown.type()).toBe('beforeunload');
  await shown.dismiss();
});

test('F2: Sign out from the user menu shows Sign in at once', async ({ page }) => {
  await signIn(page);
  await page.getByRole('button', { name: /^User:/ }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();
  await expect(page).toHaveURL(/\/signin$/);
  await expect(page.getByRole('button', { name: /accountant@dev/ })).toBeVisible();
});
