import { expect, test, type Page, type Request } from '@playwright/test';

// docs/specs/shop-floor-planning-board.md (#154) against the mock API (npm run test:e2e):
// Shop floor terminal (/manufacturing/shop-floor) and Planning board (/manufacturing/planning-board).

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user: string, heading = 'Queue') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
}

async function openSection(page: Page, name: string) {
  const heading = page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

function executed(page: Page, name: string): unknown[] {
  const bodies: unknown[] = [];
  const re = new RegExp(`/commands/${name.replace(/\./g, '\\.')}$`);
  page.on('request', (request: Request) => {
    if (request.method() === 'POST' && re.test(new URL(request.url()).pathname)) bodies.push(request.postDataJSON());
  });
  return bodies;
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('SF1-SF6: Shop floor terminal navigates from Manufacturing and posts time, consumption, and output', async ({ page }) => {
  const times = executed(page, 'production.post-time');
  const consumptions = executed(page, 'production.post-consumption');
  const outputs = executed(page, 'production.post-output');

  await signIn(page, 'admin@dev');
  await openSection(page, 'Manufacturing');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Shop floor terminal' }).click();
  await expect(page).toHaveURL(/\/manufacturing\/shop-floor/);
  await expect(page.getByRole('heading', { level: 1, name: 'Shop floor terminal' })).toBeVisible();

  // Select MO-1 via search/scan box
  const search = page.getByRole('searchbox', { name: 'Scan or search order' });
  await search.fill('MO-1');
  await search.press('Enter');
  await expect(page.getByRole('heading', { level: 2, name: /MO-1 — TABLE/ })).toBeVisible();

  // Post time (+1 h on CNC)
  await page.getByRole('button', { name: /10 · CNC/ }).click();
  await page.getByRole('button', { name: '+1 h' }).click();
  await page.getByRole('button', { name: 'Post time' }).click();
  await expect.poll(() => times.length).toBe(1);
  expect(times[0]).toMatchObject({ orderNo: 'MO-1', lines: [{ operationNo: 10, hours: 1 }] });
  await expect(page.getByRole('status')).toContainText(/Posted MP-\d+/);

  // Post consumption
  await page.getByRole('tab', { name: 'Consumption' }).click();
  await page.getByRole('textbox', { name: 'Quantity' }).fill('2');
  await page.getByRole('button', { name: 'Post consumption' }).click();
  await expect.poll(() => consumptions.length).toBe(1);
  expect(consumptions[0]).toMatchObject({ orderNo: 'MO-1', lines: [{ quantity: 2 }] });

  // Post output
  await page.getByRole('tab', { name: 'Output' }).click();
  await page.getByRole('textbox', { name: 'Quantity' }).fill('1');
  await page.getByRole('textbox', { name: 'Lot' }).fill('SF-LOT-1');
  await page.getByRole('button', { name: 'Post output' }).click();
  await expect.poll(() => outputs.length).toBe(1);
  expect(outputs[0]).toMatchObject({ orderNo: 'MO-1', lines: [{ outputLineNo: 1, quantity: 1, lot: 'SF-LOT-1' }] });
});

test('PB1-PB6: Planning board displays work center lanes and reschedules MO-1 via production.change-order', async ({ page }) => {
  const changes = executed(page, 'production.change-order');

  await signIn(page, 'admin@dev');
  await openSection(page, 'Manufacturing');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Planning board' }).click();
  await expect(page).toHaveURL(/\/manufacturing\/planning-board/);
  await expect(page.getByRole('heading', { level: 1, name: 'Planning board' })).toBeVisible();

  // Work center lanes and MO-1 bar are visible
  await expect(page.locator('[data-lane="wc:CNC"]')).toBeVisible();
  await expect(page.locator('[data-lane="wc:ASSY"]')).toBeVisible();
  await page.locator('[data-lane="wc:CNC"]').getByRole('button', { name: /MO-1\b/ }).click();
  await expect(page.getByText('MO-1 · TABLE')).toBeVisible();

  // Shift +1 day and submit reschedule
  await page.getByRole('button', { name: '+1 day' }).click();
  await page.getByRole('button', { name: 'Reschedule' }).click();
  await expect.poll(() => changes.length).toBe(1);
  expect(changes[0]).toMatchObject({ orderNo: 'MO-1', startDate: '2026-11-03' });
  await expect(page.getByRole('status')).toContainText('Schedule updated for MO-1.');
});

test('SF9 & PB8: accountant@dev sees shop floor terminal and planning board read-only', async ({ page }) => {
  await signIn(page, 'accountant@dev');

  await page.goto('/manufacturing/shop-floor');
  await expect(page.getByRole('heading', { level: 1, name: 'Shop floor terminal' })).toBeVisible();
  await expect(page.getByText(/Read-only/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Post time' })).toHaveCount(0);

  await page.goto('/manufacturing/planning-board');
  await expect(page.getByRole('heading', { level: 1, name: 'Planning board' })).toBeVisible();
  await expect(page.getByText(/Read-only/)).toBeVisible();
  await page.locator('[data-lane="wc:CNC"]').getByRole('button', { name: /MO-1\b/ }).click();
  await expect(page.getByRole('button', { name: 'Reschedule' })).toHaveCount(0);
});

test('SF10 & PB9: Estonian locale renders shop floor terminal and planning board in Estonian', async ({ page }) => {
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
  await signIn(page, 'admin@dev', 'Töölaud');

  await page.goto('/manufacturing/shop-floor?order=MO-1');
  await expect(page.getByRole('heading', { level: 1, name: 'Tootmistsehhi terminal' })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'Tööaeg' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Konteeri tööaeg' })).toBeVisible();

  await page.goto('/manufacturing/planning-board');
  await expect(page.getByRole('heading', { level: 1, name: 'Planeerimistahvel' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Eelmine nädal' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'Tellimuse üksikasjad' })).toBeVisible();
});
