import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';

// docs/specs/explain-palette-et.md end to end on the mock API, in Estonian (npm run test:e2e):
//   E22, E23 (#243): Ctrl+K "arve" finds the new sales invoice once and the purchase invoice; "uus arve" opens the form;
//   E18, E21 (#242): a refusal (posting into closed October) reads in Estonian with dd.mm.yyyy and an Estonian next
//              step; after posting, the landing notice reads in Estonian (ui-polish U50 replaced the result page that
//              named the events, see the test);
//   E1, E15, E19 (#241): explaining SI-1's revenue line shows the document line and the posting setup row in
//              Estonian, the line as Kreedit;
//   E25, E26 (#244): the accountant's palette offers no setup command, and the refusal's next step has no button.
// Expected texts come from the generated catalogue (contracts/ui-metadata.json), so the wording is owned there.

interface Localized { en?: string; et?: string }
interface Metadata {
  commands: { name: string; labels: Localized }[];
  events: { name: string; labels: Localized }[];
  messages: {
    errors: Record<string, { message: Localized; nextStep?: Localized }>;
    facts: Record<string, { label: Localized }>;
  };
}

const metadata = JSON.parse(readFileSync(fileURLToPath(new URL('../../contracts/ui-metadata.json', import.meta.url)), 'utf-8')) as Metadata;
const commandEt = (name: string) => metadata.commands.find((c) => c.name === name)!.labels.et!;
const factEt = (code: string) => metadata.messages.facts[code]!.label.et!;
const escapeRe = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const words = (text: string) => text.split(/\{[A-Za-z][A-Za-z0-9]*(?::[a-z]+)?\}/).map(escapeRe).join('.+?');
/** A catalogue text as a pattern: its words exactly, each placeholder any text, an optional part `[…]` optional. */
const pattern = (template: string) =>
  new RegExp(template.split(/(\[[^\]]*\])/).map((part) => (part.startsWith('[') ? `(?:${words(part.slice(1, -1))})?` : words(part))).join(''));

const API_HEADERS = { Authorization: 'Bearer dev:admin@dev', 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: { Authorization: 'Bearer dev:admin@dev' } });
}

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Töölaud' })).toBeVisible();
}

async function fillInvoice(page: Page, postingDate: string) {
  await page.getByRole('combobox', { name: 'Klient' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Kande kuupäev').fill(postingDate);
  await page.getByLabel('Kirjeldus, Rida 1').fill('Konsultatsioon');
  await page.getByLabel('Kogus, Rida 1').fill('3');
  await page.getByLabel('Ühikuhind, Rida 1').fill('100');
  await page.getByRole('combobox', { name: 'Toote konteerimisgrupp, Rida 1' }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: 'Maksukategooria, Rida 1' }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => window.localStorage.setItem('newday.locale', 'et'));
});

test('E22, E23: Ctrl+K "arve" finds the new sales invoice once and the purchase invoice; "uus arve" opens the form', async ({ page }) => {
  await signIn(page);
  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog', { name: 'Käsupalett' });
  await expect(palette).toBeVisible();
  await page.keyboard.type('arve');

  await expect(palette.getByRole('option', { name: /Uus müügiarve/ })).toHaveCount(1);
  await expect(palette.getByRole('option', { name: new RegExp(commandEt('purchase.post-invoice')) })).toHaveCount(1);
  // The form is listed once: not again as the command behind it.
  await expect(palette.getByRole('option', { name: new RegExp(commandEt('sales.post-invoice')) })).toHaveCount(0);
  await expect(palette.getByText('Vasteid pole.')).toHaveCount(0);

  await page.getByRole('combobox', { name: 'Sisesta käsk, vaade või ettevõte' }).fill('uus arve');
  await expect(palette.getByRole('option').first()).toContainText('Uus müügiarve');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { level: 1, name: 'Uus müügiarve' })).toBeVisible();
});

