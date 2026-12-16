import { randomUUID } from 'node:crypto';
import { expect, test, type Locator, type Page } from '@playwright/test';

// docs/specs/ui-polish.md against the mock API (npm run test:e2e): what a person sees of #246 (credit memos), #249
// (setup), #250 (landing on the record, tab titles, the way back, a sticky sidebar, phone width). The party-scoped
// payment picker (#267) runs on the real stack (e2e-real/ui-polish.spec.ts): the mock has no payments.
// Layout assertions keep a margin where fonts matter (CI's Linux fonts differ); "no horizontal scroll" is exact.

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Posts an invoice to cust-1 through REST: `lines` lines of 1 × 100.00 (3 × 100.00 for one line) at 24% VAT. */
async function seedInvoice(page: Page, lines = 1) {
  const body = Array.from({ length: lines }, (_, i) =>
    `{"description":"Consulting ${i + 1}","quantity":${lines === 1 ? 3 : 1},"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}`,
  ).join(',');
  const response = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"cust-1","postingDate":"2026-11-05","currency":"EUR","lines":[${body}]}`,
  });
  expect(response.ok(), 'seeding an invoice must succeed').toBe(true);
}

async function seedCreditMemo(page: Page, invoiceNo: string) {
  const response = await page.request.post('/api/commands/sales.post-credit-memo', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","invoiceNo":"${invoiceNo}","postingDate":"2026-11-06"}`,
  });
  expect(response.ok(), `crediting ${invoiceNo} must succeed`).toBe(true);
}

async function pickLineCodes(page: Page, line = 1) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main' });
const notice = (page: Page) => page.getByRole('status').filter({ hasText: /^(Posted|Saved|Kinnitatud|Salvestatud)\b/ });

/**
 * Opens a sidebar section unless it is open (spec reports-and-navigation-ui RN65): its heading is a button with
 * aria-expanded, and a closed section does not show its links. `within` is the navigation (the phone menu's, say).
 */
