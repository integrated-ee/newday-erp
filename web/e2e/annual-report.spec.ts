import { readFile } from 'node:fs/promises';
import { expect, test, type Page } from '@playwright/test';

// Against the mock API (npm run test:e2e): docs/specs/annual-report.md section 7 (#89), the main flow of the page.
//   AR60 Finance → Annual report opens the newest ended year; account 1700 has 100.00 and feeds no line (AR30);
//   AR62 the download is disabled with the reason; AR63 the error's button opens the mapping at 1700, the change is
//   simulated, saved, and the statements reload; AR64 the comparatives total while typing and match the server's;
//   AR65 download, state that it was uploaded, record the filing (name and hash shown); AR72 a posting afterwards: the file differs from filing 1;
//   AR73 the same page in Estonian.
// The mock answers the generic report T-AR. The browser runs in Europe/Tallinn on 15 Mar 2027.

test.use({ timezoneId: 'Europe/Tallinn' });

const NOW = new Date('2027-03-15T10:00:00Z');

const post = (page: Page, path: string) => page.request.post(`/api/${path}`, { headers: { Authorization: 'Bearer dev:admin@dev' } });

async function signIn(page: Page) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

const row = (page: Page, table: string, label: string) => page.getByRole('table', { name: table }).getByRole('row', { name: new RegExp(`^${label}\\b`) });

test.beforeEach(async ({ page }) => {
  await post(page, '__reset');
  await page.clock.setFixedTime(NOW);
  // Only when no language is stored yet, so the switch to Estonian below survives the reload.
  await page.addInitScript(() => {
    if (window.localStorage.getItem('newday.locale') === null) window.localStorage.setItem('newday.locale', 'en');
  });
});

test('AR60-AR73: map the unmapped account, enter comparatives, download, record the filing and see that the books moved on', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Main' });
  const finance = nav.getByRole('button', { name: 'Finance', exact: true });
  if ((await finance.getAttribute('aria-expanded')) !== 'true') await finance.click();
  await nav.getByRole('link', { name: 'Annual report', exact: true }).click();
  await expect(page).toHaveURL(/\/annual-report$/);

  // AR60, AR62: the statements with the error above them, and no download.
  await expect(row(page, 'Balance sheet', 'Total assets')).toContainText('3,460.00');
  await expect(page.getByText(/Account 1700 Equipment has 100\.00/)).toBeVisible();
  const download = page.getByRole('button', { name: 'Download', exact: true });
  await expect(download).toBeDisabled();
  await expect(download).toHaveAccessibleDescription('The file can be downloaded once the report has no errors.');

  // AR60, AR63: the error's button opens the mapping at the account; simulate, save, reload.
  await page.getByRole('listitem').filter({ hasText: /Account 1700 Equipment/ }).getByRole('button').click();
  const line = page.getByRole('combobox', { name: 'Line of account 1700' });
  await expect(line).toBeFocused();
  await line.selectOption('RECEIVABLES');
  await page.getByRole('button', { name: 'Save mapping' }).click();
  const mapping = page.getByRole('dialog', { name: 'Save this mapping?' });
  await expect(mapping).toContainText('1700');
  await mapping.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(mapping).toBeHidden();
  await page.getByRole('tab', { name: 'Statements' }).click();
  await expect(row(page, 'Balance sheet', 'Total assets')).toContainText('3,560.00');
  await expect(page.getByText(/feeds no line/)).toBeHidden();
  await expect(download).toBeEnabled();

  // AR64: the totals while typing equal the server's after saving.
  await page.getByRole('tab', { name: 'Comparatives' }).click();
  const tab = page.getByRole('tabpanel', { name: 'Comparatives' });
  const amounts = { Cash: '900', Payables: '200', 'Share capital': '2500', 'Retained earnings': '-1900', 'Result for the year': '100', Revenue: '1000', Materials: '-900' };
  for (const [label, amount] of Object.entries(amounts)) await tab.getByRole('textbox', { name: label, exact: true }).fill(amount);
  await expect(tab.getByText('Total assets and Total liabilities and equity are equal.')).toBeVisible();
  await expect(tab.getByRole('row', { name: /^Total equity\b/ })).toContainText('700.00');
  await tab.getByRole('button', { name: 'Save comparatives' }).click();
  const confirm = page.getByRole('dialog').getByRole('button', { name: 'Save', exact: true });
  await page.getByRole('tab', { name: 'Statements' }).or(confirm).first().waitFor();
  if (await confirm.isVisible()) await confirm.click();
  await page.getByRole('tab', { name: 'Statements' }).click();
  await expect(row(page, 'Balance sheet', 'Total equity')).toContainText('2,900.00');
  await expect(row(page, 'Balance sheet', 'Total equity')).toContainText('700.00');
  await expect(row(page, 'Income statement', 'Profit for the year')).toContainText('100.00');

  // AR62, AR65: the file as the server names it, then the filing with its name and hash.
  const [saved] = await Promise.all([page.waitForEvent('download'), download.click()]);
  expect(saved.suggestedFilename()).toBe('t-TEST-0001-2026.xbrl');
  const content = await readFile(await saved.path(), 'utf-8');
  expect(content).toContain('<t:EQUITY contextRef="PY">700.00</t:EQUITY>');
  await page.getByRole('button', { name: 'Record filing' }).click();
  const filing = page.getByRole('dialog', { name: 'Record the filing?' });
  await expect(filing).toContainText('t-TEST-0001-2026.xbrl');
  await expect(filing).toContainText(/sha256:[0-9a-f]{64}/);
  await expect(filing.getByText(/You have not downloaded this file here/)).toBeHidden();
  await expect(filing.getByRole('button', { name: 'Record', exact: true })).toBeDisabled();
  await filing.getByRole('checkbox', { name: "I uploaded this file to the registry's portal" }).check();
  await filing.getByRole('button', { name: 'Record', exact: true }).click();
  await expect(page.getByText('Filing 1 is recorded.')).toBeVisible();
  await expect(page.getByText(/differs from filing/)).toBeHidden();

  // AR72: a posting after the filing.
  await post(page, '__annual-report/late-posting');
  await page.reload();
  await expect(page.getByText('The current file differs from filing 1.')).toBeVisible();

  // AR73: the same page in Estonian.
  await page.evaluate(() => window.localStorage.setItem('newday.locale', 'et'));
  await page.reload();
  await expect(page.getByRole('heading', { level: 1, name: 'Majandusaasta aruanne' })).toBeVisible();
  await expect(page.getByText('Praegune fail erineb esitamisel nr 1 esitatud failist.')).toBeVisible();
  await expect(row(page, 'Bilanss', 'Raha')).toContainText('2\u00a0790,00');
});
