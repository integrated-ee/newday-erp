import { expect, test, type Locator, type Page } from '@playwright/test';

// Against the mock API (npm run test:e2e): docs/specs/recurring-journal-ui.md §7, RJ80-RJ82 (#366), the main flow.
//   RJ80 Finance → Recurring journals → New recurring journal: RENT with 4100 debit 500.00 and 1020 credit 500.00 lands on
//        the template's record (Saved) and the list shows it;
//   RJ81 Edit shows both lines with their amounts in Debit and Credit (the #352 class: not an empty grid); 550.00 saves;
//   RJ82 Post now shows the simulated journal before posting, lands on GJ-1 (Posted GJ-1, Recurring journal RENT), and
//        the template's Posted journals list GJ-1;
//   RJ83 posting RENT a second time for the same date keeps the form, the refusal on Posting date.
// The mock serves the real ledger contracts (contracts/ui-metadata.json) and the ledger views; it answers
// journal.create-recurring, journal.update-recurring and journal.post-recurring, journal.list (with recurringCode),
// journal.recurring-list and the two records the way the server does (spec §1-§5).
// The browser runs in Europe/Tallinn at 10:00 UTC on 30 Nov 2026, so "today" is 2026-11-30.

test.use({ timezoneId: 'Europe/Tallinn' });

const NOW = new Date('2026-11-30T10:00:00Z');

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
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

const createButton = (page: Page, name: string) =>
  page.getByRole('link', { name, exact: true }).or(page.getByRole('button', { name, exact: true }));

const amountCell = (page: Page, name: string) => page.getByLabel(new RegExp(`^${name}`));

async function pickAccount(page: Page, line: number, account: string) {
  const picker = page.getByRole('combobox', { name: new RegExp(`^Account, Line ${line}`, 'i') });
  await picker.fill(account);
  await picker.press('Tab');
}

/** The row of a table whose cells include this account number. */
const rowOf = (table: Locator, account: string) => table.getByRole('row').filter({ has: table.page().getByRole('link', { name: account, exact: true }) });

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.clock.setFixedTime(NOW);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

