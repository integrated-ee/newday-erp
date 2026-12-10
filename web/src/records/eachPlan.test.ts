import { HttpApiClient } from '../api/http';

// docs/specs/operations-web.md (#504) "Each (one plan from a list)", OW55–OW58: Activate all reads every row of
// `standard-cost.version-items` (filtered: standard, not active) and builds ONE plan, one step per row in the list's
// order, with a new planId and a new commandId per step; no row → "Nothing to activate." and nothing sent; more rows
// than the metadata's limits.planMaxSteps → the cap message naming that number and the row count, and nothing sent.
// Execute posts the same plan body (same planId and command ids) to POST /plans as was simulated at POST /simulate.
//
// Proposed module (SIGNATURES.md): web/src/records/eachPlan.ts with buildEachPlan and eachMessage, and HttpApiClient's
// simulatePlan / executePlan. The module is loaded by a computed path so this file type-checks before it exists; until
// then every test here fails on the import.

interface PlanStep {
  command: string;
  input: Record<string, unknown>;
}
interface PlanBody {
  planId: string;
  steps: PlanStep[];
}
type EachOutcome = { kind: 'nothing' } | { kind: 'too-many'; count: number; max: number } | { kind: 'plan'; plan: PlanBody };
interface EachSpec {
  query: string;
  filters: Record<string, string>;
  rowPrefill: Record<string, string>;
  asked: string[];
}
interface BuildArgs {
  command: string;
  each: EachSpec;
  /** The record the action is on: `$self` is its id; other prefill sources are its values. */
  record: { id: string; values: Record<string, unknown> };
  /** Every row of the query, in the list's order. */
  rows: readonly Record<string, unknown>[];
  /** The values of `asked`, from the small form (e.g. postingDate). */
  asked: Record<string, unknown>;
  /** limits.planMaxSteps from the UI metadata. */
  maxSteps: number;
  newId: () => string;
}
interface EachPlanModule {
  buildEachPlan(args: BuildArgs): EachOutcome;
  eachMessage(outcome: Exclude<EachOutcome, { kind: 'plan' }>, locale: 'en' | 'et'): string;
}

const modulePath = './eachPlan';
const load = async (): Promise<EachPlanModule> => (await import(/* @vite-ignore */ modulePath)) as EachPlanModule;

const ACTIVATE_ALL: EachSpec = {
  query: 'standard-cost.version-items',
  filters: { versionCode: '$self', costingMethod: 'standard', active: 'false' },
  rowPrefill: { itemNo: '$row.itemNo', versionCode: '$self' },
  asked: ['postingDate'],
};

function ids() {
  let n = 0;
  return () => `00000000-0000-4000-8000-${String(++n).padStart(12, '0')}`;
}

const row = (itemNo: string) => ({ itemNo, description: itemNo, costingMethod: 'standard', source: 'set', total: '1.000000', active: false });

function args(rows: readonly Record<string, unknown>[], maxSteps = 250): BuildArgs {
  return { command: 'standard-cost.activate', each: ACTIVATE_ALL, record: { id: 'STD-2027', values: { code: 'STD-2027' } }, rows, asked: { postingDate: '2027-01-01' }, maxSteps, newId: ids() };
}

describe('OW55 one plan of one step per row, in the list order', () => {
  it('BOARD, TABLE, TABLE-P → three standard-cost.activate steps with the row item, the version and the asked date', async () => {
    const { buildEachPlan } = await load();

    const outcome = buildEachPlan(args([row('BOARD'), row('TABLE'), row('TABLE-P')]));

    expect(outcome.kind).toBe('plan');
    const plan = (outcome as Extract<EachOutcome, { kind: 'plan' }>).plan;
    expect(plan.steps.map((s) => s.command)).toEqual(['standard-cost.activate', 'standard-cost.activate', 'standard-cost.activate']);
    expect(plan.steps.map(({ input: { commandId: _id, ...rest } }) => rest)).toEqual([
      { itemNo: 'BOARD', versionCode: 'STD-2027', postingDate: '2027-01-01' },
      { itemNo: 'TABLE', versionCode: 'STD-2027', postingDate: '2027-01-01' },
      { itemNo: 'TABLE-P', versionCode: 'STD-2027', postingDate: '2027-01-01' },
    ]);
  });

  it('a new planId and a new commandId per step, all different', async () => {
    const { buildEachPlan } = await load();

    const plan = (buildEachPlan(args([row('BOARD'), row('TABLE'), row('TABLE-P')])) as Extract<EachOutcome, { kind: 'plan' }>).plan;

    const commandIds = plan.steps.map((s) => s.input.commandId);
    expect(commandIds.every((id) => typeof id === 'string' && id !== '')).toBe(true);
    expect(new Set([plan.planId, ...commandIds]).size).toBe(4);
  });

  it('exactly planMaxSteps rows still make one plan', async () => {
    const { buildEachPlan } = await load();
    const rows = Array.from({ length: 250 }, (_, i) => row(`I${String(i).padStart(4, '0')}`));

    const outcome = buildEachPlan(args(rows, 250));

    expect(outcome.kind).toBe('plan');
    expect((outcome as Extract<EachOutcome, { kind: 'plan' }>).plan.steps.map((s) => s.input.itemNo)).toEqual(rows.map((r) => r.itemNo));
  });
});

