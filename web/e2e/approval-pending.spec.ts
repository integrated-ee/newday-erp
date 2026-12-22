import { randomUUID } from 'node:crypto';
import { expect, test, type Page, type Response } from '@playwright/test';

// #812 end to end on the mock API (npm run test:e2e): a policy rule holds a person's command for approval
// (docs/specs/slice-4/policy-engine.md decision 5: the result has committed false, the proposal and policy.approvalId;
// PE24 a person's command under (person, command, approval-required); PE57 the REST answer; PE58 the queue item, whose id
// is the approval id). The generic form, the sales invoice form and the annual report page must say "Waiting for
// approval" with a link to the approval, stay where they are with what was entered, and nothing may exist afterwards.
//
// The rule is set the way a person or agent sets it: `policy.update` over the API (setup.admin). The mock must answer a
// held command as the server does (committed false, succeeded true, the proposal's steps, policy.level
// approval-required and an approvalId) and list it in GET /queue (status waiting, titled with the command's label).

test.use({ timezoneId: 'Europe/Tallinn' });

const ADMIN = { Authorization: 'Bearer dev:admin@dev' };

async function resetMock(page: Page) {
  await page.request.post('/api/__reset', { headers: ADMIN });
}

/** Holds every person's `commands` in the demo company for approval (policy.update replaces the company's rules). */
async function holdForApproval(page: Page, commands: string[]) {
  const response = await page.request.post('/api/commands/policy.update', {
    headers: { ...ADMIN, 'X-Company-Id': 'demo', 'Content-Type': 'application/json' },
    data: { commandId: randomUUID(), rules: commands.map((command, i) => ({ code: `hold-${i + 1}`, actorKind: 'person', command, level: 'approval-required' })) },
  });
  const text = await response.text();
  expect(response.ok(), `policy.update must be accepted: ${text}`).toBe(true);
  expect(committedIn(JSON.parse(text) as Answer), `policy.update must commit: ${text}`).toBe(true);
}

/** An execute answer: the server's wire form (committed, policy) or the mock's client form (status, approvalId). */
interface Answer {
  committed?: boolean;
  status?: string;
  succeeded?: boolean;
  approvalId?: string | null;
  policy?: { level?: string; approvalId?: string | null } | null;
}

const committedIn = (answer: Answer) => answer.committed === true || answer.status === 'committed';

