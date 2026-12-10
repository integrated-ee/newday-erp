import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';

// docs/specs/ui-permissions.md against the mock API (npm run test:e2e):
//   U71 (#244): accountant@dev is not offered Create G/L account (no setup.admin) nor Import bank statement (her token
//        covers it through payment.post, her Bookkeeping role does not); admin@dev is offered both. The mock answers
//        GET /me/commands from the seeded roles, as the server does.
//   U79 (#217): every input, select and textarea of Create customer and New sales invoice (with an added line) carries
//        the password-manager ignore set.
// Command labels come from the generated catalogue (contracts/ui-metadata.json), so the wording is owned there.

interface Metadata {
  commands: { name: string; labels: { en?: string; et?: string } }[];
}

const metadata = JSON.parse(readFileSync(fileURLToPath(new URL('../../contracts/ui-metadata.json', import.meta.url)), 'utf-8')) as Metadata;
const commandEn = (name: string) => metadata.commands.find((c) => c.name === name)!.labels.en!;
const escapeRe = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user: string) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** Opens Ctrl+K, types `text`, and returns the palette dialog. */
async function search(page: Page, text: string) {
  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog', { name: 'Command palette' });
  await palette.getByRole('combobox', { name: 'Type a command, view or company' }).fill(text);
  return palette;
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'en'));
});

// ---- U71 ------------------------------------------------------------------------------------------------------------

test('U71: the admin is offered Create G/L account and Import bank statement', async ({ page }) => {
  await signIn(page, 'admin@dev');

  let palette = await search(page, 'G/L account');
  await expect(palette.getByRole('option', { name: new RegExp(escapeRe(commandEn('account.create'))) })).toHaveCount(1);
  await page.keyboard.press('Escape');

  palette = await search(page, 'bank statement');
  await expect(palette.getByRole('option', { name: new RegExp(escapeRe(commandEn('bank-statement.import'))) })).toHaveCount(1);
});

test('U71: the accountant is offered neither Create G/L account nor Import bank statement', async ({ page }) => {
  await signIn(page, 'accountant@dev');

  let palette = await search(page, 'G/L account');
  // The palette searches as the text changes; once the field holds the text, the list shows its results.
  await expect(palette.getByRole('combobox')).toHaveValue('G/L account');
  await expect(palette.getByRole('option', { name: new RegExp(escapeRe(commandEn('account.create'))) })).toHaveCount(0);
  await page.keyboard.press('Escape');

  palette = await search(page, 'bank statement');
  await expect(palette.getByRole('combobox')).toHaveValue('bank statement');
  await expect(palette.getByRole('option', { name: new RegExp(escapeRe(commandEn('bank-statement.import'))) })).toHaveCount(0);
  await page.keyboard.press('Escape');

  // What her role allows is still offered.
  palette = await search(page, 'sales invoice');
  await expect(palette.getByRole('option', { name: /New sales invoice/ })).toHaveCount(1);
});

// ---- U79 ------------------------------------------------------------------------------------------------------------

/** Fields of the main area that lack the ignore set, with what each lacks. */
async function fieldsWithoutIgnoreSet(page: Page) {
  return page
    .locator('main')
    .locator('input:not([type="hidden"]), select, textarea')
    .evaluateAll((fields) =>
      fields
        .map((f) => {
          const lacks: string[] = [];
          if (f.getAttribute('autocomplete') !== 'off') lacks.push('autocomplete');
          if (f.getAttribute('data-lpignore') !== 'true') lacks.push('data-lpignore');
          if (!f.hasAttribute('data-1p-ignore')) lacks.push('data-1p-ignore');
          if (!f.hasAttribute('data-bwignore')) lacks.push('data-bwignore');
          if (f.getAttribute('data-form-type') !== 'other') lacks.push('data-form-type');
          return lacks.length === 0 ? null : `${f.tagName.toLowerCase()} ${f.getAttribute('aria-label') ?? f.id}: ${lacks.join(', ')}`;
        })
        .filter((x): x is string => x !== null),
    );
}

test('U79: Create customer and New sales invoice with two lines carry the password-manager ignore set', async ({ page }) => {
  await signIn(page, 'accountant@dev');

  await page.goto('/views/customer.create');
  await expect(page.getByRole('textbox', { name: /^Name/ })).toBeVisible();
  expect(await page.locator('main').locator('input, select, textarea').count(), 'precondition: fields rendered').toBeGreaterThan(3);
  expect(await fieldsWithoutIgnoreSet(page)).toEqual([]);

  await page.goto('/views/sales.invoice');
  await expect(page.getByRole('combobox', { name: 'Tax category, line 1' })).toBeVisible();
  await page.getByRole('button', { name: 'Add line' }).click();
  await expect(page.getByRole('combobox', { name: 'Tax category, line 2' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Tax category, line 2' }).fill('STA');
  await expect(page.getByRole('option', { name: /STANDARD/ })).toBeVisible();
  expect(await fieldsWithoutIgnoreSet(page)).toEqual([]);
});
