import { randomUUID } from 'node:crypto';
import { expect, test, type Page } from '@playwright/test';
import {
  ACCOUNTANT_PERSON,
  MCP_AGENT,
  callTool,
  journalRow,
  linkOrButton,
  mcp,
  mcpToken,
  openSection,
  rest,
  screenshotPath,
  servers,
  signInUi,
  tallinnDate,
  unique,
  useEnglish,
  webToken,
} from './support';

// Slice 1 acceptance test (docs/specs/slice-1.md) on the real stack: the shipped server on a fresh
// PostgreSQL with the seeded dev tenant and demo company, and the web app without the mock.
// Every run starts from the same seed, but the tests of one run share the database: each test makes its
// own customer (or only reads), and document numbers are read from the UI or the answer, never assumed.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

test.beforeEach(async ({ page }) => {
  await useEnglish(page);
});

const escape = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** Picks product posting group SERVICES and tax category STANDARD on an invoice line from their lookups. */
async function pickLineCodes(page: Page, line: number) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

async function fillLine(page: Page, line: number, description: string, quantity: string, unitPrice: string) {
  await page.getByLabel(`Description, line ${line}`).fill(description);
  await page.getByLabel(`Quantity, line ${line}`).fill(quantity);
  await page.getByLabel(`Unit price, line ${line}`).fill(unitPrice);
  await pickLineCodes(page, line);
}

