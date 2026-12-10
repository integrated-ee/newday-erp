import { randomUUID } from 'node:crypto';
import { expect, test, type Locator, type Page } from '@playwright/test';

// Slice 1 UI scenarios against the mock API (npm run test:e2e), docs/specs/slice-1.md §8:
//   U3 a customer record: fields, related invoices and the History tab (C2);
//   U4 the designed invoice layout: base currency, totals and journal lines in the simulation, Post, open the record;
//   U5 any amount on a posted invoice opens the explain panel (E1 balance, E2 the VAT line);
//   U6 the "Credit" action: a prefilled credit memo with its simulation before typing (V4).
// Plus the #120 rough edges a person sees: the posting group picker and dates in Estonian.
// Times are asserted in Europe/Tallinn: the mock clock commits the first command at 09:00Z = 11:00 there.
// The mock serves the real customer and sales contracts (#207): an invoice's id is its number
// (/records/sales-invoice/SI-1), each line takes a product posting group and a tax category, and the
// customer change command is "Change customer".

test.use({ timezoneId: 'Europe/Tallinn' });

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

/** Posts SI-1 (3 x 100.00 at VAT 24% = 372.00) through the REST route, as another session would. */
async function seedInvoice(page: Page, customerId = 'cust-1') {
  const response = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"${customerId}","postingDate":"2026-11-05","currency":"EUR","lines":[{"description":"Consulting","quantity":3,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(response.ok(), 'seeding SI-1 must succeed').toBe(true);
}

/** Picks the line's product posting group SERVICES and tax category STANDARD from their lookups. */
async function pickLineCodes(page: Page, line = 1) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

/** A link, or a link-styled button, with this name. */
const linkOrButton = (scope: Page | Locator, name: string | RegExp) =>
  scope.getByRole('link', { name, exact: typeof name === 'string' }).or(scope.getByRole('button', { name, exact: typeof name === 'string' }));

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

test('U3: a customer record shows its fields, related invoices and History; an edit appears in History', async ({ page }) => {
  await seedInvoice(page, 'cust-2');
  await signIn(page);

  await openSection(page, 'Sales');
  await page.getByRole('link', { name: 'Customers' }).click();
  await page.getByRole('gridcell', { name: 'Aknad ja Uksed AS' }).click();
  await expect(page).toHaveURL(/\/records\/customer\/cust-2$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Aknad ja Uksed AS' })).toBeVisible();
  await expect(page.getByText('Customer', { exact: true }).first()).toBeVisible();
  await expect(page.getByText('Payment terms (days)').first()).toBeVisible();
  await expect(page.getByRole('button', { name: /^Explain Balance: 372\.00/ })).toBeVisible();

  // Related invoices.
  await expect(page.getByRole('heading', { name: 'Sales invoices' })).toBeVisible();
  await expect(page.getByRole('row', { name: /SI-1/ })).toBeVisible();

  // History (C2): the agent's change, for whom, and why.
  const tabs = page.getByRole('tablist', { name: 'Record sections' });
  await expect(tabs.getByRole('tab', { name: 'Details' })).toHaveAttribute('aria-selected', 'true');
  await tabs.getByRole('tab', { name: 'History' }).click();
  const agentChange = page.getByRole('row', { name: /Payment terms \(days\): 14 → 21/ });
  await expect(agentChange).toBeVisible();
  await expect(agentChange).toContainText('Agent · Intake');
  await expect(agentChange).toContainText('for Accountant (dev)');
  await expect(agentChange).toContainText('The signed contract says 21 days.');
  await expect(agentChange).toContainText('Change customer');

  // Edit: the update form opens prefilled from the record; saving adds a change by admin@dev.
  await page.getByRole('button', { name: 'Edit' }).click();
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Aknad ja Uksed AS');
  await page.getByLabel('Payment terms (days)').fill('30');
  await page.getByRole('button', { name: 'Change customer' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible(); // ui-polish U51: lands on the record

  await page.goto('/records/customer/cust-2');
  await page.getByRole('tablist', { name: 'Record sections' }).getByRole('tab', { name: 'History' }).click();
  const ownChange = page.getByRole('row', { name: /Payment terms \(days\): 21 → 30/ });
  await expect(ownChange).toBeVisible();
  await expect(ownChange).toContainText('Admin (dev)');
  await expect(ownChange).toContainText('Change customer');
  await expect(ownChange).not.toContainText('Agent');
});

test('U4: new sales invoice starts in EUR, simulates totals and journal lines, posts, and opens the record', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new sales invoice');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();

  // The company's base currency is already there.
  await expect(page.getByLabel('Currency', { exact: true })).toHaveValue('EUR');

  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await pickLineCodes(page);

  // A quantity reads as typed.
  await expect(page.getByLabel('Quantity, line 1')).toHaveValue('3');

  const preview = page.getByRole('complementary', { name: /Simulation/ });
  await expect(preview.getByRole('heading', { name: 'Simulation', exact: true })).toBeVisible();
  await expect(preview.getByText('Simulate', { exact: true })).toHaveCount(0);
  await expect(preview.getByText('Totals', { exact: true })).toBeVisible();
  await expect(preview.getByText('Total (EUR)', { exact: true })).toBeVisible();
  await expect(preview.getByText('372.00').first()).toBeVisible();
  const journal = preview.getByRole('table').filter({ hasText: '2410' });
  await expect(journal).toContainText('1200');
  await expect(journal).toContainText('3000');
  await expect(journal).toContainText('72.00');

  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  // ui-polish U50: posting lands on the posted invoice (no result page and no "Open Sales invoice SI-1" link).
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(page.getByRole('status').filter({ hasText: 'Posted SI-1' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
  await expect(page.getByText('Posted', { exact: true }).first()).toBeVisible();
  const lines = page.getByRole('table', { name: 'Invoice lines' });
  await expect(lines.getByRole('cell', { name: '3', exact: true })).toBeVisible();
  await expect(lines).not.toContainText('3.000');
});

test('U5: amounts on a posted invoice and a customer open the explain panel (E1, E2)', async ({ page }) => {
  await seedInvoice(page);
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();

  // The invoice total: the posting, the command and who posted it.
  await page.getByRole('button', { name: /^Explain Total: 372\.00/ }).click();
  let dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(dialog).toBeVisible();
  await expect(linkOrButton(dialog, 'SI-1').first()).toBeVisible();
  await expect(dialog).toContainText('Post sales invoice');
  await expect(dialog).toContainText('Admin (dev)');
  await expect(dialog).toContainText('2026-11-05 11:00');
  await dialog.getByRole('button', { name: 'Close' }).first().click();
  await expect(dialog).toBeHidden();

  // E2: the VAT line from the journal entries, described in the company's language (Estonian).
  await expect(page.getByRole('heading', { name: 'Journal entries' })).toBeVisible();
  await expect(page.getByRole('row', { name: /2410/ }).first()).toContainText('SI-1 Standardmäär 24%');
  await page.getByRole('button', { name: /^Explain account 2410: 72\.00/ }).first().click();
  dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(dialog).toContainText('SI-1, account 2410');
  const facts = dialog.getByRole('table', { name: 'How this line was made' });
  await expect(facts.getByRole('row', { name: /Tax category\s+STANDARD/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Tax rate \(%\)\s+24/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Rate valid from\s+2025-07-01/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Tax base\s+300\.00/ })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  // E1: the customer's balance lists the entry; its source document opens the invoice.
  await page.goto('/records/customer/cust-1');
  await page.getByRole('button', { name: /^Explain Balance: 372\.00/ }).click();
  dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(dialog).toContainText('372.00 EUR');
  await expect(dialog).toContainText('Post sales invoice');
  await linkOrButton(dialog, 'SI-1').first().click();
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(page.getByRole('dialog', { name: 'Explain' })).toBeHidden();
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
});

test('U6: Credit opens a prefilled credit memo with its simulation; posting it credits the invoice and clears the balance', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-11-05T10:00:00Z'));
  await seedInvoice(page);
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');

  await page.getByRole('button', { name: 'Credit', exact: true }).click();
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1\/do\/sales\.post-credit-memo$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Credit memo' })).toBeVisible();
  await expect(page.getByRole('combobox', { name: 'Invoice no.' })).toHaveValue('SI-1');
  await expect(page.getByLabel('Posting date')).toHaveValue('2026-11-05');

  // The reversing lines and the total are there before anything is typed.
  const preview = page.getByRole('complementary', { name: /Simulation/ });
  const journal = preview.getByRole('table').filter({ hasText: '2410' });
  await expect(journal).toBeVisible();
  const row = (account: string) => journal.getByRole('row').filter({ has: page.getByRole('cell', { name: new RegExp(`^${account}`) }) });
  await expect(row('1200').getByRole('cell').last()).toHaveText('372.00'); // receivables credited
  await expect(row('3000').getByRole('cell').nth(-2)).toHaveText('300.00'); // revenue debited
  await expect(row('2410').getByRole('cell').nth(-2)).toHaveText('72.00'); // VAT debited
  await expect(preview).toContainText('372.00');

  // A credit memo needs its reason (#368, provenance-and-activity-log PV52).
  await page.getByLabel('Reason').fill('Goods returned');
  await page.getByRole('button', { name: 'Post credit memo' }).click();
  // ui-polish U50: the credit memo lands on the credit memo.
  await expect(page).toHaveURL(/\/records\/sales-credit-memo\/SC-1$/);
  await expect(page.getByRole('status').filter({ hasText: 'Posted SC-1' })).toBeVisible();

  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
  await expect(page.getByText('Credited', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Credit', exact: true })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'Credit memos' })).toBeVisible();
  await expect(page.getByRole('row', { name: /SC-1/ })).toBeVisible();

  await page.goto('/records/customer/cust-1');
  await page.getByRole('button', { name: /^Explain Balance: 0\.00/ }).click();
  const dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(linkOrButton(dialog, 'SI-1').first()).toBeVisible();
  await expect(linkOrButton(dialog, 'SC-1').first()).toBeVisible();
  await expect(dialog).toContainText('Post credit memo');
});

test('posting group is a picker: "Show options" lists DOMESTIC, EU and FOREIGN', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  await page.keyboard.type('new customer');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Create customer' })).toBeVisible();

  // The form has more than one picker (the VAT treatment too, vat-from-item T30): open the posting group's.
  const postingGroup = page.locator('.lookup').filter({ has: page.getByRole('combobox', { name: 'Posting group' }) });
  await postingGroup.getByRole('button', { name: 'Show options' }).click();
  const options = postingGroup.getByRole('listbox').getByRole('option');
  await expect(options).toHaveCount(3);
  await expect(options.nth(0)).toContainText('DOMESTIC');
  await expect(options.nth(0)).toContainText('Kodumaised kliendid');
  await expect(options.nth(1)).toContainText('EU');
  await expect(options.nth(2)).toContainText('FOREIGN');
  await options.nth(2).click();
  await expect(page.getByRole('combobox', { name: 'Posting group' })).toHaveValue('FOREIGN');
});

test('dates follow the UI language: the invoice posting date is 05.11.2026 in Estonian', async ({ page }) => {
  await seedInvoice(page);
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();
  await expect(page.getByText('2026-11-05').first()).toBeVisible();

  await page.getByRole('group', { name: 'Language' }).getByRole('button', { name: 'ET' }).click();
  await expect(page.getByText('Müügiarve', { exact: true })).toBeVisible();
  await expect(page.getByText('05.11.2026').first()).toBeVisible();
  await expect(page.getByText('Kinnitatud', { exact: true }).first()).toBeVisible();
  await expect(page.getByText('2026-11-05')).toHaveCount(0);
});
