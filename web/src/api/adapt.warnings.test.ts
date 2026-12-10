import type { TypedError } from '../contracts/types';
import { rateWarning, registrationDuplicate, vatDuplicate } from '../test/warningFixtures';
import { adaptExplanation, adaptHistory, adaptPlanResult, adaptResult } from './adapt';

// docs/specs/command-warnings.md section 9 (#324), CW92, CW97, CW98: the web's adapted results carry warnings —
// `CommandResult.warnings` (the body's, else every step's in order), `PlanStepOutcome.command` and `.warnings`,
// `PlanOutcome.warnings` (the top level, else every step's in order), and `warnings` on a history change and an
// explain trace (absent means empty).

const w1 = vatDuplicate('C-0001');
const w2 = registrationDuplicate('C-0001');
const w3 = rateWarning;

/** A server CommandResult of two steps (plan shape), the first with w1, the second with w2 then w3. */
function planBody(options: { topLevel?: TypedError[]; duplicate?: boolean; committed?: boolean } = {}) {
  return {
    planId: 'p-1',
    mode: 'Execute',
    committed: options.committed ?? true,
    duplicate: options.duplicate ?? false,
    succeeded: true,
    steps: [
      { command: 'customer.create', commandId: 'c-1', succeeded: true, events: [], journalEntries: [], numbers: [], errors: [], records: [], warnings: [w1] },
      { command: 'customer.update', commandId: 'c-2', succeeded: true, events: [], journalEntries: [], numbers: [], errors: [], records: [], warnings: [w2, w3] },
    ],
    errors: [],
    ...(options.topLevel ? { warnings: options.topLevel } : {}),
  };
}

describe('CW97 adaptResult carries the warnings', () => {
  it('an execute body (plan shape) without top-level warnings: every step’s, in step order', () => {
    const result = adaptResult(planBody(), 'committed', 'c-1');

    expect(result.status).toBe('committed');
    expect(result.warnings).toEqual([w1, w2, w3]);
  });

  it('the body’s own top-level warnings win over the steps’ (the server already lists them in order)', () => {
    const result = adaptResult(planBody({ topLevel: [w3, w1] }), 'committed', 'c-1');

    expect(result.warnings).toEqual([w3, w1]);
  });

  it('a duplicate carries the same warnings as the first answer', () => {
    const first = adaptResult(planBody({ topLevel: [w1, w2, w3] }), 'committed', 'c-1');
    const again = adaptResult(planBody({ topLevel: [w1, w2, w3], duplicate: true }), 'committed', 'c-1');

    expect(again.status).toBe('committed');
    expect(again.warnings).toEqual(first.warnings);
  });

  it('a body without warnings has an empty list, never undefined', () => {
    const result = adaptResult({ committed: true, succeeded: true, steps: [{ commandId: 'c-1' }], errors: [] }, 'committed', 'c-1');

    expect(result.warnings).toEqual([]);
  });

  it('a refusal body (no steps) has no warnings', () => {
    const result = adaptResult({ errors: [{ code: 'payment.amount-invalid', message: 'No.', field: 'amount' }] }, 'committed', 'c-1');

    expect(result.status).toBe('refused');
    expect(result.warnings).toEqual([]);
  });

  it('keeps every member of a warning (code, message, field, rule, args, suggestion)', () => {
    const withSuggestion: TypedError = { ...w1, suggestion: { command: 'customer.update', reason: 'Fix it.' } };
    const result = adaptResult({ ...planBody(), steps: [{ ...planBody().steps[0]!, warnings: [withSuggestion] }] }, 'committed', 'c-1');

    expect(result.warnings).toEqual([withSuggestion]);
  });
});

describe('CW92 adaptPlanResult carries each step’s command and warnings', () => {
  it('each step has its contract name and its own warnings', () => {
    const outcome = adaptPlanResult(planBody());

    expect(outcome.steps.map((s) => s.command)).toEqual(['customer.create', 'customer.update']);
    expect(outcome.steps.map((s) => s.warnings)).toEqual([[w1], [w2, w3]]);
  });

  it('PlanOutcome.warnings is the top-level list when the body has one', () => {
    expect(adaptPlanResult(planBody({ topLevel: [w2] })).warnings).toEqual([w2]);
  });

  it('else every step’s warnings in step order', () => {
    expect(adaptPlanResult(planBody()).warnings).toEqual([w1, w2, w3]);
  });

  it('a step without warnings has an empty list; a waiting plan keeps its proposal’s warnings', () => {
    const waiting = adaptPlanResult({
      committed: false,
      succeeded: true,
      steps: [
        { command: 'payment.record-received', commandId: 'e-1', succeeded: true },
        { command: 'payment.record-received', commandId: 'e-2', succeeded: true, warnings: [w3] },
      ],
      errors: [],
    });

    expect(waiting.committed).toBe(false);
    expect(waiting.steps.map((s) => s.warnings)).toEqual([[], [w3]]);
    expect(waiting.warnings).toEqual([w3]);
  });
});

describe('CW98 adaptHistory and adaptExplanation carry warnings', () => {
  it('a history change keeps its warnings; a change without the member has an empty list', () => {
    const history = adaptHistory({
      record: 'sales.customer/cust-9',
      version: 2,
      changes: [
        { fromVersion: 0, toVersion: 1, commandId: 'c-1', command: 'customer.create', at: '2026-11-02T09:00:00Z', fields: [], events: [], warnings: [w1] },
        { fromVersion: 1, toVersion: 2, commandId: 'c-2', command: 'customer.update', at: '2026-11-03T09:00:00Z', fields: [], events: [] },
      ],
    });

    expect(history.changes.map((c) => c.warnings)).toEqual([[w1], []]);
  });

  it('an explain trace keeps its warnings; a trace without the member has an empty list', () => {
    const trace = (warnings?: TypedError[]) => ({
      commandId: 'c-1',
      command: 'payment.record-received',
      actor: { id: 'p', kind: 'person' },
      committedAt: '2026-11-05T09:00:00Z',
      sources: [],
      events: [],
      ...(warnings ? { warnings } : {}),
    });
    const explanation = adaptExplanation({
      target: { kind: 'document', documentNo: 'PR-1' },
      amount: 0,
      currency: 'EUR',
      entryCount: 2,
      truncated: false,
      entries: [
        { sequence: 1, postingDate: '2026-11-05', amount: 0, lines: [], command: trace([w3]) },
        { sequence: 2, postingDate: '2026-11-05', amount: 0, lines: [], command: trace() },
      ],
    });

    expect(explanation.entries.map((e) => e.command.warnings)).toEqual([[w3], []]);
  });
});
