import { adaptPlanResult, adaptResult, parseJsonExact } from '../src/api/adapt.ts';
import type { PlanOutcome } from '../src/api/plans.ts';
import type { CommandResult } from '../src/contracts/types.ts';
import { MockServer, type MockResponse } from './handlers.ts';

// #812, review of #871 (major 8): the mock answers command ids, approvals and plans as the kernel does, so the e2e
// tests on it prove the web's id handling: the kernel keeps a command id with the payload it ran (or was held) with,
// without its provenance; the same id with another payload is refused (`kernel.command-id-reused`) in simulate and
// execute; a retry of a held command answers the same approval (PE30); approving runs it (never by its requester,
// four-eyes) and a retry is then answered committed; rejecting refuses every retry (`approval.rejected`); a plan
// (POST /simulate, POST /plans) is held as a whole and answered by its plan id the same way (PlanPolicy, decision 10).
// Bodies are read the way the browser reads them (JSON text through parseJsonExact and the adapters).

const ADMIN = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo', 'content-type': 'application/json' };
const ACCOUNTANT = { ...ADMIN, authorization: 'Bearer dev:accountant@dev' };

let ids = 0;
const newId = () => `00000000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

function call(server: MockServer, url: string, body: unknown, headers: Record<string, string> = ADMIN): MockResponse {
  return server.handle({ method: 'POST', url, headers, body: JSON.stringify(body) });
}

const wire = (res: MockResponse) => parseJsonExact(JSON.stringify(res.body ?? null));

function execute(server: MockServer, command: string, payload: Record<string, unknown>, headers = ADMIN): CommandResult {
  return adaptResult(wire(call(server, `/commands/${command}`, payload, headers)), 'committed', String(payload.commandId));
}

function simulate(server: MockServer, command: string, payload: Record<string, unknown>): CommandResult {
  return adaptResult(wire(call(server, `/commands/${command}/simulate`, payload)), 'simulated', String(payload.commandId));
}

function plan(server: MockServer, path: '/simulate' | '/plans', body: { planId: string; steps: { command: string; input: Record<string, unknown> }[] }): PlanOutcome {
  return adaptPlanResult(wire(call(server, path, body)));
}

/** Holds every person's `command` in the demo company for approval. */
function holdForApproval(server: MockServer, command: string) {
  const res = call(server, '/commands/policy.update', { commandId: newId(), rules: [{ code: 'hold', actorKind: 'person', command, level: 'approval-required' }] });
  expect(res.status).toBe(200);
}

const customer = (name = 'Saare Kala OÜ', customerId = newId()) => ({ commandId: newId(), customerId, name, postingGroup: 'DOMESTIC' });
const exists = (server: MockServer, customerId: string) => server.handle({ method: 'GET', url: `/records/customer/${customerId}`, headers: ADMIN, body: '' }).status === 200;
const queue = (server: MockServer) => server.handle({ method: 'GET', url: '/queue', headers: ADMIN, body: '' }).body as { id: string; status: string }[];
const codes = (result: { errors: readonly { code: string }[] }) => result.errors.map((e) => e.code);

describe('#812 mock: a command id is kept with its payload', () => {
  it('a committed command: the same id with another payload is refused in simulate and execute; the same payload is the commit again', () => {
    const server = new MockServer();
    const create = customer();
    expect(execute(server, 'customer.create', create).status).toBe('committed');

    const changed = { ...create, name: 'Saare Kala AS' };
    expect(codes(simulate(server, 'customer.create', changed))).toEqual(['kernel.command-id-reused']);
    expect(codes(execute(server, 'customer.create', changed))).toEqual(['kernel.command-id-reused']);
    expect(execute(server, 'customer.create', create).status).toBe('committed');
  });

  it('a committed command id answers with its commit, a simulation too; under another command it is a reused id', () => {
    const server = new MockServer();
    const create = customer();
    expect(execute(server, 'customer.create', create).status).toBe('committed');

    expect(simulate(server, 'customer.create', create).status, 'not customer.exists: nothing runs again').toBe('simulated');
    expect(codes(execute(server, 'customer.update', create))).toEqual(['kernel.command-id-reused']);
  });

  it('a refused command keeps nothing: a corrected retry under the same id runs', () => {
    const server = new MockServer();
    const create = { ...customer(), name: ' ' };
    expect(codes(execute(server, 'customer.create', create))).toContain('customer.name-required');

    expect(execute(server, 'customer.create', { ...create, name: 'Saare Kala OÜ' }).status).toBe('committed');
  });
});

describe('#812 mock: a command held for approval', () => {
  it('a retry with the same payload answers the same approval, also with another reason; another payload is refused', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const create = customer();
    const first = execute(server, 'customer.create', create);
    expect(first.status).toBe('pending-approval');

    expect(execute(server, 'customer.create', create).approvalId).toBe(first.approvalId);
    expect(execute(server, 'customer.create', { ...create, provenance: { reason: 'Signed today' } }).approvalId, 'the reason is not part of the payload').toBe(first.approvalId);
    expect(simulate(server, 'customer.create', create).status, 'simulate answers as usual while it waits').toBe('simulated');
    const changed = { ...create, name: 'Saare Kala AS' };
    expect(codes(simulate(server, 'customer.create', changed))).toEqual(['kernel.command-id-reused']);
    expect(codes(execute(server, 'customer.create', changed))).toEqual(['kernel.command-id-reused']);
    expect(queue(server).filter((item) => item.id === first.approvalId)).toHaveLength(1);
    expect(exists(server, String(create.customerId))).toBe(false);
  });

  it('approved by another person: it runs, leaves the queue, and a retry is answered committed; the requester may not approve it', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const create = customer();
    const approvalId = execute(server, 'customer.create', create).approvalId!;

    expect(codes(execute(server, 'approval.approve', { commandId: newId(), approvalId }))).toEqual(['approval.self-approval']);
    expect(exists(server, String(create.customerId))).toBe(false);

    expect(execute(server, 'approval.approve', { commandId: newId(), approvalId }, ACCOUNTANT).status).toBe('committed');
    expect(exists(server, String(create.customerId))).toBe(true);
    expect(queue(server).map((item) => item.id)).not.toContain(approvalId);
    expect(execute(server, 'customer.create', create).status).toBe('committed');
    expect(codes(execute(server, 'approval.approve', { commandId: newId(), approvalId }, ACCOUNTANT))).toEqual(['approval.not-pending']);
  });

  it('rejected: every retry is refused approval.rejected, in simulate and execute; a new id is a new request', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const create = customer();
    const approvalId = execute(server, 'customer.create', create).approvalId!;

    expect(codes(execute(server, 'approval.reject', { commandId: newId(), approvalId, reason: 'other', note: null }))).toEqual(['approval.note-required']);
    expect(execute(server, 'approval.reject', { commandId: newId(), approvalId, reason: 'incorrect', note: null }).status).toBe('committed');

    expect(codes(simulate(server, 'customer.create', create))).toEqual(['approval.rejected']);
    expect(codes(execute(server, 'customer.create', create))).toEqual(['approval.rejected']);
    expect(queue(server).map((item) => item.id)).not.toContain(approvalId);
    const again = execute(server, 'customer.create', { ...create, commandId: newId() });
    expect(again.status).toBe('pending-approval');
    expect(again.approvalId).not.toBe(approvalId);
  });

  it('an unknown approval is approval.not-found', () => {
    const server = new MockServer();
    expect(codes(execute(server, 'approval.approve', { commandId: newId(), approvalId: newId() }, ACCOUNTANT))).toEqual(['approval.not-found']);
  });
});

describe('#812 mock: plans', () => {
  const twoCustomers = () => ({ planId: newId(), steps: [{ command: 'customer.create', input: customer('A OÜ') }, { command: 'customer.create', input: customer('B OÜ') }] });

  it('without a rule: simulated, then committed together; a retry is the same commit', () => {
    const server = new MockServer();
    const body = twoCustomers();

    const simulated = plan(server, '/simulate', body);
    expect(simulated).toMatchObject({ succeeded: true, committed: false });
    expect(simulated.approvalId).toBeUndefined();
    expect(plan(server, '/plans', body)).toMatchObject({ succeeded: true, committed: true });
    expect(body.steps.every((s) => exists(server, String(s.input.customerId)))).toBe(true);
    expect(plan(server, '/plans', body)).toMatchObject({ succeeded: true, committed: true });
  });

  it('held as a whole: a retry answers the same approval; other steps under the plan id are a reused id; a step id cannot wait twice', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const body = twoCustomers();

    const held = plan(server, '/plans', body);
    expect(held).toMatchObject({ succeeded: true, committed: false });
    expect(held.approvalId).toMatch(/^5a1e0000-/);
    expect(plan(server, '/plans', body).approvalId).toBe(held.approvalId);
    expect(codes(plan(server, '/plans', { ...body, steps: body.steps.slice(0, 1) }))).toEqual(['kernel.command-id-reused']);
    expect(codes(plan(server, '/plans', { planId: newId(), steps: body.steps }))).toEqual(['approval.command-already-pending']);
    expect(body.steps.some((s) => exists(server, String(s.input.customerId)))).toBe(false);
    expect(queue(server).map((item) => item.id)).toContain(held.approvalId);
  });

  it('a step of a held plan sent on its own is approval.command-already-pending', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const body = twoCustomers();
    plan(server, '/plans', body);

    expect(codes(execute(server, 'customer.create', body.steps[0]!.input))).toEqual(['approval.command-already-pending']);
  });

  it('committed steps are keys too: a new plan of them all answers the commit, with a new step it is a reused id', () => {
    const server = new MockServer();
    const body = twoCustomers();
    expect(plan(server, '/plans', body)).toMatchObject({ succeeded: true, committed: true });

    expect(plan(server, '/plans', { planId: newId(), steps: body.steps })).toMatchObject({ succeeded: true, committed: true });
    const mixed = { planId: newId(), steps: [body.steps[0]!, { command: 'customer.create', input: customer('C OÜ') }] };
    expect(codes(plan(server, '/plans', mixed))).toEqual(['kernel.command-id-reused']);
    expect(exists(server, String(mixed.steps[1]!.input.customerId))).toBe(false);
  });

  it('approved: both steps commit and a retry is committed; rejected: a retry is refused', () => {
    const server = new MockServer();
    holdForApproval(server, 'customer.create');
    const approvedPlan = twoCustomers();
    const rejectedPlan = twoCustomers();
    const approve = plan(server, '/plans', approvedPlan).approvalId!;
    const reject = plan(server, '/plans', rejectedPlan).approvalId!;

    expect(execute(server, 'approval.approve', { commandId: newId(), approvalId: approve }, ACCOUNTANT).status).toBe('committed');
    expect(execute(server, 'approval.reject', { commandId: newId(), approvalId: reject, reason: 'duplicate', note: null }).status).toBe('committed');

    expect(approvedPlan.steps.every((s) => exists(server, String(s.input.customerId)))).toBe(true);
    expect(plan(server, '/plans', approvedPlan)).toMatchObject({ succeeded: true, committed: true });
    expect(codes(plan(server, '/simulate', rejectedPlan))).toEqual(['approval.rejected']);
    expect(codes(plan(server, '/plans', rejectedPlan))).toEqual(['approval.rejected']);
    expect(rejectedPlan.steps.some((s) => exists(server, String(s.input.customerId)))).toBe(false);
  });
});
