import { expect, test, type Page } from '@playwright/test';

// Against the mock API (npm run test:e2e), docs/specs/sales-invoice-drafts.md (#350) end to end: save an unfinished invoice
// (DR70), find it in Invoice drafts, open it (DR72), change it (DR74), post it (DR75), and discard another (DR20). Then the
// two ways to lose input: leaving without saving, and a server that does not answer.

test.use({ timezoneId: 'Europe/Tallinn' });

const NOW = new Date('2026-11-10T10:00:00Z');
const TODAY = '2026-11-10';

async function signIn(page: Page) {
  await page.goto('/');
  await page.getByRole('button', { name: /accountant@dev/ }).click();
  await expect(page.locator('h1.page-title')).toBeVisible();
}

async function newInvoice(page: Page, description: string) {
  await page.goto('/views/sales.invoice');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
  const customer = page.getByRole('combobox', { name: 'Customer' });
  await expect(customer).toBeFocused();
  await page.keyboard.type('põhja');
  await page.keyboard.press('Tab');
  await expect(customer).toHaveValue('Põhja Puit OÜ');
  await page.getByLabel('Description, line 1').fill(description);
  await page.getByLabel('Unit price, line 1').fill('100');
  await page.keyboard.press('Tab');
}

async function openSection(page: Page, name: string) {
  const heading = page.getByRole('navigation', { name: 'Main' }).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

const saveDraft = (page: Page) => page.getByRole('button', { name: 'Save draft' });

async function saved(page: Page) {
  await expect(page).toHaveURL(/\/records\/sales-invoice-draft\/[0-9a-f-]{36}$/);
  await expect(page.getByText('Saved', { exact: true })).toBeVisible();
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
}

test.beforeEach(async ({ page }) => {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
  await page.clock.setFixedTime(NOW);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
  await signIn(page);
});

test('save, find in the list, open, change, post', async ({ page }) => {
  await newInvoice(page, 'Consulting');
  await saveDraft(page).click();
  await saved(page);

  await page.goto('/views/sales.invoice-draft-list');
  await expect(page.getByRole('heading', { level: 1, name: 'Invoice drafts' })).toBeVisible();
  await page.getByRole('link', { name: 'Põhja Puit OÜ' }).click();
  await page.getByRole('link', { name: 'Open in the invoice form' }).or(page.getByRole('button', { name: 'Open in the invoice form' })).click();

  await expect(page.getByLabel('Description, line 1')).toHaveValue('Consulting');
  await expect(page.getByLabel('Posting date', { exact: true })).toHaveValue(TODAY);
  await expect(page.getByLabel('Quantity, line 1')).toHaveValue('');
  await expect(saveDraft(page)).toBeDisabled();

  await page.getByLabel('Quantity, line 1').fill('3');
  await page.keyboard.press('Tab');
  await saveDraft(page).click();
  await saved(page);

  // Finished and posted: the invoice, and no draft left in the list.
  await page.getByRole('link', { name: 'Open in the invoice form' }).or(page.getByRole('button', { name: 'Open in the invoice form' })).click();
  await expect(page.getByLabel('Quantity, line 1')).toHaveValue(/^3(\.0+)?$/);
  const group = page.getByRole('combobox', { name: 'Product posting group, line 1' });
  await group.fill('SERVICES');
  await page.keyboard.press('Tab');
  const category = page.getByRole('combobox', { name: 'Tax category, line 1' });
  await category.fill('STANDARD');
  await page.keyboard.press('Tab');
  await page.keyboard.press('Control+Enter');
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);

  await page.goto('/views/sales.invoice-draft-list');
  await expect(page.getByRole('heading', { level: 1, name: 'Invoice drafts' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Põhja Puit OÜ' })).toHaveCount(0);
});

test('discard: the draft leaves the list and offers no action any more', async ({ page }) => {
  await newInvoice(page, 'Consulting');
  await saveDraft(page).click();
  await saved(page);
  const record = page.url();

  await page.getByRole('link', { name: 'Discard draft' }).or(page.getByRole('button', { name: 'Discard draft' })).click();
  await page.getByRole('button', { name: 'Discard invoice draft' }).click();
  await expect(page).toHaveURL(record);
  await expect(page.getByText('Discarded', { exact: true }).first()).toBeVisible();
  await expect(page.getByText('Open in the invoice form')).toHaveCount(0);

  await page.goto('/views/sales.invoice-draft-list');
  await expect(page.getByRole('heading', { level: 1, name: 'Invoice drafts' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Põhja Puit OÜ' })).toHaveCount(0);
});

test('leaving with unsaved input asks, and Stay keeps it so it can be saved', async ({ page }) => {
  await newInvoice(page, 'Consulting');
  await openSection(page, 'Sales');
  await page.getByRole('navigation').getByRole('link', { name: 'Customers', exact: true }).click();
  const leave = page.getByRole('alertdialog', { name: 'Leave without posting?' });
  await expect(leave).toBeVisible();
  await leave.getByRole('button', { name: 'Stay' }).click();
  await expect(page.getByLabel('Description, line 1')).toHaveValue('Consulting');

  await saveDraft(page).click();
  await saved(page);
});

test('no answer from the server keeps the input, and the next try makes one draft', async ({ page }) => {
  await newInvoice(page, 'Consulting');
  // The server commits the first save, but its answer is lost on the way back.
  let lost = 0;
  await page.route('**/api/commands/sales.save-invoice-draft', async (route) => {
    if (lost++ > 0) return route.fallback();
    await route.fetch();
    await route.abort('connectionreset');
  });

  await saveDraft(page).click();
  await expect(page.getByRole('alert').first()).toBeVisible();
  await expect(page).toHaveURL(/\/views\/sales\.invoice$/);
  await expect(page.getByLabel('Description, line 1')).toHaveValue('Consulting');

  await saveDraft(page).click();
  await saved(page);
  await page.goto('/views/sales.invoice-draft-list');
  await expect(page.getByRole('link', { name: 'Põhja Puit OÜ' })).toHaveCount(1);
});
