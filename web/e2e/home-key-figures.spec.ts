import { expect, test, type Page } from '@playwright/test';

// docs/specs/home-key-figures.md §8, HK95–HK98 (#403), against the mock API (npm run test:e2e): the home page shows the
// key figures panel above the queue, in English and Estonian, in one column on a phone, and per company.

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, heading = 'Queue') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
});

test('HK95: the panel shows the key figures above the queue and links each card', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await signIn(page);

  const panel = page.getByRole('region', { name: 'Key figures' });
  await expect(panel).toBeVisible();
  await expect(panel.getByRole('article', { name: 'Money' })).toContainText('8,390.50 EUR');
  await expect(panel.getByRole('article', { name: 'Receivables' })).toContainText('670.08 EUR');
  await expect(panel.getByRole('article', { name: 'VAT' })).toContainText('130.08 EUR');

  // Above the queue's first item.
  const queueItem = page.getByRole('cell', { name: /Proposal: create customer/ });
  await expect(queueItem).toBeVisible();
  const panelBox = await panel.boundingBox();
  const queueBox = await queueItem.boundingBox();
  expect(panelBox && queueBox && panelBox.y + panelBox.height <= queueBox.y).toBeTruthy();

  await panel.getByRole('article', { name: 'Receivables' }).getByRole('link', { name: 'Receivables' }).click();
  await expect(page).toHaveURL(/\/reports\/aged\/receivables\?asOf=2026-12-03$/);
});

test('HK96: in Estonian', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'Töölaud');

  const panel = page.getByRole('region', { name: 'Põhinäitajad' });
  await expect(panel.getByRole('article', { name: 'Raha' })).toContainText('8 390,50 EUR');
  await expect(panel.getByRole('article', { name: 'Nõuded' })).toContainText('670,08 EUR');
});

test('HK97: on a phone the cards stack in one column without horizontal scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await signIn(page);

  const cards = page.getByRole('region', { name: 'Key figures' }).getByRole('article');
  await expect(cards).toHaveCount(7);
  const lefts = await cards.evaluateAll((elements) => elements.map((e) => Math.round(e.getBoundingClientRect().left)));
  expect(new Set(lefts).size).toBe(1);
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow).toBeLessThanOrEqual(0);
});

test('HK98: another company shows its own figures', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await signIn(page);
  await expect(page.getByRole('region', { name: 'Key figures' }).getByRole('article', { name: 'Money' })).toContainText('8,390.50 EUR');

  await page.getByRole('button', { name: /Company: Demo OÜ/ }).click();
  await page.getByRole('menuitemradio', { name: /Näidis Teenused OÜ/ }).click();

  const money = page.getByRole('region', { name: 'Key figures' }).getByRole('article', { name: 'Money' });
  await expect(money).toContainText('0.00 EUR');
  await expect(money).toContainText('No bank or cash accounts yet');
  await expect(money).not.toContainText('8,390.50');
});