async function openSection(page: Page, name: string, within?: Locator) {
  const heading = (within ?? sidebar(page)).getByRole('button', { name, exact: true });
  if ((await heading.getAttribute('aria-expanded')) !== 'true') await heading.click();
  await expect(heading).toHaveAttribute('aria-expanded', 'true');
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

// ---- #250: landing on the record, titles, the way back -------------------------------------------------------------

test('U50, U53, U54: posting an invoice lands on SI-1 with "Posted SI-1", its tab title, breadcrumb and highlighted list', async ({ page }) => {
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await pickLineCodes(page);
  await expect(page.getByText('Balanced')).toBeVisible();

  await page.getByRole('button', { name: 'Post sales invoice' }).click();

  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(notice(page)).toHaveText('Posted SI-1');
  const heading = page.getByRole('heading', { level: 1, name: 'SI-1', exact: true });
  await expect(heading).toBeVisible();
  await expect(heading).toBeFocused();
  await expect(page.getByText('sales.invoice-posted')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Start a new one' })).toHaveCount(0);
  await expect(page).toHaveTitle('SI-1 · Sales invoice · New Day');

  const breadcrumb = page.getByRole('navigation', { name: 'Breadcrumb' });
  await expect(breadcrumb).toContainText('Sales invoices');
  await expect(breadcrumb).toContainText('SI-1');
  await expect(sidebar(page).getByRole('link', { name: 'Sales invoices' })).toHaveAttribute('aria-current', 'page');
  await expect(sidebar(page).getByRole('link', { name: 'Customers' })).not.toHaveAttribute('aria-current', 'page');

  await breadcrumb.getByRole('link', { name: 'Sales invoices' }).click();
  await expect(page).toHaveURL(/\/views\/sales\.invoice-list$/);
  // Wait for the list itself (the record's cells, e.g. "SI-1 Teenused", can still be on screen right after the URL
  // changes), then its exact SI-1 cell.
  await expect(page.getByRole('heading', { level: 1, name: 'Sales invoices', exact: true })).toBeVisible();
  await expect(page.getByRole('gridcell', { name: 'SI-1', exact: true })).toBeVisible();
  await expect(page).toHaveTitle('Sales invoices · New Day');
});

test('U51: creating a customer lands on the customer with "Saved"', async ({ page }) => {
  await signIn(page);
  await page.goto('/commands/customer.create');
  await page.getByLabel('Name', { exact: true }).fill('Saare Kala OÜ');
  await page.getByRole('combobox', { name: 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();

  await page.getByRole('button', { name: 'Create customer' }).click();

  await expect(page).toHaveURL(/\/records\/customer\/[^/]+$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Saare Kala OÜ' })).toBeVisible();
  await expect(notice(page)).toHaveText('Saved');
  await expect(page).toHaveTitle('Saare Kala OÜ · Customer · New Day');
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Customers' })).toBeVisible();
});

test('U53: home, lists and forms have their own tab titles, in the UI language', async ({ page }) => {
  await signIn(page);
  await expect(page).toHaveTitle('Queue · New Day');

  await openSection(page, 'Sales'); // RN65: at home every section is closed
  await sidebar(page).getByRole('link', { name: 'Customers' }).click();
  await expect(page).toHaveTitle('Customers · New Day');

  await page.goto('/views/sales.invoice');
  await expect(page).toHaveTitle('New sales invoice · New Day');

  await page.goto('/views/sales.invoice-list');
  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();
  await expect(page).toHaveTitle('Müügiarved · New Day');
});

test('U55: a record that does not exist links back to its list', async ({ page }) => {
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-999');

  await expect(page.getByText('This record does not exist.')).toBeVisible();
  await page.getByRole('link', { name: 'Back to Sales invoices' }).click();

  await expect(page).toHaveURL(/\/views\/sales\.invoice-list$/);
});

test('U56: on a long invoice the sidebar stays in view after scrolling to the bottom', async ({ page }) => {
  await seedInvoice(page, 20);
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByText('Consulting 20').first()).toBeVisible();

  const scrolled = await page.evaluate(() => {
    const main = document.querySelector('main');
    window.scrollTo(0, document.documentElement.scrollHeight);
    main?.scrollTo(0, main.scrollHeight);
    return window.scrollY + (main?.scrollTop ?? 0);
  });
  expect(scrolled, 'the record must be long enough to scroll').toBeGreaterThan(300);

  const viewport = page.viewportSize()!;
  for (const name of ['Customers', 'Sales invoices']) {
    const box = await sidebar(page).getByRole('link', { name }).boundingBox();
    expect(box, `${name} must be laid out`).not.toBeNull();
    expect(box!.y, `${name} must not have scrolled away`).toBeGreaterThanOrEqual(0);
    expect(box!.y + box!.height).toBeLessThanOrEqual(viewport.height);
  }
});

// ---- #250 item 5: phone width ----------------------------------------------------------------------------------------

test.describe('U57: phone width (390 × 844)', () => {
  test.use({ viewport: { width: 390, height: 844 } });

  async function noHorizontalScroll(page: Page, what: string) {
    const { scrollWidth, innerWidth } = await page.evaluate(() => ({ scrollWidth: document.documentElement.scrollWidth, innerWidth: window.innerWidth }));
    expect(scrollWidth, `${what}: the page must not scroll sideways`).toBeLessThanOrEqual(innerWidth);
  }

  async function inside(locator: Locator, what: string) {
    const box = await locator.boundingBox();
    expect(box, `${what} must be laid out`).not.toBeNull();
    expect(box!.x, `${what} starts inside the screen`).toBeGreaterThanOrEqual(0);
    expect(box!.x + box!.width, `${what} ends inside the screen`).toBeLessThanOrEqual(390);
  }

  test('no sideways scroll on home, a list and a record; the top bar fits', async ({ page }) => {
    await seedInvoice(page);
    await signIn(page);
    await noHorizontalScroll(page, 'home');
    await inside(page.getByRole('button', { name: /^User: / }), 'the user menu');
    await inside(page.getByRole('button', { name: /^Company: / }), 'the company menu');

    const palette = page.getByRole('button', { name: /Search or run a command/ });
    await inside(palette, 'the palette button');
    const icon = await palette.locator('svg').first().boundingBox();
    expect(icon?.width ?? 0, 'the palette button shows its icon, not an empty square').toBeGreaterThan(8);

    await page.goto('/views/sales.invoice-list');
    await expect(page.getByRole('gridcell', { name: 'SI-1', exact: true })).toBeVisible();
    await noHorizontalScroll(page, 'the invoice list');

    await page.goto('/records/sales-invoice/SI-1');
    await expect(page.getByRole('heading', { level: 1, name: 'SI-1', exact: true })).toBeVisible();
    await noHorizontalScroll(page, 'the invoice record');
  });

  test('a Menu button opens the navigation; picking a link or Escape closes it', async ({ page }) => {
    await signIn(page);
    const customers = page.getByRole('link', { name: 'Customers' });
    await expect(customers).toBeHidden();

    const menu = page.getByRole('button', { name: 'Menu' });
    await expect(menu).toBeVisible();
    await menu.click();
    // RN70: the menu has the same sections; Sales is closed at home, so open it there.
    await openSection(page, 'Sales', page.getByRole('dialog').getByRole('navigation', { name: 'Main' }));
    await expect(customers).toBeVisible();
    await expect(page.getByRole('link', { name: 'Sales invoices' })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(customers).toBeHidden();

    await menu.click();
    // RN67, RN70: the menu remembers that Sales was opened.
    await expect(page.getByRole('dialog').getByRole('button', { name: 'Sales', exact: true })).toHaveAttribute('aria-expanded', 'true');
    await customers.click();
    await expect(page).toHaveURL(/\/views\/customer\.list$/);
    await expect(page.getByRole('link', { name: 'Sales invoices' })).toBeHidden();
    await noHorizontalScroll(page, 'the customer list');
  });

  test('Estonian: Menüü', async ({ page }) => {
    await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
    await page.goto('/');
    await page.getByRole('button', { name: /admin@dev/ }).click();
    await expect(page.getByRole('button', { name: 'Menüü' })).toBeVisible();
  });
});

test('U57: at desktop width there is no Menu button and the sidebar shows', async ({ page }) => {
  await signIn(page);

  await expect(page.getByRole('button', { name: 'Menu' })).toBeHidden();
  await expect(sidebar(page).getByRole('button', { name: 'Sales', exact: true })).toBeVisible();
  await openSection(page, 'Sales');
  await expect(sidebar(page).getByRole('link', { name: 'Customers' })).toBeVisible();
});

// ---- #246: credit memos ---------------------------------------------------------------------------------------------

test('U10: Sales credit memos is in the sidebar and the palette and lists the credit memos', async ({ page }) => {
  await seedInvoice(page);
  await seedCreditMemo(page, 'SI-1');
  await signIn(page);

  await openSection(page, 'Sales'); // RN60: the credit memo list is in the Sales section
  await sidebar(page).getByRole('link', { name: 'Sales credit memos' }).click();
  await expect(page).toHaveURL(/\/views\/sales\.credit-memo-list$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sales credit memos' })).toBeVisible();
  const row = page.getByRole('row').filter({ has: page.getByRole('gridcell', { name: 'SC-1', exact: true }) });
  await expect(row.getByRole('gridcell', { name: 'SI-1', exact: true })).toBeVisible();
  await expect(row).toContainText('Põhja Puit OÜ');

  await page.keyboard.press('Control+k');
  await page.keyboard.type('credit');
  await expect(page.getByRole('dialog', { name: 'Command palette' }).getByRole('option', { name: /Sales credit memos/ })).toBeVisible();
});

test('U11, U13, U16: the picker offers only invoices that can be credited; a reason posts and shows; the memo is Posted', async ({ page }) => {
  await seedInvoice(page);
  await seedInvoice(page);
  await seedCreditMemo(page, 'SI-1');
  await signIn(page);
  await page.goto('/views/sales.credit-memo');

  await page.getByRole('combobox', { name: 'Invoice no.' }).fill('SI');
  const si2 = page.getByRole('option', { name: /\bSI-2\b/ });
  await expect(si2).toBeVisible();
  await expect(si2).toContainText('2026-11-05');
  await expect(si2).toContainText('372.00');
  await expect(page.getByRole('option', { name: /SI-1\b/ })).toHaveCount(0);
  await si2.click();

  await page.getByLabel('Posting date').fill('6.11.2026');
  await page.getByLabel('Reason').fill('Wrong unit price');
  await page.getByRole('button', { name: 'Post credit memo' }).click();

  await expect(page).toHaveURL(/\/records\/sales-credit-memo\/SC-2$/);
  await expect(notice(page)).toHaveText('Posted SC-2');
  await expect(page.getByText('Wrong unit price')).toBeVisible();
  await expect(page.getByText('Posted', { exact: true }).first()).toBeVisible();
  await expect(page).toHaveTitle('SC-2 · Credit memo · New Day');
});

test('U15: the credited invoice links to its credit memo', async ({ page }) => {
  await seedInvoice(page);
  await seedCreditMemo(page, 'SI-1');
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');

  // The Credit memo field's link, not the SC-1 row of the related credit memo list (rows are links, list-usability LU64).
  await page.getByRole('tabpanel', { name: 'Details' }).locator('a:not(table a)').filter({ hasText: /^SC-1$/ }).click();

  await expect(page).toHaveURL(/\/records\/sales-credit-memo\/SC-1$/);
  await expect(page.getByRole('heading', { level: 1, name: 'SC-1', exact: true })).toBeVisible();
});

// ---- #249: setup ------------------------------------------------------------------------------------------------------

test('U48: the admin sees the Setup lists; the accountant sees Setup with System and modules only', async ({ page }) => {
  await signIn(page, 'admin@dev');
  const nav = sidebar(page);
  await expect(nav.getByRole('button', { name: 'Setup', exact: true })).toBeVisible();
  await openSection(page, 'Setup');
  for (const name of ['Customer posting groups', 'Vendor posting groups', 'Product posting groups', 'General posting setup', 'Tax categories', 'Accounting periods', 'Number series']) {
    await expect(nav.getByRole('link', { name }), `${name} must be under Setup`).toBeVisible();
  }

  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();
  // The main navigation's own name is translated too (shell.mainNav "Põhimenüü").
  const navEt = page.getByRole('navigation', { name: 'Põhimenüü' });
  // The open section stays open when the language changes (state is kept by section id, RN67).
  await expect(navEt.getByRole('button', { name: 'Seadistus', exact: true })).toHaveAttribute('aria-expanded', 'true');
  await expect(navEt.getByRole('link', { name: 'Hankija konteerimisgrupid' })).toBeVisible();
  await page.getByRole('group', { name: 'Keel' }).getByRole('button', { name: 'EN' }).click();

  await page.goto('/signout');
  await signIn(page, 'accountant@dev');
  await openSection(page, 'Sales');
  await expect(sidebar(page).getByRole('link', { name: 'Customers' })).toBeVisible();
  // Amended by spec system-modules (#408, SM35/SM44): every member sees System and modules, so the accountant has a
  // Setup section holding exactly that page and none of the setup.admin lists.
  await openSection(page, 'Setup');
  const setupList = sidebar(page).locator(`[id="${await sidebar(page).getByRole('button', { name: 'Setup', exact: true }).getAttribute('aria-controls')}"]`);
  await expect(setupList.getByRole('link')).toHaveText(['System and modules']);
  for (const name of ['Customer posting groups', 'Vendor posting groups', 'Product posting groups', 'General posting setup', 'Tax categories', 'Accounting periods', 'Number series', 'Schedules']) {
    await expect(sidebar(page).getByRole('link', { name }), `${name} needs setup.admin`).toHaveCount(0);
  }
});

test('U42, U47: the general posting setup explains where revenue goes; Edit opens prefilled with pickers', async ({ page }) => {
  await signIn(page, 'admin@dev');
  await openSection(page, 'Setup');
  await sidebar(page).getByRole('link', { name: 'General posting setup' }).click();
  await expect(page).toHaveTitle('General posting setup · New Day');

  const row = page.getByRole('row').filter({ hasText: 'DOMESTIC' }).filter({ hasText: 'SERVICES' });
  await expect(row).toContainText('3000');
  await row.getByRole('gridcell').first().click();

  await expect(page).toHaveURL(/\/records\/general-posting-setup\/DOMESTIC(%3A|:)SERVICES$/);
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'General posting setup' })).toBeVisible();
  await page.getByRole('button', { name: 'Edit' }).click();

  await expect(page.getByRole('combobox', { name: 'Business posting group' })).toHaveValue(/DOMESTIC/);
  await expect(page.getByRole('combobox', { name: 'Product posting group' })).toHaveValue(/SERVICES/);
  await expect(page.getByRole('combobox', { name: 'Sales account' })).toHaveValue(/^3000/);
});

test('U46: number series show the next number', async ({ page }) => {
  await seedInvoice(page);
  await seedInvoice(page);
  await signIn(page, 'admin@dev');
  await openSection(page, 'Setup');
  await sidebar(page).getByRole('link', { name: 'Number series' }).click();

  const si = page.getByRole('row').filter({ has: page.getByRole('gridcell', { name: 'SI-', exact: true }) });
  await expect(si).toContainText('SI-2');
  await expect(si).toContainText('SI-3');
});
