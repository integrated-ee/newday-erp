import { expect, test, type Locator, type Page } from '@playwright/test';

// docs/specs/command-warnings.md "Mock e2e" (#324) on the mock API (npm run test:e2e): CW99–CW102 and the landing
// scenarios CW76–CW78, CW82. The mock's customer.create warns like the server: another mock customer with the same VAT
// number gives customer.duplicate-vat-number, with the same registration number customer.duplicate-registration-number,
// each with args number "cust-1" and customerId "cust-1"; the mock records a change's warnings in its history and
// returns them on a duplicate command id. cust-1 is Põhja Puit OÜ, registration 10293847, VAT EE100293847.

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

const notice = (page: Page) => page.getByRole('status').filter({ hasText: /^(Saved|Salvestatud)$/ });

/** The live region holding the warning list (class notice-warning inside role=status). */
const warnings = (page: Page): Locator => page.getByRole('status').filter({ has: page.locator('.notice-warning') });

const historyTab = (page: Page, name = 'History') => page.getByRole('tablist').getByRole('tab', { name });

async function createCustomer(page: Page, values: { name: string; vatNumber?: string; registrationNumber?: string }, et = false) {
  await page.goto('/commands/customer.create');
  await page.getByLabel(et ? 'Nimi' : 'Name', { exact: true }).fill(values.name);
  await page.getByRole('combobox', { name: et ? 'Konteerimisgrupp' : 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();
  if (values.registrationNumber) await page.getByLabel(et ? 'Registrikood' : 'Registration number', { exact: true }).fill(values.registrationNumber);
  if (values.vatNumber) await page.getByLabel(et ? 'KMKR number' : 'VAT number', { exact: true }).fill(values.vatNumber);
  await page.getByRole('button', { name: et ? 'Loo klient' : 'Create customer' }).click();
  await expect(page).toHaveURL(/\/records\/customer\/[^/]+$/);
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  // The init script runs on every navigation: start in English once, so a switch to Estonian survives page.goto.
  await page.addInitScript(() => {
    if (window.localStorage.getItem('newday.locale') === null) window.localStorage.setItem('newday.locale', 'en');
  });
});

test('CW99, CW76: a customer with cust-1’s VAT number lands with Saved and the warning under it; the heading has the focus', async ({ page }) => {
  // [SCENARIO] CW99 = CW76 in the mock
  const simulations: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && /\/simulate$/.test(new URL(r.url()).pathname)) simulations.push(r.url());
  });
  await signIn(page);

  await createCustomer(page, { name: 'Saare Kala OÜ', vatNumber: 'EE100293847' });

  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeVisible();
  await expect(notice(page)).toHaveText('Saved');
  const list = warnings(page);
  await expect(list).toContainText('Warnings');
  await expect(list).toContainText('Warning');
  await expect(list).toContainText('VAT number: Another customer (cust-1) already has this VAT number.');
  await expect(list).toContainText('Check that this is not the same customer.');
  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeFocused();
  expect(simulations, 'CW75: the customer form never simulates').toEqual([]);
});

test('CW100, CW77: in Estonian, a registration number cust-1 has lands with Salvestatud and the Estonian warning', async ({ page }) => {
  // [SCENARIO] CW100 (and CW77 for the VAT number below)
  await signIn(page);
  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();

  await createCustomer(page, { name: 'Saare Kala OÜ', registrationNumber: '10293847' }, true);

  await expect(notice(page)).toHaveText('Salvestatud');
  const list = warnings(page);
  await expect(list).toContainText('Hoiatused');
  await expect(list).toContainText('Hoiatus');
  await expect(list).toContainText('Registrikood: Selle registrikoodiga klient on juba olemas: cust-1.');
  await expect(list).toContainText('Kontrolli, et see pole sama klient.');
});

test('CW77: in Estonian, the VAT number warning', async ({ page }) => {
  // [SCENARIO] CW77
  await signIn(page);
  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();

  await createCustomer(page, { name: 'Saare Kala OÜ', vatNumber: 'EE100293847' }, true);

  await expect(notice(page)).toHaveText('Salvestatud');
  const list = warnings(page);
  await expect(list).toContainText('Hoiatused');
  await expect(list).toContainText('KMKR number: Selle KMKR numbriga klient on juba olemas: cust-1.');
  await expect(list).toContainText('Kontrolli, et see pole sama klient.');
});

test('CW78: reloading the record, or Back then Forward, shows neither the notice nor the warnings again', async ({ page }) => {
  // [SCENARIO] CW78
  await signIn(page);
  await createCustomer(page, { name: 'Saare Kala OÜ', vatNumber: 'EE100293847' });
  await expect(warnings(page)).toContainText('Another customer (cust-1) already has this VAT number.');
  const url = page.url();

  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeVisible();
  await expect(notice(page)).toHaveCount(0);
  await expect(page.getByText('Another customer (cust-1) already has this VAT number.')).toHaveCount(0);

  await page.goBack();
  await page.goForward();
  await expect(page).toHaveURL(url);
  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeVisible();
  await expect(notice(page)).toHaveCount(0);
  await expect(page.getByText('Another customer (cust-1) already has this VAT number.')).toHaveCount(0);
});

test('CW101: the new customer’s History shows the warning on the creating change', async ({ page }) => {
  // [SCENARIO] CW101
  await signIn(page);
  await createCustomer(page, { name: 'Saare Kala OÜ', vatNumber: 'EE100293847' });

  await historyTab(page).click();

  const created = page.getByRole('row', { name: /Create customer/ });
  await expect(created).toBeVisible();
  await expect(created).toContainText('Another customer (cust-1) already has this VAT number.');
  await expect(page.getByRole('columnheader', { name: 'Warnings' })).toBeVisible();
});

test('CW102, CW82: unused numbers save with Saved and no warnings', async ({ page }) => {
  // [SCENARIO] CW102 = CW82 in the mock
  await signIn(page);

  await createCustomer(page, { name: 'Saare Kala OÜ', vatNumber: 'EE100000999', registrationNumber: '10000999' });

  await expect(notice(page)).toHaveText('Saved');
  await expect(page.locator('.notice-warning')).toHaveCount(0);
  await expect(page.getByText('Warnings', { exact: true })).toHaveCount(0);
});
