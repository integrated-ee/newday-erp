import { randomUUID } from 'node:crypto';
import { expect, test, type APIRequestContext } from '@playwright/test';
import { journalRow, openSection, rest, screenshotPath, servers, signInUi, tallinnDate, unique, useEnglish, webToken } from './support';

// CRM acceptance test (docs/specs/slice-2/crm.md, R46–R50) on the real stack: the shipped server with the
// CRM module, the seeded dev tenant and demo company, and the web app without the mock. The accountant
// keeps a contact, follows an opportunity through its stages, writes a quote with live totals, issues and
// accepts it, and creates the invoice from it; the invoice has the quote's total and the quote names the
// invoice. Each test makes its own records; numbers are read from the answers, never assumed.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

test.beforeEach(async ({ page }) => {
  await useEnglish(page);
});

/** The accountant's web scopes in Slice 2: Slice 1's plus crm.write. */
const CRM_SCOPES = 'openid customer.write sales.post crm.write';

async function command(request: APIRequestContext, token: string, name: string, input: Record<string, unknown>) {
  const { server } = servers();
  const response = await request.post(`${server}/commands/${name}`, { headers: rest(token), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  expect(response.ok(), `${name} must commit; got ${response.status()}: ${await response.text()}`).toBe(true);
  return response.json();
}

async function seededCustomer(request: APIRequestContext, token: string) {
  const { server } = servers();
  const customers = (await (await request.get(`${server}/queries/customer.list`, { headers: rest(token) })).json()) as { id: string; name: string }[];
  const customer = customers.find((c) => c.name === 'Põhja Puit OÜ');
  expect(customer, 'the seeded customer Põhja Puit OÜ must be listed').toBeTruthy();
  return customer!;
}

test('R46, R50: the CRM screens are in the navigation for the accountant', async ({ page }) => {
  await signInUi(page, 'accountant@dev');

  // Contacts and opportunities are in CRM, quotes in Sales (RN60, #365).
  await openSection(page, 'CRM');
  await openSection(page, 'Sales');
  await expect(page.getByRole('link', { name: 'Contacts' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Opportunities' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Quotes' })).toBeVisible();
});

test('R1, R2, R13, R16, R17: a company contact, its person and an opportunity moved through stages, with history', async ({ page, browser, request }) => {
  const token = await webToken(browser, request, 'accountant@dev', CRM_SCOPES);
  const companyName = unique('Põhja Puit Grupp OÜ');
  const company = randomUUID();
  const person = randomUUID();
  const opportunity = randomUUID();
  await command(request, token, 'contact.create', { contactId: company, kind: 'company', name: companyName, registrationNumber: '10000002' });
  await command(request, token, 'contact.create', { contactId: person, kind: 'person', name: 'Mari Maasikas', companyContactId: company, jobTitle: 'CFO' });
  await command(request, token, 'crm.create-opportunity', { opportunityId: opportunity, name: 'Website rebuild', contactId: company, amount: 12000, expectedCloseDate: tallinnDate(40) });

  await signInUi(page, 'accountant@dev');
  await page.goto(`/records/contact/${company}`);
  await expect(page.getByRole('heading', { level: 1, name: companyName })).toBeVisible();
  // The person is listed on the company (contact.list filtered by companyContactId).
  await expect(page.getByRole('row', { name: /Mari Maasikas/ })).toBeVisible();

  // R16: move the opportunity to Proposal from its record; the stage is a picker of the pipeline.
  await page.goto(`/records/opportunity/${opportunity}`);
  await expect(page.getByRole('heading', { level: 1, name: 'Website rebuild' })).toBeVisible();
  await page.getByRole('button', { name: 'Move to stage' }).click();
  await page.getByRole('combobox', { name: 'Stage' }).fill('Prop');
  await page.getByRole('option', { name: /PROPOSAL/ }).click();
  await page.getByRole('button', { name: 'Move to stage' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record

  // R17: the history shows the stage change with its command and the person.
  await page.goto(`/records/opportunity/${opportunity}`);
  await page.getByRole('tablist', { name: 'Record sections' }).getByRole('tab', { name: 'History' }).click();
  const moved = page.getByRole('row').filter({ hasText: 'Move to stage' });
  await expect(moved).toContainText('QUALIFY');
  await expect(moved).toContainText('PROPOSAL');
  await expect(moved).toContainText('Dev Accountant');
});

test('R27, R32, R33, R37, R49, R50: a quote with live totals is issued, accepted and becomes the invoice @screenshots', async ({ page, browser, request }) => {
  const shot = (name: string) => page.screenshot({ path: screenshotPath(`crm-${name}`), fullPage: true });
  const token = await webToken(browser, request, 'accountant@dev', CRM_SCOPES);
  const customer = await seededCustomer(request, token);
  const today = tallinnDate();

  // ---- R49: the quote form simulates while typing and shows the quote's totals, no journal lines ----------
  await signInUi(page, 'accountant@dev');
  await page.goto('/views/sales.quote');
  await expect(page.getByRole('heading', { level: 1, name: 'New quote' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).first().click();
  await page.getByLabel('Quote date').fill(today);
  await page.getByLabel('Valid until').fill(tallinnDate(25));
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await page.getByRole('combobox', { name: 'Product posting group, line 1' }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: 'Tax category, line 1' }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
  await page.getByLabel('Description, line 1').focus();
  await page.getByLabel('Description, line 1').blur();

  const preview = page.getByRole('complementary', { name: /Simulation/ });
  const totals = preview.getByRole('region', { name: 'Totals' });
  await expect(totals).toContainText(/Net \(EUR\)\s*300\.00/);
  await expect(totals).toContainText(/VAT \(EUR\)\s*72\.00/);
  await expect(totals).toContainText(/Total \(EUR\)\s*372\.00/);
  await expect(preview.getByRole('table'), 'a quote posts nothing, so no journal lines').toHaveCount(0);
  await shot('quote-form');

  await page.getByRole('button', { name: 'New quote' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record

  // ---- R32, R33: issue and accept on the quote's record -----------------------------------------------------
  const { server } = servers();
  const quotes = (await (await request.get(`${server}/queries/sales.quote-list?customerId=${customer.id}&status=draft`, { headers: rest(token) })).json()) as { id: string; total: string | number }[];
  expect(quotes.length, 'the new draft quote must be listed').toBeGreaterThan(0);
  const quote = quotes[quotes.length - 1]!;
  await page.goto(`/records/sales-quote/${quote.id}`);
  await page.getByRole('button', { name: 'Issue quote' }).click();
  await page.getByRole('button', { name: 'Issue quote' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record

  await page.goto(`/records/sales-quote/${quote.id}`);
  await expect(page.getByRole('heading', { level: 1, name: /^SQ-\d+$/ })).toBeVisible();
  const quoteNo = (await page.getByRole('heading', { level: 1 }).textContent())!.trim();
  await page.getByRole('button', { name: 'Accept quote' }).click();
  await expect(page.getByLabel('Accepted on')).toHaveValue(today);
  await page.getByRole('button', { name: 'Accept quote' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record

  // ---- R37: "Create invoice" proposes sales.post-invoice from the quote; simulate, then post ---------------
  await page.goto(`/records/sales-quote/${quote.id}`);
  await page.getByRole('button', { name: 'Create invoice' }).click();
  await expect(page).toHaveURL(new RegExp(`/records/sales-quote/${quote.id}/do/sales\\.post-invoice$`));
  const invoicePreview = page.getByRole('complementary', { name: /Simulation/ });
  const simulated = invoicePreview.getByRole('table').filter({ hasText: '2410' });
  await expect(journalRow(simulated, '1200').getByRole('cell').nth(2)).toHaveText('372.00');
  await expect(journalRow(simulated, '3000').getByRole('cell').nth(3)).toHaveText('300.00');
  await expect(journalRow(simulated, '2410').getByRole('cell').nth(3)).toHaveText('72.00');
  await shot('invoice-from-quote');
  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  // ui-polish U50: posting lands on the posted invoice.
  await expect(page).toHaveURL(/\/records\/sales-invoice\/[^/]+$/);
  const invoiceNo = decodeURIComponent(new URL(page.url()).pathname.split('/').pop()!);
  expect(invoiceNo).toMatch(/^SI-\d+$/);
  await expect(page.getByRole('status').filter({ hasText: `Posted ${invoiceNo}` })).toBeVisible();

  // The quote names its invoice, and the invoice has the quote's total.
  await page.goto(`/records/sales-quote/${quote.id}`);
  await expect(page.getByRole('heading', { level: 1, name: quoteNo })).toBeVisible();
  await expect(page.getByText('Accepted', { exact: true }).first()).toBeVisible();
  await expect(page.getByText(invoiceNo).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Create invoice' }), 'a quote is invoiced once').toHaveCount(0);
  const invoice = (await (await request.get(`${server}/records/sales-invoice/${invoiceNo}`, { headers: rest(token) })).json()) as { values: { total: string | number } };
  expect(Number(invoice.values.total)).toBe(372);
});
