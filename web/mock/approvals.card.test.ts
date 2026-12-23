import type { CommandPayload } from '../src/api/client.ts';
import { HttpApiClient } from '../src/api/http.ts';
import { MockServer } from './handlers.ts';

// #116 (docs/specs/approval-review-card.md, A2): the mock answers the card's read and the simulation of an approval in the
// server's wire form, so the page can be looked at and tested in a browser without the server (RV74). Asked through the
// web's own client.

const clientOf = (server: MockServer, user: string) =>
  new HttpApiClient({
    baseUrl: '',
    getToken: async () => `dev:${user}`,
    fetch: async (url, init) => {
      const headers = Object.fromEntries([...new Headers(init?.headers)].map(([name, value]) => [name.toLowerCase(), value]));
      const { status, body } = server.handle({ method: init?.method ?? 'GET', url: String(url), headers, body: String(init?.body ?? '') });
      return new Response(body === null ? null : JSON.stringify(body), { status });
    },
  });

const APPROVE = 'cccccccc-0000-4000-8000-0000000000a1';
const INVOICE = 'cccccccc-0000-4000-8000-000000000001';

/** The intake agent asks to post an invoice; the rule for agents holds it. */
async function asked() {
  const server = new MockServer();
  const admin = clientOf(server, 'admin@dev');
  await admin.execute('policy.update', { commandId: crypto.randomUUID(), rules: [{ code: 'agent-invoices', actorKind: 'agent', command: 'sales.post-invoice', level: 'approval-required' }] }, 'demo');
  const invoice: CommandPayload = {
    commandId: INVOICE,
    customerId: 'cust-1',
    postingDate: '2026-11-05',
    lines: [{ description: 'Monthly fee', quantity: '1', unitPrice: '100', productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
    provenance: { reason: 'Monthly fee for November', sources: [{ kind: 'customer', id: 'cust-1', label: 'The customer' }] },
  };
  const { approvalId } = await clientOf(server, 'intake').execute('sales.post-invoice', invoice, 'demo');
  return { server, admin, approvalId: approvalId! };
}

it('reads a request of an agent, for the person it acts for and for another', async () => {
  const { server, admin, approvalId } = await asked();

  const request = (await admin.getApproval(approvalId, 'demo'))!;
  expect(request).toMatchObject({
    status: 'pending',
    labels: { en: 'Post sales invoice' },
    requestedBy: { kind: 'agent', id: 'intake' },
    onBehalfOf: { kind: 'person', id: 'accountant@dev' },
    own: false,
    policy: { rule: 'agent-invoices' },
    reason: 'Monthly fee for November',
    sources: [{ kind: 'customer', id: 'cust-1', label: 'The customer' }],
  });
  // As stored: every member, numbers as numbers, and the reason beside it.
  expect(request.steps[0]!.input).toMatchObject({ customerId: 'cust-1', dueDate: null, lines: [{ quantity: 1, unitPrice: 100 }] });
  expect(request.steps[0]!.input).not.toHaveProperty('provenance');

  expect((await clientOf(server, 'accountant@dev').getApproval(approvalId, 'demo'))!.own).toBe(true);
  expect(await admin.getApproval(approvalId, 'naidis')).toBeNull();
  expect((await admin.listQueue('demo'))[0]).toMatchObject({ id: approvalId, kind: 'approval', labels: { en: 'Post sales invoice' }, actor: { kind: 'agent', name: 'intake' } });
});

it('keeps apart what a change of a customer leaves out and what it clears, as the server stores it', async () => {
  const { server, admin } = await asked();
  await admin.execute('policy.update', { commandId: crypto.randomUUID(), rules: [{ code: 'agent-terms', actorKind: 'agent', command: 'customer.update', level: 'approval-required' }] }, 'demo');
  // As an agent writes it: one field changed, one cleared, the others left out.
  const headers = { authorization: 'Bearer dev:intake', 'x-company-id': 'demo' };
  const change = { commandId: crypto.randomUUID(), customerId: 'cust-1', paymentTermsDays: 30, vatNumber: null };
  const { body } = server.handle({ method: 'POST', url: '/commands/customer.update', headers, body: JSON.stringify(change) });

  const { input } = (await admin.getApproval((body as { policy: { approvalId: string } }).policy.approvalId, 'demo'))!.steps[0]!;
  expect(input).toMatchObject({ paymentTermsDays: 30, vatNumber: null, name: null });
  expect(input).not.toHaveProperty('registrationNumber');
});

it('simulates an approval as its own step and those of what was asked, and approves what it showed', async () => {
  const { server, admin, approvalId } = await asked();

  const { result, steps } = await admin.simulateApproval({ approvalId, commandId: APPROVE }, 'demo');
  expect(result.status).toBe('simulated');
  expect(steps.map((s) => s.command)).toEqual(['approval.approve', 'sales.post-invoice']);
  expect(steps[0]!.events[0]!.data).toEqual({ approvalId, approver: { kind: 'person', id: 'admin@dev' } });
  const step = steps[1];
  expect(step).toMatchObject({ commandId: INVOICE, numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }], events: [{ type: 'sales.invoice-posted', data: { total: 124 } }] });
  expect(step!.journalEntries).toMatchObject([{ postingDate: '2026-11-05', documentNo: 'SI-1', currency: 'EUR', lines: [{ account: '1200', amount: 124 }, { account: '3000', amount: -100 }, { account: '2410', amount: -24 }] }]);

  const accountant = clientOf(server, 'accountant@dev');
  expect((await accountant.simulateApproval({ approvalId, commandId: APPROVE }, 'demo')).result.errors.map((e) => e.code)).toEqual(['approval.self-approval']);
  expect((await clientOf(server, 'intake').execute('approval.approve', { commandId: APPROVE, approvalId }, 'demo')).errors.map((e) => e.code)).toEqual(['approval.person-required']);

  const approved = await admin.execute('approval.approve', { commandId: APPROVE, approvalId }, 'demo');
  expect(approved).toMatchObject({ status: 'committed', alsoRan: ['sales.post-invoice'], numbers: [{ number: 'SI-1', preview: false }] });
  expect(await admin.getApproval(approvalId, 'demo')).toMatchObject({ status: 'approved', decidedBy: { kind: 'person', id: 'admin@dev' } });
  // Under the same id again: what was kept, and nothing runs twice.
  expect((await admin.simulateApproval({ approvalId, commandId: APPROVE }, 'demo')).result).toMatchObject({ status: 'simulated', duplicate: true });
  expect(await admin.execute('approval.approve', { commandId: APPROVE, approvalId }, 'demo')).toMatchObject({ status: 'committed', duplicate: true });
  expect(await admin.query('sales.invoice-list', 'demo')).toHaveLength(1);
});

