import { expect, test, type Page } from '@playwright/test';

// docs/specs/system-modules.md SM44 (#408) against the mock API (npm run test:e2e): Setup → System and modules. The mock
// answers GET /system/modules for the demo company with the EE pack at 11 (latest 17), updated automatically and needing
// confirmation (auto-pack-updates AP68, #505); countrypack.apply (setup.admin) moves it to 17. The admin previews and applies the update; the accountant (no setup.admin) sees the page without it.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user: string) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Opens a sidebar section unless it is open (spec reports-and-navigation-ui RN65). */
async function openSection(page: Page, name: string) {
  const heading = page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

async function openSystemModules(page: Page) {
  await openSection(page, 'Setup');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'System and modules' }).click();
  await expect(page).toHaveURL(/\/setup\/system$/);
  await expect(page.getByRole('heading', { level: 1, name: 'System and modules' })).toBeVisible();
}

const eeRow = (page: Page) => page.getByRole('table', { name: 'Country packs' }).getByRole('row').filter({ has: page.getByRole('cell', { name: 'EE', exact: true }) });

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('SM44: the admin previews and applies the EE pack update from Setup → System and modules', async ({ page }) => {
  await signIn(page, 'admin@dev');
  await openSystemModules(page);

  await expect(page.getByRole('table', { name: 'Installed modules' })).toContainText('Localization EE');
  await expect(page.getByRole('table', { name: 'Extension points' })).toContainText('KMD');
  await expect(eeRow(page)).toContainText('Needs confirmation');

  await eeRow(page).getByRole('button', { name: 'Update pack' }).click();
  const preview = page.getByRole('region', { name: 'Update preview' });
  await expect(preview).toBeVisible();
  await expect(preview).toContainText('Country pack applied × 1');

  await preview.getByRole('button', { name: 'Apply' }).click();
  await expect(page.getByText('Pack EE is now at version 17.')).toBeVisible();
  await expect(preview).toBeHidden();
  await expect(eeRow(page)).toContainText('Up to date');
  await expect(eeRow(page).getByRole('button')).toHaveCount(0);
});

test('SM44: the accountant opens the page and is not offered the update', async ({ page }) => {
  await signIn(page, 'accountant@dev');
  await openSystemModules(page);

  await expect(page.getByRole('table', { name: 'Installed modules' })).toContainText('Localization EE');
  await expect(eeRow(page)).toContainText('Needs confirmation');
  await expect(page.getByRole('button', { name: 'Update pack' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Apply pack' })).toHaveCount(0);
});
