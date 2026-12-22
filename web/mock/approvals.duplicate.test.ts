import { adaptResult, parseJsonExact } from '../src/api/adapt.ts';
import type { CommandResult } from '../src/contracts/types.ts';
import { MockServer, type MockResponse } from './handlers.ts';

// #812, second review of #871 (minor 8): the mock says `duplicate` as the kernel does. A retry of what committed (a
// command, an approved one, a plan) is answered from what the server keeps, `duplicate: true`, a simulation of it too; a
// retry of what waits for approval answers the same approval and is no duplicate (the kernel's PlanPolicy.Retried keeps
// nothing yet, so its result says `Duplicate: false`). Bodies are read as the browser reads them.

const ADMIN = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo', 'content-type': 'application/json' };
const ACCOUNTANT = { ...ADMIN, authorization: 'Bearer dev:accountant@dev' };

let ids = 0;
const newId = () => `00000000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

function call(server: MockServer, url: string, body: unknown, headers: Record<string, string> = ADMIN): MockResponse {
  return server.handle({ method: 'POST', url, headers, body: JSON.stringify(body) });
}

/** The wire body's own `duplicate`, and the web's result of it. */
function answer(res: MockResponse, fallback: CommandResult['status'], commandId: string) {
  const wire = parseJsonExact(JSON.stringify(res.body ?? null)) as Record<string, unknown>;
  return { said: wire.duplicate, result: adaptResult(wire, fallback, commandId) };
}

const execute = (server: MockServer, command: string, payload: Record<string, unknown>, headers = ADMIN) =>
  answer(call(server, `/commands/${command}`, payload, headers), 'committed', String(payload.commandId));
const simulate = (server: MockServer, command: string, payload: Record<string, unknown>) =>
  answer(call(server, `/commands/${command}/simulate`, payload), 'simulated', String(payload.commandId));

function holdForApproval(server: MockServer, command: string) {
  expect(call(server, '/commands/policy.update', { commandId: newId(), rules: [{ code: 'hold', actorKind: 'person', command, level: 'approval-required' }] }).status).toBe(200);
}

const customer = () => ({ commandId: newId(), customerId: newId(), name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC' });

describe('#812 mock: duplicate as the kernel answers it', () => {
  it('a committed command: the first answer is no duplicate; its retry and its simulation are', () => {
    const server = new MockServer();
    const create = customer();

    const first = execute(server, 'customer.create', create);
    expect(first.result.status).toBe('committed');
    expect(first.result.duplicate).toBeUndefined();

    const retry = execute(server, 'customer.create', create);
    expect(retry.said).toBe(true);
    expect(retry.result).toMatchObject({ status: 'committed', duplicate: true });
    expect(simulate(server, 'customer.create', create).result).toMatchObject({ status: 'simulated', duplicate: true });
  });

  it('a held command: a retry while it waits answers the same approval and is no duplicate; once approved, the retry is', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const create = customer();
    const held = execute(server, 'customer.create', create);
    const approvalId = held.result.approvalId!;

    const waiting = execute(server, 'customer.create', create);
    expect(waiting.said).toBe(false);
    expect(waiting.result).toMatchObject({ status: 'pending-approval', approvalId });
    expect(waiting.result.duplicate).toBeUndefined();
    expect(simulate(server, 'customer.create', create).result.duplicate, 'nothing is kept while it waits').toBeUndefined();

    expect(execute(server, 'approval.approve', { commandId: newId(), approvalId }, ACCOUNTANT).result.status).toBe('committed');
    expect(execute(server, 'customer.create', create).result).toMatchObject({ status: 'committed', duplicate: true });
  });

  it('a plan: a retry while it waits is no duplicate; a retry of a committed plan is', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const held = { planId: newId(), steps: [{ command: 'customer.create', input: customer() }] };
    expect((call(server, '/plans', held).body as { committed: unknown }).committed).toBe(false);

    expect((call(server, '/plans', held).body as { duplicate: unknown }).duplicate).toBe(false);
    expect((call(server, '/simulate', held).body as { duplicate: unknown }).duplicate).toBe(false);

    call(server, '/commands/policy.update', { commandId: newId(), rules: [] });
    const done = { planId: newId(), steps: [{ command: 'customer.create', input: customer() }] };
    expect((call(server, '/plans', done).body as { committed: unknown }).committed).toBe(true);
    expect((call(server, '/plans', done).body as { duplicate: unknown }).duplicate).toBe(true);
    expect((call(server, '/simulate', done).body as { duplicate: unknown }).duplicate).toBe(true);
  });
});
