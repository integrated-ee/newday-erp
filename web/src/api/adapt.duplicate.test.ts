import { adaptResult } from './adapt';

// #812, second review of #871 (major 1): the server's `duplicate` (kernel idempotency, ADR 0001 point 6) reaches the web's
// CommandResult: a commit, or a simulation, answered from what the server keeps under the id. A retry of what waits for
// approval, and a refusal, are never duplicates.

const COMMAND_ID = '00000000-0000-4000-8000-000000000871';
const step = { commandId: COMMAND_ID, events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-2', data: {} }], numbers: [{ series: 'SI', sequence: 2, value: 'SI-2' }], errors: [] };
const body = (fields: Record<string, unknown>) => ({ planId: COMMAND_ID, mode: 'execute', committed: true, duplicate: false, succeeded: true, steps: [step], errors: [], warnings: [], ...fields });

describe('#812 adaptResult carries duplicate', () => {
  it('a commit answered from what the server keeps is a duplicate; a first commit is not', () => {
    expect(adaptResult(body({ duplicate: true }), 'committed', COMMAND_ID)).toMatchObject({ status: 'committed', duplicate: true });
    expect(adaptResult(body({}), 'committed', COMMAND_ID).duplicate).toBeUndefined();
  });

  it('a simulation of a committed id is a duplicate, with the stored numbers as a preview', () => {
    const looked = adaptResult(body({ mode: 'simulate', committed: false, duplicate: true }), 'simulated', COMMAND_ID);

    expect(looked).toMatchObject({ status: 'simulated', duplicate: true });
    expect(looked.numbers).toEqual([{ series: 'SI', number: 'SI-2', preview: true }]);
  });

  it('a flat body says it too', () => {
    expect(adaptResult({ status: 'committed', commandId: COMMAND_ID, events: [], duplicate: true }, 'committed', COMMAND_ID).duplicate).toBe(true);
  });

  it('a retry of what waits for approval, and a refusal, are never duplicates', () => {
    const held = { level: 'approval-required', rule: 'hold', policyVersion: 1, consequenceClass: false, approvalId: '5a1e0000-0000-4000-8000-000000000001', noticeId: null };
    const waiting = adaptResult(body({ committed: false, duplicate: true, policy: held }), 'committed', COMMAND_ID);
    const refused = adaptResult({ ...body({ committed: false, succeeded: false, duplicate: true }), errors: [{ code: 'approval.rejected', message: 'Rejected.' }] }, 'committed', COMMAND_ID);

    expect(waiting.status).toBe('pending-approval');
    expect(waiting.duplicate).toBeUndefined();
    expect(refused.status).toBe('refused');
    expect(refused.duplicate).toBeUndefined();
  });
});
