import type { CommandResult } from '../contracts/types';
import { BoundIds, lookUpUnanswered } from './commandIds';

// #812, third review of #871 (major, minor 3): before other content goes out after no answer, every send whose answer
// was lost is looked up, and the lookup returns the commits it found together with the sends that may still wait. A
// refusal before the kernel says nothing of what the server keeps: a 503 (a check that could not run now) or a 403 stops
// the lookup with nothing settled, so nothing is sent and the next lookup finds the same; a 400 (the contract does not
// take the payload now) tells nothing either, as the server may have been upgraded since it took the send (fourth
// review of #871, Probe.badRequest), so that send may have been saved, or may wait. A refusal by a rule is the kernel's:
// nothing committed. From the reviewer's probe Probe.several.test.tsx.

const answer = (status: CommandResult['status'], fields: Partial<CommandResult> = {}): CommandResult => ({
  status,
  commandId: '',
  events: [],
  journalLines: [],
  numbers: [],
  errors: [],
  warnings: [],
  ...fields,
});
const refusal = (code: string, fields: Partial<CommandResult> = {}) => answer('refused', { errors: [{ code, message: code }], ...fields });
const committedAs = (number: string) => answer('simulated', { duplicate: true, numbers: [{ series: 'PR', number, preview: true }] });
const storedAs = (number: string) => answer('committed', { duplicate: true, numbers: [{ series: 'PR', number, preview: false }] });

/** A screen that sent A and B (and C, when asked) and got no answer to either. */
function sentWithoutAnswer(keys: readonly string[] = ['A', 'B']) {
  let n = 0;
  const ids = new BoundIds<string>(() => `id${++n}`);
  for (const key of keys) ids.send(key, { note: key });
  return ids;
}

/** A stand-in for simulate: each earlier send's answer by its note. */
const answering = (answers: Record<string, CommandResult | Error>) =>
  vi.fn(async (sent: unknown) => {
    const given = answers[(sent as { note: string }).note];
    if (given === undefined) throw new Error(`not asked: ${JSON.stringify(sent)}`);
    if (given instanceof Error) throw given;
    return given;
  });

describe('#812 lookUpUnanswered looks up every lost send (third review of #871)', () => {
  it('one committed and one that may wait: both are returned, the commit is settled and the other stays to be told', async () => {
    const ids = sentWithoutAnswer();
    const simulate = answering({ A: committedAs('PR-A'), B: answer('simulated') });

    const lookup = await lookUpUnanswered(ids, 'C', simulate);

    expect(simulate).toHaveBeenCalledTimes(2);
    expect(lookup).toEqual({ found: [{ key: 'A', result: storedAs('PR-A') }], mayWait: ['B'] });
    expect(ids.isBound('A'), 'the commit is settled').toBe(false);
    expect(ids.unanswered('C'), 'B is looked up again until it is told').toEqual([{ key: 'B', sent: { note: 'B' } }]);
  });

  it('two committed: both are found', async () => {
    const ids = sentWithoutAnswer();

    const lookup = await lookUpUnanswered(ids, 'C', answering({ A: committedAs('PR-A'), B: committedAs('PR-B') }));

    expect(lookup).toEqual({ found: [{ key: 'A', result: storedAs('PR-A') }, { key: 'B', result: storedAs('PR-B') }], mayWait: [] });
    expect(ids.unanswered()).toEqual([]);
  });

  it('a typed 503 before the kernel stops the lookup with that refusal; nothing is settled, so the commit is found next time', async () => {
    const ids = sentWithoutAnswer();
    const unavailable = refusal('tenant.check-unavailable', { gatewayStatus: 503 });

    expect(await lookUpUnanswered(ids, 'C', answering({ A: committedAs('PR-A'), B: unavailable }))).toEqual({ refused: unavailable });
    expect(ids.isBound('A'), 'the commit found before the 503 is not settled yet').toBe(true);

    expect(await lookUpUnanswered(ids, 'C', answering({ A: committedAs('PR-A'), B: answer('simulated') }))).toEqual({
      found: [{ key: 'A', result: storedAs('PR-A') }],
      mayWait: ['B'],
    });
  });

  it('a 403 before the kernel (a right lost since) stops it too: it says nothing of what the send left', async () => {
    const ids = sentWithoutAnswer(['A']);
    const forbidden = refusal('auth.missing-scope', { gatewayStatus: 403 });

    expect(await lookUpUnanswered(ids, 'C', answering({ A: forbidden }))).toEqual({ refused: forbidden });
    expect(ids.unanswered('C')).toEqual([{ key: 'A', sent: { note: 'A' } }]);
  });

  it('a 400 (the contract does not take the payload now) tells nothing: that send may have been saved, or may wait, and the lookup goes on', async () => {
    const ids = sentWithoutAnswer();

    const lookup = await lookUpUnanswered(ids, 'C', answering({ A: refusal('contract.invalid', { gatewayStatus: 400 }), B: committedAs('PR-B') }));

    expect(lookup).toEqual({ found: [{ key: 'B', result: storedAs('PR-B') }], mayWait: ['A'] });
    expect(ids.isBound('A')).toBe(true);
  });

  it('a refusal by a rule is the kernel’s answer: nothing committed under the ids, so it may wait', async () => {
    const ids = sentWithoutAnswer(['A']);

    expect(await lookUpUnanswered(ids, 'C', answering({ A: refusal('sales.period-closed') }))).toEqual({ found: [], mayWait: ['A'] });
  });

  it('a lookup that fails part way throws, and the commit found before it is found again', async () => {
    const ids = sentWithoutAnswer();

    await expect(lookUpUnanswered(ids, 'C', answering({ A: committedAs('PR-A'), B: new TypeError('Failed to fetch') }))).rejects.toThrow('Failed to fetch');

    expect(ids.isBound('A')).toBe(true);
    expect(await lookUpUnanswered(ids, 'C', answering({ A: committedAs('PR-A'), B: answer('simulated') }))).toEqual({ found: [{ key: 'A', result: storedAs('PR-A') }], mayWait: ['B'] });
  });

  it('without a key every lost send is looked up, the content on the screen included (Save draft)', async () => {
    const ids = sentWithoutAnswer(['A']);
    const simulate = answering({ A: committedAs('PR-A') });

    expect(await lookUpUnanswered(ids, undefined, simulate)).toEqual({ found: [{ key: 'A', result: storedAs('PR-A') }], mayWait: [] });
    expect(await lookUpUnanswered(sentWithoutAnswer(['A']), 'A', simulate), 'with its key, the same content is its retry').toEqual({ found: [], mayWait: [] });
  });
});
