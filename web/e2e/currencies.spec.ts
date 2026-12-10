import { expect, test, type Locator, type Page } from '@playwright/test';

// Slice 2 currencies spec X64 (docs/specs/slice-2/currencies.md §6) against the mock API (npm run test:e2e):
// the sidebar lists Currencies and Schedules from their views; USD opens with its rates, History and the
// "Set exchange rate" action prefilled with the currency; the ECB schedule shows its last run Succeeded,
// its runs, and Pause (not Resume) while enabled.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

test.use({ timezoneId: 'Europe/Tallinn' });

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

test('X64: Currencies lists USD and GBP with ECB rates; USD opens with its rates, History and Set exchange rate', async ({ page }) => {
  await signIn(page);

  await openSection(page, 'Finance'); // RN60: currencies moved from Setup to Finance
  await page.getByRole('navigation', { name: /main/i }).getByRole('link', { name: 'Currencies' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Currencies' })).toBeVisible();
  await expect(page.getByRole('row', { name: /GBP/ })).toContainText('ECB');
  await expect(page.getByRole('row', { name: /USD/ })).toContainText('ECB');

  await page.getByRole('gridcell', { name: 'USD', exact: true }).click();
  await expect(page).toHaveURL(/\/records\/currency\/USD$/);
  await expect(page.getByRole('heading', { level: 1, name: 'USD' })).toBeVisible();
  await expect(page.getByText('Rates', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('row', { name: /ECB/ }).first()).toBeVisible();

  const tabs = page.getByRole('tablist', { name: 'Record sections' });
  await tabs.getByRole('tab', { name: 'History' }).click();
  await expect(page.getByRole('row', { name: /Set exchange rate|Import exchange rates/ }).first()).toBeVisible();

  await page.getByRole('button', { name: 'Set exchange rate', exact: true }).click();
  await expect(page.getByLabel('Currency', { exact: true })).toHaveValue('USD');
});

test('X64: Schedules lists the ECB import; it opens with its last run Succeeded, its runs and Pause', async ({ page }) => {
  await signIn(page);

  await openSection(page, 'Setup'); // RN60: schedules are under Setup
  await page.getByRole('navigation', { name: /main/i }).getByRole('link', { name: 'Schedules' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Schedules' })).toBeVisible();
  const row = page.getByRole('row', { name: /ECB exchange rates/ });
  await expect(row).toContainText('currency.import-rates');
  await expect(row).toContainText('Succeeded');

  await page.getByRole('gridcell', { name: 'ECB exchange rates', exact: true }).click();
  await expect(page).toHaveURL(/\/records\/schedule\/ecb-rates$/);
  await expect(page.getByRole('heading', { level: 1, name: 'ECB exchange rates' })).toBeVisible();
  await expect(page.getByText('0 17 * * 1-5').first()).toBeVisible();
  await expect(page.getByText('Europe/Berlin').first()).toBeVisible();

  await expect(page.getByRole('heading', { name: 'Runs' })).toBeVisible();
  await expect(page.getByRole('row', { name: /Succeeded/ }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Pause', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Resume', exact: true })).toHaveCount(0);
});