test('RJ80-RJ82: create RENT, change it to 550.00 on Edit, post it now and find the journal on the template', async ({ page }) => {
  await signIn(page);

  // RJ70, RJ80: Finance → Recurring journals, right after General journals.
  await openSection(page, 'Finance');
  const nav = page.getByRole('navigation', { name: 'Main' });
  const finance = await nav.getByRole('link').allTextContents();
  const journalsAt = finance.findIndex((t) => t.trim() === 'General journals');
  expect(journalsAt, `Finance lists: ${finance.join(' | ')}`).toBeGreaterThanOrEqual(0);
  expect(finance[journalsAt + 1]?.trim()).toBe('Recurring journals');
  await nav.getByRole('link', { name: 'Recurring journals', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Recurring journals' })).toBeVisible();

  await createButton(page, 'New recurring journal').click();
  await expect(page).toHaveURL(/\/views\/journal\.recurring$/);
  await expect(page.getByRole('heading', { level: 1, name: 'New recurring journal' })).toBeVisible();
  await page.getByRole('textbox', { name: /^Code/ }).fill('RENT');
  await page.getByRole('textbox', { name: /^Description(?!, Line)/ }).fill('Office rent');
  await pickAccount(page, 1, '4100');
  await amountCell(page, 'Debit, Line 1').fill('500.00');
  await pickAccount(page, 2, '1020');
  await amountCell(page, 'Credit, Line 2').fill('500.00');
  await amountCell(page, 'Credit, Line 2').press('Tab');
  await expect(page.getByRole('status', { name: 'Difference' })).toContainText('0.00');
  await page.getByRole('button', { name: 'Create recurring journal', exact: true }).click();

  await expect(page).toHaveURL(/\/records\/recurring-journal\/RENT$/);
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: /RENT/ })).toBeVisible();
  let lines = page.getByRole('table', { name: 'Lines' });
  await expect(rowOf(lines, '4100')).toContainText('500.00');
  await expect(rowOf(lines, '1020')).toContainText('500.00');

  await page.goto('/views/journal.recurring-list');
  const listed = page.getByRole('row').filter({ has: page.getByRole('link', { name: 'RENT', exact: true }) });
  await expect(listed).toContainText('Office rent');
  await expect(listed).toContainText('500.00');

  // RJ81: Edit shows the template as it is, not an empty grid.
  await page.goto('/records/recurring-journal/RENT');
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Change recurring journal' })).toBeVisible();
  await expect(amountCell(page, 'Debit, Line 1')).toHaveValue(/^500(\.00)?$/);
  await expect(amountCell(page, 'Credit, Line 1')).toHaveValue('');
  await expect(amountCell(page, 'Credit, Line 2')).toHaveValue(/^500(\.00)?$/);
  await expect(amountCell(page, 'Debit, Line 3')).toHaveCount(0);
  await amountCell(page, 'Debit, Line 1').fill('550.00');
  await amountCell(page, 'Credit, Line 2').fill('550.00');
  await amountCell(page, 'Credit, Line 2').press('Tab');
  await expect(page.getByRole('status', { name: 'Difference' })).toContainText('0.00');
  await page.getByRole('button', { name: 'Change recurring journal', exact: true }).click();

  await expect(page).toHaveURL(/\/records\/recurring-journal\/RENT$/);
  lines = page.getByRole('table', { name: 'Lines' });
  await expect(rowOf(lines, '4100')).toContainText('550.00');
  await expect(rowOf(lines, '1020')).toContainText('550.00');

  // RJ82: Post now simulates first, then posts GJ-1 from RENT.
  await page.getByRole('button', { name: 'Post now', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Post recurring journal' })).toBeVisible();
  const preview = page.getByRole('complementary', { name: /Simulation/ });
  const simulatedJournal = preview.getByRole('table').filter({ hasText: '4100' });
  await expect(simulatedJournal).toContainText('1020');
  await expect(simulatedJournal).toContainText('550.00');
  await expect(preview).toContainText('GJ-1');
  await page.getByRole('button', { name: 'Post recurring journal', exact: true }).click();

  await expect(page).toHaveURL(/\/records\/general-journal\/GJ-1$/);
  await expect(page.getByRole('status').filter({ hasText: 'Posted GJ-1' })).toBeVisible();
  const template = page.getByRole('link', { name: 'RENT', exact: true });
  await expect(template).toBeVisible();
  await template.click();

  await expect(page).toHaveURL(/\/records\/recurring-journal\/RENT$/);
  const postings = page.getByRole('region', { name: 'Posted journals' }).or(page.locator('section').filter({ has: page.getByRole('heading', { name: 'Posted journals' }) }));
  await expect(postings.getByRole('link', { name: 'GJ-1', exact: true })).toBeVisible();
});

test('RJ83 (RJ62): posting RENT a second time for the same date shows the refusal on Posting date', async ({ page }) => {
  await signIn(page);
  const headers = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };
  const create = await page.request.post('/api/commands/journal.create-recurring', {
    headers,
    data: '{"commandId":"36600000-0000-4000-8000-000000000001","code":"RENT","description":"Office rent","lines":[{"account":"4100","amount":500.00},{"account":"1020","amount":-500.00}],"reverseNextDay":false}',
  });
  expect(create.ok(), 'seeding RENT must succeed').toBe(true);
  const post = await page.request.post('/api/commands/journal.post-recurring', {
    headers,
    data: '{"commandId":"36600000-0000-4000-8000-000000000002","code":"RENT","postingDate":"2026-11-30"}',
  });
  expect(post.ok(), 'seeding GJ-1 must succeed').toBe(true);

  await page.goto('/records/recurring-journal/RENT');
  await page.getByRole('button', { name: 'Post now', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Post recurring journal' })).toBeVisible();
  await page.getByRole('button', { name: 'Post recurring journal', exact: true }).click();

  const date = page.getByLabel(/^Posting date/);
  await expect(date).toHaveAttribute('aria-invalid', 'true');
  await expect(page).toHaveURL(/\/records\/recurring-journal\/RENT\/do\/journal\.post-recurring/);
  await expect(page.getByText(/GJ-1/).first()).toBeVisible();
});
