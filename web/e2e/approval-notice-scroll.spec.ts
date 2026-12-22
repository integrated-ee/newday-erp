import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';

// #812, second review of #871 (major 4): when a long invoice's posting is held for approval, the form scrolls its
// notice ("Waiting for approval") into view and focuses it. The notice is at the top of the form and the top bar is
// sticky, so without a scroll margin the notice stopped under the bar, hidden. A 12-line sales invoice on the mock API,
// held by a policy rule set the way a person sets it (policy.update), at a desktop width and at a phone width: the
// notice's top must be at or below the bar's bottom, and the notice must have the focus.

test.use({ timezoneId: 'Europe/Tallinn' });

const ADMIN = { Authorization: 'Bearer dev:admin@dev' };
const LINES = 12;

async function holdForApproval(page: Page, command: string) {
  const response = await page.request.post('/api/commands/policy.update', {
    headers: { ...ADMIN, 'X-Company-Id': 'demo', 'Content-Type': 'application/json' },
    data: { commandId: randomUUID(), rules: [{ code: 'hold', actorKind: 'person', command, level: 'approval-required' }] },
  });
  expect(response.ok(), `policy.update must be accepted: ${await response.text()}`).toBe(true);
}

async function signIn(page: Page) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Enters `count` lines, each with its codes picked from the lists (as e2e/approval-pending.spec.ts does). */
async function enterLines(page: Page, count: number) {
  for (let line = 1; line <= count; line++) {
    if (line > 1) await page.getByRole('button', { name: 'Add line' }).click();
    await page.getByLabel(`Description, line ${line}`).fill(`Consulting ${line}`);
    await page.getByLabel(`Quantity, line ${line}`).fill('1');
    await page.getByLabel(`Unit price, line ${line}`).fill('100');
    await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
    await page.getByRole('option', { name: /SERVICES/ }).click();
    await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
    await page.getByRole('option', { name: /STANDARD/ }).click();
  }
  await expect(page.getByLabel(`Description, line ${count}`)).toHaveValue(`Consulting ${count}`);
}

test.beforeEach(async ({ page }) => {
  await page.request.post('/api/__reset', { headers: ADMIN });
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

for (const [name, viewport] of [
  ['desktop', { width: 1280, height: 720 }],
  ['phone', { width: 390, height: 844 }],
] as const) {
  test(`#812 a 12-line invoice held for approval: the notice stops below the sticky top bar, focused (${name})`, async ({ page }) => {
    await page.setViewportSize(viewport);
    await holdForApproval(page, 'sales.post-invoice');
    await signIn(page);
    await page.goto('/views/sales.invoice');
    await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
    await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
    await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
    await enterLines(page, LINES);

    const post = page.getByRole('button', { name: 'Post sales invoice' });
    await post.scrollIntoViewIfNeeded();
    const notice = page.locator('.notice[data-approval-id]');
    await expect(notice, 'the notice is not there before posting').toHaveCount(0);
    const bar = page.locator('.topbar');
    const barTop = async () => (await notice.evaluate((el) => el.getBoundingClientRect().top)) - (await bar.evaluate((el) => el.getBoundingClientRect().bottom));
    const before = await page.evaluate(() => window.scrollY);
    expect(before, 'the form is long enough that posting happens far down the page').toBeGreaterThan(200);

    await post.click();

    await expect(notice).toContainText('Waiting for approval');
    await expect(notice).toBeFocused();
    expect(await page.evaluate(() => window.scrollY), 'the page scrolled up to the notice').toBeLessThan(before);
    expect(await barTop(), "the notice's top is at or below the bar's bottom").toBeGreaterThanOrEqual(0);
    const { top, bottom } = await notice.evaluate((el) => el.getBoundingClientRect());
    expect(top, 'the notice is on the screen').toBeLessThan(viewport.height);
    expect(bottom).toBeGreaterThan(0);
  });
}