async function signIn(page: Page, user = 'admin@dev') {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: new RegExp(user) }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** The next answer of POST /api/commands/{name} (execute, not simulate). */
function executeAnswer(page: Page, name: string): Promise<Response> {
  return page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/commands/${name}`);
}

/**
 * The held answer (PE57): not committed, not refused, and an approval id. The mock may answer in the server's wire form
 * (committed false, policy.approvalId) or in the client's form (a status other than committed or refused, approvalId).
 */
async function approvalIdOf(answer: Promise<Response>): Promise<string> {
  const text = await (await answer).text();
  const body = JSON.parse(text) as Answer & { errors?: unknown[] };
  expect(committedIn(body), `a held command is not committed: ${text}`).toBe(false);
  expect(body.status === 'refused' || body.succeeded === false || (body.errors ?? []).length > 0, `a held command is not refused: ${text}`).toBe(false);
  const approvalId = body.policy?.approvalId ?? body.approvalId;
  expect(typeof approvalId === 'string' && approvalId.length > 0, `the answer carries the approval id: ${text}`).toBe(true);
  return approvalId!;
}

/** A link to the approval, wherever the page announces the result: the home queue, or one naming the approval id. */
const approvalLink = (page: Page, approvalId: string) => page.locator(`a[href*="${approvalId}"], a[href^="/#queue"], a[href^="/?"][href*="#queue"]`).first();

/**
 * The queue's row of the held command: its title is the command's label (as the server titles an approval, see
 * tests/NewDay.Contracts.Tests/ApprovalSurfaceTests.cs). Exact, because the mock's seeded agent proposal
 * "Proposal: create customer Saare Kala OÜ ..." also contains the words.
 */
const queueRow = (page: Page, commandLabel: string) => page.getByRole('row').filter({ has: page.getByRole('cell', { name: commandLabel, exact: true }) });

/** Follows the link and finds the held command in the queue, waiting. */
async function followToQueue(page: Page, approvalId: string, commandLabel: string) {
  await approvalLink(page, approvalId).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
  expect(new URL(page.url()).pathname).toBe('/');
  const item = queueRow(page, commandLabel);
  await expect(item).toHaveCount(1);
  await expect(item).toContainText('Waiting');
}

/** Picks the line's product posting group SERVICES and tax category STANDARD (as e2e/smoke.spec.ts does). */
async function pickLineCodes(page: Page, line = 1) {
  await page.getByRole('combobox', { name: `Product posting group, line ${line}` }).fill('SERV');
  await page.getByRole('option', { name: /SERVICES/ }).click();
  await page.getByRole('combobox', { name: `Tax category, line ${line}` }).fill('STAN');
  await page.getByRole('option', { name: /STANDARD/ }).click();
}

test.beforeEach(async ({ page }) => {
  await resetMock(page);
  await page.addInitScript(() => {
    if (window.localStorage.getItem('newday.locale') === null) window.localStorage.setItem('newday.locale', 'en');
  });
});

test('#812 the generic form: Create customer held for approval waits, links to the queue, and creates nothing', async ({ page }) => {
  await holdForApproval(page, ['customer.create']);
  await signIn(page);
  await page.goto('/commands/customer.create');
  const name = page.getByLabel('Name', { exact: true });
  await name.fill('Läänemere Kala OÜ');
  await page.getByRole('combobox', { name: 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();
  const formUrl = page.url();

  const answer = executeAnswer(page, 'customer.create');
  await page.getByRole('button', { name: 'Create customer' }).click();
  const approvalId = await approvalIdOf(answer);

  await expect(page.getByText(/Waiting for approval/).first()).toBeVisible();
  expect(page.url(), 'the page stays on the form: there is no customer to land on').toBe(formUrl);
  await expect(page.getByRole('status').filter({ hasText: 'Saved' })).toHaveCount(0);
  await expect(name, 'the form keeps what was entered').toHaveValue('Läänemere Kala OÜ');

  await followToQueue(page, approvalId, 'Create customer');

  // The sidebar's sections start collapsed, and the home page opens none.
  const main = page.getByRole('navigation', { name: 'Main' });
  await main.getByRole('button', { name: 'Sales', exact: true }).click();
  await main.getByRole('link', { name: 'Customers' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Customers' })).toBeVisible();
  await expect(page.getByRole('gridcell', { name: 'Põhja Puit OÜ' }), 'the list has loaded').toBeVisible();
  await expect(page.getByRole('gridcell', { name: 'Läänemere Kala OÜ' }), 'nothing was created').toHaveCount(0);
});

test('#812 the sales invoice form: Post held for approval waits on the form, links to the queue; SI-1 does not exist', async ({ page }) => {
  await holdForApproval(page, ['sales.post-invoice']);
  await signIn(page);
  await page.goto('/views/sales.invoice');
  await expect(page.getByRole('heading', { level: 1, name: 'New sales invoice' })).toBeVisible();
  await page.getByRole('combobox', { name: 'Customer' }).fill('Põhja');
  await page.getByRole('option', { name: /Põhja Puit OÜ/ }).click();
  await page.getByLabel('Posting date').fill('5.11.2026');
  await page.getByLabel('Description, line 1').fill('Consulting');
  await page.getByLabel('Quantity, line 1').fill('3');
  await page.getByLabel('Unit price, line 1').fill('100');
  await pickLineCodes(page);

  const answer = executeAnswer(page, 'sales.post-invoice');
  await page.getByRole('button', { name: 'Post sales invoice' }).click();
  const approvalId = await approvalIdOf(answer);

  await expect(page.getByText(/Waiting for approval/).first()).toBeVisible();
  await expect(page, 'no landing on an invoice that was not posted').toHaveURL(/\/views\/sales\.invoice$/);
  await expect(page.getByRole('status').filter({ hasText: /Posted SI-1/ })).toHaveCount(0);
  await expect(page.getByLabel('Description, line 1'), 'the lines stay').toHaveValue('Consulting');

  await followToQueue(page, approvalId, 'Post sales invoice');

  await page.goto('/records/sales-invoice/SI-1');
  await expect(page.getByText('This record does not exist.'), 'SI-1 was only proposed').toBeVisible();
});

test('#812 the annual report page: Record filing held for approval waits with a link; no filing is recorded', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2027-03-15T10:00:00Z'));
  await holdForApproval(page, ['annual-report.record-filing']);
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Main' });
  const finance = nav.getByRole('button', { name: 'Finance', exact: true });
  if ((await finance.getAttribute('aria-expanded')) !== 'true') await finance.click();
  await nav.getByRole('link', { name: 'Annual report', exact: true }).click();
  await expect(page).toHaveURL(/\/annual-report$/);

  // The report has an unmapped account (AR60); mapping it is not held, so the file can be recorded afterwards.
  await page.getByRole('listitem').filter({ hasText: /Account 1700 Equipment/ }).getByRole('button').click();
  await page.getByRole('combobox', { name: 'Line of account 1700' }).selectOption('RECEIVABLES');
  await page.getByRole('button', { name: 'Save mapping' }).click();
  const mapping = page.getByRole('dialog', { name: 'Save this mapping?' });
  await mapping.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(mapping).toBeHidden();
  await page.getByRole('tab', { name: 'Statements' }).click();
  await expect(page.getByRole('button', { name: 'Download', exact: true })).toBeEnabled();

  await page.getByRole('button', { name: 'Record filing' }).click();
  const filing = page.getByRole('dialog', { name: 'Record the filing?' });
  await filing.getByRole('checkbox', { name: "I uploaded this file to the registry's portal" }).check();
  const answer = executeAnswer(page, 'annual-report.record-filing');
  await filing.getByRole('button', { name: 'Record', exact: true }).click();
  const approvalId = await approvalIdOf(answer);

  await expect(page.getByText(/Waiting for approval/).first()).toBeVisible();
  await expect(page.getByText('Filing 1 is recorded.'), 'nothing was recorded').toHaveCount(0);
  await expect(approvalLink(page, approvalId)).toBeVisible();

  await page.reload();
  await expect(page.getByRole('button', { name: 'Record filing' })).toBeVisible();
  await expect(page.getByRole('table', { name: 'Filings' }), 'no filing exists').toHaveCount(0);

  await page.goto('/');
  const item = queueRow(page, 'Record annual report filing');
  await expect(item).toHaveCount(1);
  await expect(item).toContainText('Waiting');
});
