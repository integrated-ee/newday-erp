import type { CommandResult } from '../contracts/types';
import { localizeError } from '../i18n/serverText';
import { adaptResult, NOT_COMMITTED, parseJsonExact } from './adapt';

// #812, review of #871 (minor 8): an execute answered `committed: false` that names no approval is not done. It is never
// reported as committed (the adapter used to fall back to the status the caller expected); it is a refusal with the code
// `client.not-committed`, told in the person's language. A held answer (with an approval id) and a simulation stay what
// they are.

const COMMAND_ID = '0c000000-0000-4000-8000-000000000871';

function answer(fields: { committed: boolean; mode?: string; succeeded?: boolean; policy?: Record<string, unknown> | null }) {
  return parseJsonExact(
    JSON.stringify({
      planId: '9a000000-0000-4000-8000-000000000871',
      mode: fields.mode ?? 'execute',
      committed: fields.committed,
      duplicate: false,
      succeeded: fields.succeeded ?? true,
      steps: [{ command: 'customer.block', commandId: COMMAND_ID, succeeded: true, events: [], journalEntries: [], numbers: [], errors: [], records: [], warnings: [] }],
      errors: [],
      warnings: [],
      policy: fields.policy ?? null,
    }),
  );
}

const noApproval = { level: 'approval-required', rule: 'hold', policyVersion: 1, consequenceClass: false, approvalId: null, noticeId: null, followUp: null };

describe('#812 an execute answered not committed, without an approval', () => {
  it.each([
    ['no policy', null],
    ['a policy without an approval id', noApproval],
  ])('with %s: refused with client.not-committed, never committed', (_case, policy) => {
    const result: CommandResult = adaptResult(answer({ committed: false, policy }), 'committed', COMMAND_ID);

    expect(result.status).toBe('refused');
    expect(result.errors.map((e) => e.code)).toEqual([NOT_COMMITTED.code]);
    expect(result.approvalId).toBeUndefined();
  });

  it('is told in English and in Estonian', () => {
    const [error] = adaptResult(answer({ committed: false }), 'committed', COMMAND_ID).errors;

    expect(localizeError(error!, null, 'en').message).toBe('Not done: the server answered that nothing was committed.');
    expect(localizeError(error!, null, 'et').message).toBe('Ei tehtud: serveri vastuse järgi ei salvestatud midagi.');
  });

  it('controls: committed stays committed, a held answer waits, a simulation is simulated', () => {
    expect(adaptResult(answer({ committed: true }), 'committed', COMMAND_ID).status).toBe('committed');
    const held = adaptResult(answer({ committed: false, policy: { ...noApproval, approvalId: '5a1e0000-0000-4000-8000-000000000871' } }), 'committed', COMMAND_ID);
    expect(held.status).toBe('pending-approval');
    expect(held.approvalId).toBe('5a1e0000-0000-4000-8000-000000000871');
    expect(adaptResult(answer({ committed: false, mode: 'simulate' }), 'simulated', COMMAND_ID).status).toBe('simulated');
  });
});