it('lets nobody approve what they may not do themselves, with a refusal for each such command, and lets them reject it', async () => {
  const { server, admin } = await asked();
  const rules = ['company.archive', 'company.unarchive'].map((command) => ({ code: command, actorKind: 'person', command, level: 'approval-required' }));
  await admin.execute('policy.update', { commandId: crypto.randomUUID(), rules }, 'demo');
  const steps = ['company.archive', 'company.unarchive', 'company.archive'].map((command) => ({ command, input: { commandId: crypto.randomUUID() } }));
  const headers = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo' };
  const { body } = server.handle({ method: 'POST', url: '/plans', headers, body: JSON.stringify({ planId: crypto.randomUUID(), steps }) });
  const { approvalId } = (body as { policy: { approvalId: string } }).policy;

  const accountant = clientOf(server, 'accountant@dev');
  const missing = ['company.archive', 'company.unarchive'].map((command) => ({ code: 'auth.missing-scope', args: { command, scope: 'setup.admin' } }));
  expect((await accountant.simulateApproval({ approvalId, commandId: APPROVE }, 'demo')).result).toMatchObject({ status: 'refused', gatewayStatus: 403, errors: missing });
  expect(await accountant.execute('approval.approve', { commandId: APPROVE, approvalId }, 'demo')).toMatchObject({ status: 'refused', gatewayStatus: 403, errors: missing });
  expect(await accountant.execute('approval.reject', { commandId: crypto.randomUUID(), approvalId, reason: 'duplicate' }, 'demo')).toMatchObject({ status: 'committed' });
});

it('keeps who rejected a request, why and with which note', async () => {
  const { admin, approvalId } = await asked();
  await admin.execute('approval.reject', { commandId: crypto.randomUUID(), approvalId, reason: 'duplicate', note: 'See SI-7' }, 'demo');
  expect(await admin.getApproval(approvalId, 'demo')).toMatchObject({ status: 'rejected', decidedBy: { id: 'admin@dev' }, rejectionReason: 'duplicate', note: 'See SI-7' });
  expect((await admin.listQueue('demo')).map((item) => item.id)).not.toContain(approvalId);
});
