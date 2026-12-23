import { randomUUID } from 'node:crypto';
import { expect, test, type APIRequestContext } from '@playwright/test';
import { callTool, mcpToken, rest, servers, signInUi, tallinnDate, unique, useEnglish, webToken } from './support';

// docs/specs/approval-review-card.md (#116) on the real stack. The unit tests of the card run over a stand-in for the server;
// here every module that takes part in posting an invoice adds what it really adds, and one press must still approve. The test
// makes its own customer.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

async function command(request: APIRequestContext, token: string, name: string, input: Record<string, unknown>) {
  const response = await request.post(`${servers().server}/commands/${name}`, { headers: rest(token), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
  expect(response.ok(), `${name} must commit; got ${response.status()}: ${await response.text()}`).toBe(true);
  return (await response.json()) as { steps: { numbers: { value: string }[] }[] };
}

const setPolicy = (request: APIRequestContext, token: string, rules: object[]) =>
  command(request, token, 'policy.update', { rules, provenance: { reason: 'The acceptance test of the approval card' } });

/** The token of whoever gave the company a rule. The seed has none, and the other tests need it so. */
let ruledBy: string | undefined;

// Here, and with requests of its own: so the rule goes also when the test took too long, and what failed first is told.
test.afterEach(async ({ playwright }) => {
  if (ruledBy === undefined) return;
  const request = await playwright.request.newContext();
  try {
    await setPolicy(request, ruledBy, []);
  } finally {
    await request.dispose();
  }
});

test('RV43: one press approves the invoice an agent asked for, though another invoice took the number that was shown', async ({ page, browser, request }) => {
  const token = await webToken(browser, request, 'admin@dev', 'openid setup.admin customer.write sales.post');
  const list = async <Row>(query: string) => {
    const response = await request.get(`${servers().server}/queries/${query}`, { headers: rest(token) });
    expect(response.ok(), await response.text()).toBe(true);
    return (await response.json()) as Row[];
  };

  const customerId = randomUUID();
  await command(request, token, 'customer.create', { customerId, name: unique('Approval OÜ'), postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  const invoice = (unitPrice: number) => ({
    customerId,
    postingDate: tallinnDate(),
    lines: [{ description: 'Consulting', quantity: 1, unitPrice, productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
  });

  ruledBy = token;
  await setPolicy(request, token, [{ code: 'agent-invoices', actorKind: 'agent', command: 'sales.post-invoice', level: 'approval-required' }]);
  // slice1.spec.ts checks that the server asks for the consent to its scopes, so this agent gets fewer.
  const asked = await callTool(request, await mcpToken(browser, request, 'openid sales.post'), 'sales_post_invoice', {
    commandId: randomUUID(),
    ...invoice(160),
    provenance: { reason: 'Invoice the consulting the customer confirmed' },
  });
  expect(asked.committed).toBe(false);

  await useEnglish(page);
  await signInUi(page, 'admin@dev');
  await page.locator(`a[href="/approvals/${asked.policy.approvalId as string}"]`).click();
  const effect = page.getByRole('region', { name: 'What happens if you approve' });
  const approve = page.getByRole('button', { name: 'Approve', exact: true });
  await expect(approve).toBeEnabled({ timeout: 30_000 });
  await expect(effect).toContainText('Document numbers and their payment references may differ');
  const shown = /SI-\d+/.exec(await effect.innerText())![0];
  await effect.getByRole('button', { name: /Open item opened/ }).click();
  const reference = await effect.locator('.record-field').filter({ hasText: /^Payment reference/ }).locator('dd').innerText();
  expect(reference).toMatch(/\d/);

  // A person posts another invoice meanwhile, and that one gets the number.
  expect((await command(request, token, 'sales.post-invoice', invoice(100))).steps[0]!.numbers[0]!.value).toBe(shown);

  await approve.click();
  await expect(page.locator('.home-queue .notice-success')).toContainText('Approved: Post sales invoice.');
  const next = `SI-${Number(shown.slice(3)) + 1}`;
  const invoices = await list<{ number: string; total: number }>(`sales.invoice-list?customerId=${customerId}`);
  expect(Object.fromEntries(invoices.map(({ number, total }) => [number, total]))).toEqual({ [shown]: 124, [next]: 198.4 });
  const items = await list<{ number: string; paymentReference: string | null }>(`open-item.list?partyId=${customerId}`);
  expect(Object.fromEntries(items.map((item) => [item.number, item.paymentReference]))).toEqual({ [shown]: reference, [next]: expect.stringMatching(/\d/) });
  expect(items.find(({ number }) => number === next)!.paymentReference, 'the next number has a reference of its own').not.toBe(reference);
});