describe('OW57 nothing to activate', () => {
  it('no row: nothing, with the en and et text', async () => {
    const { buildEachPlan, eachMessage } = await load();

    const outcome = buildEachPlan(args([]));

    expect(outcome).toEqual({ kind: 'nothing' });
    expect(eachMessage({ kind: 'nothing' }, 'en')).toBe('Nothing to activate.');
    expect(eachMessage({ kind: 'nothing' }, 'et')).toBe('Pole midagi aktiveerida.');
  });
});

describe('OW58 more rows than the plan limit', () => {
  it('251 rows at 250: too many, nothing built, the message with both numbers', async () => {
    const { buildEachPlan, eachMessage } = await load();
    const rows = Array.from({ length: 251 }, (_, i) => row(`I${i}`));

    const outcome = buildEachPlan(args(rows, 250));

    expect(outcome).toEqual({ kind: 'too-many', count: 251, max: 250 });
    expect(eachMessage({ kind: 'too-many', count: 251, max: 250 }, 'en')).toBe(
      'Activate all can take at most 250 items; this version has 251 to activate. Activate them one by one or ask an agent to split the plan.',
    );
    expect(eachMessage({ kind: 'too-many', count: 251, max: 250 }, 'et')).toBe(
      'Kõik korraga saab aktiveerida kuni 250 kaupa; selles versioonis on aktiveerida 251. Aktiveeri kaubad ükshaaval või lase agendil plaan osadeks jagada.',
    );
  });

  it('the number is the metadata one, not a constant: 101 rows at 100', async () => {
    const { buildEachPlan, eachMessage } = await load();
    const rows = Array.from({ length: 101 }, (_, i) => row(`I${i}`));

    const outcome = buildEachPlan(args(rows, 100));

    expect(outcome).toEqual({ kind: 'too-many', count: 101, max: 100 });
    expect(eachMessage({ kind: 'too-many', count: 101, max: 100 }, 'en')).toContain('at most 100 items; this version has 101');
    expect(buildEachPlan(args(rows.slice(0, 100), 100)).kind).toBe('plan');
  });
});

// ---- HttpApiClient: the same plan body to /simulate and then /plans ------------------------------------------------------

type PlanClient = {
  simulatePlan(plan: PlanBody, companyId: string): Promise<unknown>;
  executePlan(plan: PlanBody, companyId: string): Promise<unknown>;
};

function client() {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    return new Response(JSON.stringify({ planId: 'p', committed: url.endsWith('/plans'), steps: [], errors: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch }) as unknown as PlanClient;
  return { api, calls };
}

describe('OW55 Execute posts the simulated plan body unchanged', () => {
  it('POST /simulate, then POST /plans, both with the company and the same body', async () => {
    const { api, calls } = client();
    expect(typeof api.simulatePlan).toBe('function');
    expect(typeof api.executePlan).toBe('function');
    const plan: PlanBody = {
      planId: '00000000-0000-4000-8000-000000000001',
      steps: [
        { command: 'standard-cost.activate', input: { commandId: 'c-1', itemNo: 'BOARD', versionCode: 'STD-2027', postingDate: '2027-01-01' } },
        { command: 'standard-cost.activate', input: { commandId: 'c-2', itemNo: 'TABLE', versionCode: 'STD-2027', postingDate: '2027-01-01' } },
      ],
    };

    await api.simulatePlan(plan, 'co-7');
    await api.executePlan(plan, 'co-7');

    expect(calls.map((c) => [new URL(c.url, 'http://localhost').pathname, c.init.method])).toEqual([
      ['/api/simulate', 'POST'],
      ['/api/plans', 'POST'],
    ]);
    expect(calls.map((c) => (c.init.headers as Record<string, string>)['X-Company-Id'])).toEqual(['co-7', 'co-7']);
    const bodies = calls.map((c) => JSON.parse(String(c.init.body)) as PlanBody);
    expect(bodies[0]).toEqual(plan);
    expect(bodies[1]).toEqual(bodies[0]);
  });
});