test('Slice 1 walk-through: customer, simulated and posted invoice, explain, credit memo, history (U1–U7, C1–C3, V1, V2, V4, E1, E2) @screenshots', async ({ page }) => {
  const shot = (name: string, fullPage = false) => page.screenshot({ path: screenshotPath(`slice1-${name}`), fullPage });
  const customerName = unique('Kuusk ja Kask OÜ');
  const today = tallinnDate();

  // ---- U1: signed in, home with navigation and the company --------------------------------------------
  // [SCENARIO] I1/U1: the accountant signs in through the server's token service (no mock) and lands in the
  // seeded demo company, where the slice's lists are one click away.
  await signInUi(page, 'accountant@dev');
  await openSection(page, 'Sales'); // RN60 (#365): the lists sit in their sections
  await expect(page.getByRole('link', { name: 'Sales invoices' })).toBeVisible();
  await expect(page.getByRole('button', { name: /Demo OÜ/ })).toBeVisible();
  // ADR 0009 item 2: the top bar names the person, never the token's subject id.
  await expect(page.getByRole('button', { name: 'User: Dev Accountant' })).toBeVisible();
  await expect(page.locator('.topbar-end')).not.toContainText(ACCOUNTANT_PERSON);
  await shot('home');

  // ---- U2, C3, U7: palette "new customer"; a nameless customer is refused on the Name field ------------
  // [SCENARIO] C3/U7: a customer without a name is refused by the server's own rule, customer.name-required,
  // and the person sees it on the Name field with its message, not as a generic schema failure.
  await page.keyboard.press('Control+k');
  await expect(page.getByRole('dialog', { name: 'Command palette' })).toBeVisible();
  await page.keyboard.type('new customer');
  await page.keyboard.press('Enter');
  // The form generated from customer.create's metadata, or a designed view of it (U2 allows either).
  await expect(page).toHaveURL(/\/(views|commands)\/customer\.create$/);
  await expect(page.getByRole('heading', { level: 1, name: /^(New customer|Create customer)$/ })).toBeVisible();

  // Every field of C1 but the name, so the only thing wrong is the missing name. Payment terms are left empty:
  // the customer gets the default 14 days (ADR 0009 item 6), not a schema error.
  await page.getByRole('combobox', { name: 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();
  await page.getByLabel('Registration number').fill('16123456');
  await page.getByLabel('VAT number').fill('EE101234567');
  await page.getByLabel('Address', { exact: true }).fill('Puiestee 1, Tartu');
  await page.getByRole('button', { name: 'Create customer' }).click();
  const nameField = page.getByLabel('Name', { exact: true });
  await expect(nameField).toHaveAttribute('aria-invalid', 'true');
  await expect(nameField).toHaveAccessibleDescription(/The customer needs a name\./);
  await expect(nameField).toHaveAccessibleDescription(/customer\.name-required/);
  await shot('refusal');

  // ---- C1: the customer is created with every field of the spec -----------------------------------------
  // [SCENARIO] C1: name, registration and VAT number, address, 14 days' payment terms, posting group DOMESTIC.
  await nameField.fill(customerName);
  await shot('customer-form');
  await page.getByRole('button', { name: 'Create customer' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record
  await expect(page).toHaveURL(/\/records\/customer\/[^/]+$/);

  // ---- U3: the customer record -----------------------------------------------------------------------
  // [SCENARIO] U3: the record shows the customer, a zero balance that can be explained, the related invoice and
  // credit memo lists, and the Details / History tabs.
  await expect(page).toHaveURL(/\/records\/customer\/[0-9a-f-]{36}$/);
  const customerUrl = page.url();
  await expect(page.getByRole('heading', { level: 1, name: customerName })).toBeVisible();
  await expect(page.getByRole('button', { name: /^Explain Balance: 0\.00/ })).toBeVisible();
  await expect(page.getByText('Payment terms (days)').locator('xpath=..')).toContainText('14');
  const tabs = page.getByRole('tablist', { name: 'Record sections' });
  await expect(tabs.getByRole('tab', { name: 'Details' })).toHaveAttribute('aria-selected', 'true');
  await expect(tabs.getByRole('tab', { name: 'History' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Sales invoices' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Credit memos' })).toBeVisible();
  await shot('customer-record', true);

  // ---- U4, V2: new sales invoice from the customer, live simulation ------------------------------------
  // [SCENARIO] V1/V2: 3 x 100.00 + 1 x 50.00 at the standard 24% is 350.00 net, 84.00 VAT, 434.00 total; the
  // simulation shows exactly the lines posting will write (1200 debit 434.00, 3000 credit 350.00, 2410 credit
  // 84.00) and a number that is only a preview. The VAT line reads "{number} {category name} {rate}%" in the
  // company's language (ADR 0007 item 6, ADR 0008 item 10).
  await page.getByRole('button', { name: 'New sales invoice' }).click();
  // slice-1-hardening H15: an action offered on the customer keeps to that customer (read-only, no picker).
  await expect(page.getByRole('combobox', { name: 'Customer' })).toHaveCount(0);
  await expect(page.getByLabel('Customer', { exact: true })).toHaveText(new RegExp(escape(customerName)));
  await expect(page.getByLabel('Posting date')).toHaveValue(today);
  await fillLine(page, 1, 'Consulting', '3', '100');
  await page.getByRole('button', { name: /Add line/ }).click();
  await fillLine(page, 2, 'Travel', '1', '50');
  await page.getByLabel('Description, line 1').focus();
  await page.getByLabel('Description, line 1').blur();

  const preview = page.getByRole('complementary', { name: /Simulation/ });
  await expect(preview.locator('.preview-number')).toContainText(/Number: SI-\d+ \(preview, not drawn\)/);
  const previewNo = (await preview.locator('.preview-number strong').textContent())!.trim();
  // U4: the designed layout's totals. Soft, so a missing totals block is reported without hiding the rest.
  const totals = preview.getByRole('region', { name: 'Totals' });
  await expect.soft(totals, 'U4: the designed invoice layout shows Net, VAT and Total in the simulation').toContainText(/Net \(EUR\)\s*350\.00/);
  await expect.soft(totals).toContainText(/VAT \(EUR\)\s*84\.00/);
  await expect.soft(totals).toContainText(/Total \(EUR\)\s*434\.00/);
  const simulated = preview.getByRole('table').filter({ hasText: '2410' });
  await expect(journalRow(simulated, '1200').getByRole('cell').nth(2)).toHaveText('434.00');
  await expect(journalRow(simulated, '3000').getByRole('cell').nth(3)).toHaveText('350.00');
  await expect(journalRow(simulated, '2410').getByRole('cell').nth(3)).toHaveText('84.00');
  await expect(journalRow(simulated, '2410').getByRole('cell').nth(1)).toHaveText(`${previewNo} Standardmäär 24%`);
  // ADR 0009 item 4: every line has a text from data — the customer on the receivable, the product posting
  // group's description on the revenue — and never the line descriptions typed on the invoice.
  await expect(journalRow(simulated, '1200').getByRole('cell').nth(1)).toHaveText(`${previewNo} ${customerName}`);
  await expect(journalRow(simulated, '3000').getByRole('cell').nth(1)).toHaveText(`${previewNo} Teenused`);
  await shot('invoice-simulate', true);

  // ---- V1: post; the number drawn is the one previewed ---------------------------------------------------
  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  // ui-polish U50: posting lands on the posted invoice with "Posted {number}" (no result page).
  await expect(page).toHaveURL(/\/records\/sales-invoice\/[^/]+$/);
  const invoiceNo = decodeURIComponent(new URL(page.url()).pathname.split('/').pop()!);
  expect(invoiceNo, 'V2: the next real invoice gets the number simulate previewed').toBe(previewNo);
  await expect(page.getByRole('status').filter({ hasText: `Posted ${invoiceNo}` })).toBeVisible();

  // ---- U5, E2: the posted invoice and its explainable amounts ------------------------------------------
  // [SCENARIO] V1: posted, due 14 days after the posting date (the customer's payment terms). U5: the total
  // explains to the posting, its command and who ran it; E2: the VAT line explains to the category, the 24%
  // rate from the dated rate table (valid from 1 Jul 2025) and the 350.00 base.
  await expect(page).toHaveURL(new RegExp(`/records/sales-invoice/${escape(invoiceNo)}$`));
  const invoiceUrl = page.url();
  await expect(page.getByRole('heading', { level: 1, name: invoiceNo })).toBeVisible();
  await expect(page.getByText('Posted', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Credit', exact: true })).toBeVisible();
  await expect(page.getByText(tallinnDate(14)).first()).toBeVisible();
  await expect(page.getByRole('row', { name: /2410/ }).first()).toContainText(`${invoiceNo} Standardmäär 24%`);
  await expect(page.getByRole('row', { name: /^1200\b/ }).first()).toContainText(`${invoiceNo} ${customerName}`);
  await expect(page.getByRole('row', { name: /^3000\b/ }).first()).toContainText(`${invoiceNo} Teenused`);
  await shot('invoice-record', true);

  await page.getByRole('button', { name: /^Explain Total: 434\.00/ }).click();
  let dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('Post sales invoice');
  await expect(dialog).toContainText(invoiceNo);
  await expect(dialog).toContainText('By');
  // ADR 0009 item 1: the person by name, not by id.
  await expect(dialog).toContainText('Dev Accountant');
  await expect(dialog).not.toContainText(ACCOUNTANT_PERSON);
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  await page.getByRole('button', { name: /^Explain account 2410/ }).first().click();
  dialog = page.getByRole('dialog', { name: 'Explain' });
  const facts = dialog.getByRole('table', { name: 'How this line was made' });
  await expect(facts.getByRole('row', { name: /Tax category\s+STANDARD/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Tax rate \(%\)\s+24\b/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Rate valid from\s+2025-07-01/ })).toBeVisible();
  await expect(facts.getByRole('row', { name: /Tax base\s+350\.00/ })).toBeVisible();
  await shot('explain-vat-line');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  // ---- E1 (before the credit): the customer's balance explains to the invoice --------------------------
  await page.goto(customerUrl);
  await page.getByRole('button', { name: /^Explain Balance: 434\.00/ }).click();
  dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(dialog).toContainText('Post sales invoice');
  await expect(linkOrButton(dialog, invoiceNo).first()).toBeVisible();
  await shot('explain-balance');
  await page.keyboard.press('Escape');

  // ---- U6, V4: credit the invoice in full ----------------------------------------------------------------
  // [SCENARIO] V4: correction by reversal. The credit memo for the invoice in full reverses every line
  // (1200 credit 434.00, 3000 debit 350.00, 2410 debit 84.00), is shown before it is posted, links to the
  // invoice, marks it credited and brings the customer's balance back to 0.00.
  await page.goto(invoiceUrl);
  await page.getByRole('button', { name: 'Credit', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/sales-invoice/${escape(invoiceNo)}/do/sales\\.post-credit-memo$`));
  await expect(page.getByRole('heading', { level: 1, name: 'Credit memo' })).toBeVisible();
  const memoPreview = page.getByRole('complementary', { name: /Simulation/ });
  await expect(memoPreview.locator('.preview-number')).toContainText(/SC-\d+ \(preview, not drawn\)/);
  const reversed = memoPreview.getByRole('table').filter({ hasText: '2410' });
  await expect(journalRow(reversed, '1200').getByRole('cell').nth(3)).toHaveText('434.00');
  await expect(journalRow(reversed, '3000').getByRole('cell').nth(2)).toHaveText('350.00');
  await expect(journalRow(reversed, '2410').getByRole('cell').nth(2)).toHaveText('84.00');
  await shot('credit-memo', true);

  await page.getByLabel('Reason').fill('Goods returned'); // a credit memo needs its reason (#368, PV52)
  await page.getByRole('button', { name: 'Post credit memo' }).click();
  // ui-polish U50: the credit memo lands on the credit memo.
  await expect(page).toHaveURL(/\/records\/sales-credit-memo\/[^/]+$/);
  const memoNo = decodeURIComponent(new URL(page.url()).pathname.split('/').pop()!);
  expect(memoNo).toMatch(/^SC-\d+$/);
  await expect(page.getByRole('status').filter({ hasText: `Posted ${memoNo}` })).toBeVisible();

  await page.goto(invoiceUrl);
  await expect(page.getByRole('heading', { level: 1, name: invoiceNo })).toBeVisible();
  await expect(page.getByText('Credited', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Credit', exact: true })).toHaveCount(0);
  await expect(page.getByRole('row', { name: new RegExp(escape(memoNo)) })).toBeVisible();

  // E1: SI and SC, each with its command.
  await page.goto(customerUrl);
  await page.getByRole('button', { name: /^Explain Balance: 0\.00/ }).click();
  dialog = page.getByRole('dialog', { name: 'Explain' });
  await expect(linkOrButton(dialog, invoiceNo).first()).toBeVisible();
  await expect(linkOrButton(dialog, memoNo).first()).toBeVisible();
  await expect(dialog).toContainText('Post sales invoice');
  await expect(dialog).toContainText('Post credit memo');
  await page.keyboard.press('Escape');

  // ---- C2, U3: an edit shows in History next to the creation -----------------------------------------
  // [SCENARIO] C2: changing the customer makes a new version; History lists who changed what with which command,
  // before and after, alongside the creation.
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue(customerName);
  await page.getByLabel('Payment terms (days)').fill('21');
  await page.getByRole('button', { name: 'Change customer' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^Saved\b/ })).toBeVisible(); // ui-polish U51: lands on the record

  await page.goto(customerUrl);
  await page.getByRole('tablist', { name: 'Record sections' }).getByRole('tab', { name: 'History' }).click();
  await expect(page.getByRole('row').filter({ hasText: 'Create customer' }).first()).toBeVisible();
  const edit = page.getByRole('row', { name: /Payment terms \(days\): 14 → 21/ });
  await expect(edit).toBeVisible();
  await expect(edit).toContainText('Change customer');
  // History names the person and shows only what the record shows: the version is its own column
  // (slice-1-hardening H16), never a changed field.
  await expect(edit).toContainText('Dev Accountant');
  await expect(edit.getByRole('cell').first()).toHaveText(/^\d+$/);
  await expect(edit).not.toContainText('Version:');
  await shot('customer-history', true);
});

test('U7: an invoice dated outside the open fiscal year is refused on the posting date', async ({ page }) => {
  // [SCENARIO] U7/K8: only the current year is open in the demo company, so 1 Jun 2019 has no open period. The
  // refusal is the kernel's typed period error, shown on the Posting date field, and simulate says it would be
  // refused before the person posts.
  await signInUi(page, 'accountant@dev');
  // From the seeded customer's record, so this refusal does not depend on the designed invoice view (U4).
  await openSection(page, 'Sales'); // RN60 (#365)
  await page.getByRole('link', { name: 'Customers' }).click();
  // ADR 0009 item 10: the list offers its create command.
  await expect(page.getByRole('link', { name: 'Create customer' })).toBeVisible();
  await page.getByRole('gridcell', { name: 'Saare Kala OÜ' }).click();
  await page.getByRole('button', { name: 'New sales invoice' }).click();
  await expect(page.getByLabel('Customer', { exact: true })).toHaveText(/Saare Kala OÜ/);
  await page.getByLabel('Posting date').fill('1.6.2019');
  await fillLine(page, 1, 'Consulting', '1', '100');
  await page.getByLabel('Description, line 1').focus();
  await page.getByLabel('Description, line 1').blur();

  await expect(page.getByRole('complementary', { name: /Simulation/ }).getByText('Would be refused')).toBeVisible();
  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  const postingDate = page.getByLabel('Posting date');
  await expect(postingDate).toHaveAttribute('aria-invalid', 'true');
  await expect(postingDate).toHaveAccessibleDescription(/period\.not-open/);
  await expect(page.getByText('Done', { exact: true })).toHaveCount(0);
});

test('F1, F4: Sign out ends the token service session too: the next Sign in asks who you are', async ({ page }) => {
  // [SCENARIO] form-usability F1, F4 (#235): Sign out did nothing visible ("No end session endpoint"), and on a
  // shared computer the next Sign in got in without a password because the token service's session was still
  // there. Now the browser goes through /connect/endsession and comes back to Sign in.
  await signInUi(page, 'accountant@dev');
  await page.getByRole('button', { name: /^User:/ }).click();
  await page.getByRole('menuitem', { name: 'Sign out' }).click();

  await expect(page.getByRole('heading', { name: 'Sign in to New Day' })).toBeVisible();
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  // The token service asks again: its sign-in page, not a silent return to the app.
  await expect(page.getByRole('button', { name: /accountant@dev/ })).toBeVisible();
});

test('I3 over REST: the accountant is refused period.reopen, naming the setup.admin scope', async ({ browser, request }) => {
  // [SCENARIO] ADR 0008 item 12 / I3: period.reopen is on REST because period.closed suggests it, but reopening a
  // period rewrites what was closed, so it needs setup.admin; the accountant's refusal names that scope.
  const { server } = servers();
  const token = await webToken(browser, request);
  const year = tallinnDate().slice(0, 4);

  const response = await request.post(`${server}/commands/period.reopen`, {
    headers: rest(token),
    data: JSON.stringify({ commandId: randomUUID(), start: `${year}-10-01` }),
  });

  expect(response.status(), await response.text()).toBe(403);
  const body = (await response.json()) as { errors: { code: string; rule?: string | null }[] };
  expect(body.errors[0]!.code).toBe('auth.missing-scope');
  expect(body.errors[0]!.rule).toBe('setup.admin');
});

test('M2, M3: Claude over MCP simulates, then posts an invoice; the audit names the agent and the accountant', async ({ browser, request }) => {
  const { server } = servers();
  const web = await webToken(browser, request);
  const customers = (await (await request.get(`${server}/queries/customer.list`, { headers: rest(web) })).json()) as { id: string; name: string }[];
  const customer = customers.find((c) => c.name === 'Põhja Puit OÜ');
  expect(customer, 'the seeded customer Põhja Puit OÜ must be listed').toBeTruthy();
  const invoicesOf = async () =>
    ((await (await request.get(`${server}/queries/sales.invoice-list?customerId=${customer!.id}`, { headers: rest(web) })).json()) as unknown[]).length;
  const input = () => ({
    commandId: randomUUID(),
    customerId: customer!.id,
    postingDate: tallinnDate(),
    lines: [{ description: 'Consulting', quantity: 2, unitPrice: 80, productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
  });

  const agent = await mcpToken(browser, request);

  // [SCENARIO] I4: the agent sees the commands the accountant's scopes allow plus simulate and explain, and not
  // period.reopen (setup.admin, which the accountant does not have).
  const listed = await mcp(request, agent, 'tools/list', {});
  const tools = (listed.result?.tools ?? []).map((t) => t.name);
  expect(tools).toEqual(expect.arrayContaining(['sales_post_invoice', 'simulate', 'explain']));
  expect(tools).not.toContain('period_reopen');

  // [SCENARIO] M2: "2 hours of consulting at 80 €" simulates to 160.00 revenue + 38.40 VAT = 198.40 receivable,
  // under a previewed number; nothing is written.
  const before = await invoicesOf();
  // An agent always gives a reason (provenance-and-activity-log section 2, #368).
  const reason = 'Invoice the 2 hours of consulting the customer confirmed';
  const plan = await callTool(request, agent, 'simulate', { steps: [{ command: 'sales.post-invoice', input: input() }], provenance: { reason } });
  expect(String(plan.mode).toLowerCase()).toBe('simulate');
  expect(plan.committed).toBe(false);
  const lines = (plan.steps[0].journalEntries[0].lines as { account: string; amount: number }[]).map((l) => [l.account, l.amount]);
  expect(lines).toEqual([
    ['1200', 198.4],
    ['3000', -160],
    ['2410', -38.4],
  ]);
  expect(plan.steps[0].numbers[0].value).toMatch(/^SI-\d+$/);
  expect(await invoicesOf(), 'M2: a simulation writes nothing').toBe(before);

  // [SCENARIO] M3: executing it posts the invoice; explain (over MCP and REST) records that the MCP agent principal
  // ran the command for accountant@dev; the agent itself is shown no free text (PV61), the accountant's activity log
  // shows the agent's reason (PV70).
  const command = input();
  const posted = await callTool(request, agent, 'sales_post_invoice', { ...command, provenance: { reason } });
  expect(posted.committed).toBe(true);
  const invoiceNo = posted.steps[0].numbers[0].value as string;
  expect(invoiceNo).toMatch(/^SI-\d+$/);
  expect(await invoicesOf()).toBe(before + 1);

  const explained = await callTool(request, agent, 'explain', { kind: 'document', documentNo: invoiceNo });
  const trace = explained.entries[0].command;
  expect(trace.actor).toEqual({ kind: 'agent', id: MCP_AGENT });
  expect(trace.onBehalfOf).toEqual({ kind: 'person', id: ACCOUNTANT_PERSON });
  expect(trace.reason).toBeNull();

  const response = await request.post(`${server}/explain`, {
    headers: rest(web),
    data: JSON.stringify({ target: { kind: 'document', documentNo: invoiceNo } }),
  });
  expect(response.ok(), await response.text()).toBe(true);
  const audit = ((await response.json()) as { entries: { command: { actor: unknown; onBehalfOf: unknown } }[] }).entries[0]!.command;
  expect(audit.actor).toEqual({ kind: 'agent', id: MCP_AGENT });
  expect(audit.onBehalfOf).toEqual({ kind: 'person', id: ACCOUNTANT_PERSON });

  // PV70: the accountant's activity log lists the agent's command with its reason.
  const log = await request.get(`${server}/queries/activity.list?actorKind=agent&command=sales.post-invoice&limit=500`, { headers: rest(web) });
  expect(log.ok(), await log.text()).toBe(true);
  const row = ((await log.json()) as { id: string; actorId: string; onBehalfOfId: string; reason: string | null }[]).find((r) => r.id === command.commandId);
  expect(row, 'the activity log lists the posted invoice command').toBeTruthy();
  expect(row).toMatchObject({ actorId: MCP_AGENT, onBehalfOfId: ACCOUNTANT_PERSON, reason });

  // ADR 0009 item 1: the web app names that agent "Agent · MCP client for Dev Accountant".
  const principal = await request.get(`${server}/principals/${MCP_AGENT}`, { headers: rest(web) });
  expect(principal.ok(), await principal.text()).toBe(true);
  expect(await principal.json()).toMatchObject({
    id: MCP_AGENT,
    kind: 'agent',
    name: 'MCP client',
    onBehalfOf: { id: ACCOUNTANT_PERSON, kind: 'person', name: 'Dev Accountant', email: 'accountant@dev' },
  });
});
