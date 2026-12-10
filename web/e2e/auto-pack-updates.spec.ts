import { expect, test, type Page } from '@playwright/test';

// docs/specs/auto-pack-updates.md AP68 (#505) against the mock API (npm run test:e2e): the demo company's EE pack was
// updated automatically from 11 to 17 and two changes wait for confirmation. The admin follows the home item to the
// System modules page, previews and applies the held steps, then marks the notice read; the notice and the home item go.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user: string) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

const work = (page: Page) => page.getByRole('region', { name: 'Key figures' }).getByRole('article', { name: 'Waiting for you' });

const eeRow = (page: Page) => page.getByRole('table', { name: 'Country packs' }).getByRole('row').filter({ has: page.getByRole('cell', { name: 'EE', exact: true }) });

const notice = (page: Page) => page.getByRole('status').filter({ hasText: 'Pack EE was updated automatically' });

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('AP68: home → Country pack updates → Update pack → Apply → Mark as read', async ({ page }) => {
  await signIn(page, 'admin@dev');

  await work(page).getByRole('link', { name: /Country pack updates\s*1/ }).click();
  await expect(page).toHaveURL(/\/setup\/system$/);
  await expect(eeRow(page)).toContainText('Needs confirmation');
  await expect(notice(page)).toContainText('from version 11 to 17');
  await expect(notice(page)).toContainText('2 changes to existing data need your confirmation.');

  await eeRow(page).getByRole('button', { name: 'Update pack' }).click();
  const preview = page.getByRole('region', { name: 'Update preview' });
  await expect(preview).toBeVisible();
  await expect(preview).toContainText('Country pack applied × 1');
  // The applied event and the two held steps only.
  await expect(preview.getByRole('listitem')).toHaveCount(3);

  await preview.getByRole('button', { name: 'Apply' }).click();
  await expect(page.getByText('Pack EE is now at version 17.')).toBeVisible();
  await expect(eeRow(page)).toContainText('Up to date');
  await expect(notice(page)).toBeVisible(); // Unread until marked.

  await notice(page).getByRole('button', { name: 'Mark as read' }).click();
  await expect(notice(page)).toHaveCount(0);

  await page.goto('/');
  await expect(work(page)).toBeVisible();
  await expect(work(page).getByRole('link', { name: /Country pack updates/ })).toHaveCount(0);
});

test('AP68: the accountant sees the status but no home item and no buttons', async ({ page }) => {
  await signIn(page, 'accountant@dev');
  await expect(page.getByRole('region', { name: 'Key figures' })).toBeVisible();
  await expect(page.getByRole('link', { name: /Country pack updates/ })).toHaveCount(0);

  await page.goto('/setup/system');
  await expect(eeRow(page)).toContainText('Needs confirmation');
  await expect(page.getByRole('button', { name: 'Update pack' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Mark as read' })).toHaveCount(0);
});
