import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { callTool, mcpToken, rest, servers, signInUi, tallinnDate, unique, useEnglish, webToken } from './support';

// docs/specs/approval-review-card.md (#116) on the real stack. The unit tests of the card run over a stand-in for the server;
// here every module that takes part in posting an invoice adds what it really adds, and one press must still approve. The test
// makes its own customer and takes its rule out of the company's policy again.

test.use({ locale: 'en-GB', timezoneId: 'Europe/Tallinn', viewport: { width: 1440, height: 900 } });

test('RV43: one press approves the invoice an agent asked for, though another invoice took the number that was shown', async ({ page, browser, request }) => {
  const { server } = servers();
  const token = await webToken(browser, request, 'admin@dev', 'openid setup.admin customer.write sales.post');
  const command = async (name: string, input: Record<string, unknown>) => {
    const response = await request.post(`${server}/commands/${name}`, { headers: rest(token), data: JSON.stringify({ commandId: randomUUID(), ...input }) });
    expect(response.ok(), `${name} must commit; got ${response.status()}: ${await response.text()}`).toBe(true);
    return (await response.json()) as { steps: { numbers: { value: string }[] }[] };
  };
  const list = async <Row>(query: string) => {
    const response = await request.get(`${server}/queries/${query}`, { headers: rest(token) });
    expect(response.ok(), await response.text()).toBe(true);
    return (await response.json()) as Row[];
  };

  const customerId = randomUUID();
  await command('customer.create', { customerId, name: unique('Approval OÜ'), postingGroup: 'DOMESTIC', paymentTermsDays: 14, vatTreatment: 'domestic' });
  const invoice = (unitPrice: number) => ({
    customerId,
    postingDate: tallinnDate(),
    lines: [{ description: 'Consulting', quantity: 1, unitPrice, productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
  });

  const policy = (rules: object[]) => command('policy.update', { rules, provenance: { reason: 'The acceptance test of the approval card' } });
  await policy([{ code: 'agent-invoices', actorKind: 'agent', command: 'sales.post-invoice', level: 'approval-required' }]);
  try {
    const asked = await callTool(request, await mcpToken(browser, request), 'sales_post_invoice', {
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
    expect((await command('sales.post-invoice', invoice(100))).steps[0]!.numbers[0]!.value).toBe(shown);

    await approve.click();
    await expect(page.locator('.home-queue .notice-success')).toContainText('Approved: Post sales invoice.');
    const next = `SI-${Number(shown.slice(3)) + 1}`;
    const invoices = await list<{ number: string; total: number }>(`sales.invoice-list?customerId=${customerId}`);
    expect(Object.fromEntries(invoices.map(({ number, total }) => [number, total]))).toEqual({ [shown]: 124, [next]: 198.4 });
    const items = await list<{ number: string; paymentReference: string | null }>(`open-item.list?partyId=${customerId}`);
    expect(Object.fromEntries(items.map((item) => [item.number, item.paymentReference]))).toEqual({ [shown]: reference, [next]: expect.stringMatching(/\d/) });
    expect(items.find(({ number }) => number === next)!.paymentReference, 'the next number has a reference of its own').not.toBe(reference);
  } finally {
    await policy([]);
  }
});
