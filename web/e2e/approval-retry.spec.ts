import { randomUUID } from 'node:crypto';
import { expect, test, type Page, type Response } from '@playwright/test';

// #812, review of #871: the generic form after a hold, end to end on the mock API, which keeps a command id with its
// payload and decides approvals as the kernel does (mock/approvals.test.ts). Pressing the button again unchanged asks
// about the same approval; after an edit it is a new request, and the form says the earlier one still waits; after a
// rejection by another person the next press shows the refusal and the one after is a new request; after an approval
// the press is answered with the commit, and the form lands on the customer.

test.use({ timezoneId: 'Europe/Tallinn' });

const ADMIN = { Authorization: 'Bearer dev:admin@dev' };
const ACCOUNTANT = { Authorization: 'Bearer dev:accountant@dev' };
const JSON_FOR_DEMO = { 'X-Company-Id': 'demo', 'Content-Type': 'application/json' };

async function post(page: Page, path: string, as: Record<string, string>, data: Record<string, unknown>) {
  const response = await page.request.post(`/api${path}`, { headers: { ...as, ...JSON_FOR_DEMO }, data });
  const text = await response.text();
  expect(response.ok(), `${path} must be accepted: ${text}`).toBe(true);
}

async function signIn(page: Page) {
  await page.goto('/');
  await expect(page).toHaveURL(/\/signin$/);
  await page.getByRole('button', { name: /admin@dev/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
}

/** The approval id of the next execute answer of customer.create (the server's wire form or the client's). */
async function nextApproval(page: Page, press: () => Promise<void>): Promise<string> {
  const answer: Promise<Response> = page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/commands/customer.create');
  await press();
  const text = await (await answer).text();
  const body = JSON.parse(text) as { approvalId?: string | null; policy?: { approvalId?: string | null } | null };
  const approvalId = body.policy?.approvalId ?? body.approvalId;
  expect(typeof approvalId === 'string' && approvalId.length > 0, `the answer waits for an approval: ${text}`).toBe(true);
  return approvalId!;
}

const queueRows = (page: Page) => page.getByRole('row').filter({ has: page.getByRole('cell', { name: 'Create customer', exact: true }) });

test.beforeEach(async ({ page }) => {
  await page.request.post('/api/__reset', { headers: ADMIN });
  await page.addInitScript(() => {
    if (window.localStorage.getItem('newday.locale') === null) window.localStorage.setItem('newday.locale', 'en');
  });
  await post(page, '/commands/policy.update', ADMIN, {
    commandId: randomUUID(),
    rules: [{ code: 'hold-customers', actorKind: 'person', command: 'customer.create', level: 'approval-required' }],
  });
  await signIn(page);
  await page.goto('/commands/customer.create');
  await page.getByLabel('Name', { exact: true }).fill('Läänemere Kala OÜ');
  await page.getByRole('combobox', { name: 'Posting group' }).fill('DOM');
  await page.getByRole('option', { name: /DOMESTIC/ }).click();
});

const create = (page: Page) => () => page.getByRole('button', { name: 'Create customer' }).click();

test('#812 pressed again unchanged: the same approval; edited: a new request, and the form says the earlier one still waits', async ({ page }) => {
  const first = await nextApproval(page, create(page));
  await expect(page.getByText(/Waiting for approval/).first()).toBeVisible();

  expect(await nextApproval(page, create(page)), 'the same payload asks about the same approval').toBe(first);

  await page.getByLabel('Name', { exact: true }).fill('Läänemere Kala AS');
  await expect(page.getByText('What you sent earlier still waits for approval; the changes since are not part of it.')).toBeVisible();
  const second = await nextApproval(page, create(page));
  expect(second).not.toBe(first);
  await expect(page.getByText(/What you sent before the last change still waits for approval too\./)).toBeVisible();

  await page.getByRole('link', { name: 'Open the queue' }).first().click();
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible();
  await expect(queueRows(page), 'two requests: the first and the edited one').toHaveCount(2);
});

test('#812 rejected by another person: the next press shows the refusal, the one after is a new request', async ({ page }) => {
  const first = await nextApproval(page, create(page));
  await post(page, '/commands/approval.reject', ACCOUNTANT, { commandId: randomUUID(), approvalId: first, reason: 'incorrect', note: null });

  await create(page)();
  await expect(page.getByText(/rejected/).first()).toBeVisible();
  await expect(page.getByText(/Waiting for approval/)).toHaveCount(0);

  const second = await nextApproval(page, create(page));
  expect(second).not.toBe(first);
});

test('#812 approved by another person: pressed again, the commit is the answer and the form lands on the customer', async ({ page }) => {
  const first = await nextApproval(page, create(page));
  await post(page, '/commands/approval.approve', ACCOUNTANT, { commandId: randomUUID(), approvalId: first });

  await create(page)();

  await expect(page).toHaveURL(/\/records\/customer\/[^/]+$/);
  await expect(page.getByText('Läänemere Kala OÜ').first()).toBeVisible();
});