test('E18, E21: a refusal and its next step read in Estonian; posting lands with an Estonian notice, no event names', async ({ page }) => {
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await fillInvoice(page, '15.10.2026'); // October is closed in the mock
  await page.getByRole('button', { name: commandEt('sales.post-invoice') }).click();

  const closed = metadata.messages.errors['period.closed']!;
  const form = page.getByRole('form', { name: 'Uus müügiarve' });
  await expect(form).toContainText(pattern(closed.message.et!));
  await expect(form).toContainText('15.10.2026');
  await expect(form).toContainText(new RegExp(`Järgmine samm:\\s*${pattern(closed.nextStep!.et!).source}`));
  await expect(form).not.toContainText('2026-10-15');
  await expect(form).not.toContainText(/is closed|Reopen the period/);
  await expect(form.getByRole('button', { name: commandEt('period.reopen') })).toBeVisible();

  // E21 asked for a result page listing the invoice's events by their Estonian labels; ui-polish U50 (#250, the later
  // approved spec) replaced that page for anything that makes a record: posting lands on the invoice with a notice and
  // "No event names are shown". What E21 still claims there: the outcome reads in Estonian, never English or a contract
  // name. (Event labels remain on the result page of commands without a record, U52.)
  await page.getByLabel('Kande kuupäev').fill('5.11.2026');
  await page.getByRole('button', { name: commandEt('sales.post-invoice') }).click();
  await expect(page).toHaveURL(/\/records\/sales-invoice\/SI-1$/);
  await expect(page.getByRole('status').filter({ hasText: /^Kinnitatud SI-1$/ })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1', exact: true })).toBeVisible();
  await expect(page.getByText('Posted SI-1')).toHaveCount(0);
  await expect(page.getByText('sales.invoice-posted')).toHaveCount(0);
  await expect(page.getByText(metadata.events.find((e) => e.name === 'sales.invoice-posted')!.labels.en!)).toHaveCount(0);
});

test('E1, E15, E19: explaining the revenue line shows the document line and the posting setup in Estonian', async ({ page }) => {
  const seeded = await page.request.post('/api/commands/sales.post-invoice', {
    headers: API_HEADERS,
    data: `{"commandId":"${randomUUID()}","customerId":"cust-1","postingDate":"2026-11-05","currency":"EUR","lines":[{"description":"Consulting","quantity":3,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}]}`,
  });
  expect(seeded.ok(), 'seeding SI-1 must succeed').toBe(true);
  await signIn(page);
  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByRole('heading', { level: 1, name: 'SI-1' })).toBeVisible();

  await page.getByRole('button', { name: /^Selgita – konto 3000: 300,00/ }).first().click();
  const dialog = page.getByRole('dialog', { name: 'Selgitus' });
  const facts = dialog.getByRole('table', { name: 'Kuidas see rida tekkis' });
  await expect(facts.getByRole('row', { name: new RegExp(`${escapeRe(factEt('posting.source-line'))}\\s+300,00`) })).toBeVisible();
  await expect(facts.getByRole('row', { name: new RegExp(`${escapeRe(factEt('posting.setup'))}\\s+DOMESTIC × SERVICES`) })).toBeVisible();
  await expect(dialog).toContainText(/Kreedit\s*300,00\s?EUR/);
  await expect(dialog).not.toContainText('Ükski moodul');
  await expect(facts).not.toContainText(metadata.messages.facts['posting.source-line']!.label.en!);
});

test('E25, E26: the accountant is offered no setup command and no button for a next step they cannot run', async ({ page }) => {
  await signIn(page, 'accountant@dev');
  await page.keyboard.press('Control+k');
  const palette = page.getByRole('dialog', { name: 'Käsupalett' });
  await page.keyboard.type('pearaamatukonto');
  await expect(palette.getByRole('option', { name: new RegExp(commandEt('account.create')) })).toHaveCount(0);
  await page.getByRole('combobox', { name: 'Sisesta käsk, vaade või ettevõte' }).fill('periood');
  await expect(palette.getByRole('option', { name: new RegExp(commandEt('period.reopen')) })).toHaveCount(0);
  await page.keyboard.press('Escape');

  await page.goto('/views/sales.invoice');
  await fillInvoice(page, '15.10.2026');
  await page.getByRole('button', { name: commandEt('sales.post-invoice') }).click();
  const form = page.getByRole('form', { name: 'Uus müügiarve' });
  await expect(form).toContainText('Järgmine samm:');
  await expect(form.getByRole('button', { name: commandEt('period.reopen') })).toHaveCount(0);
});
