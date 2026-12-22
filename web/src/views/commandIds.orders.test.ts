import type { CommandResult, TypedError } from '../contracts/types';
import { BoundIds, lookUpUnanswered, outcomeOf, spendsIds } from './commandIds';

// #812, second review of #871: the ids of a screen's command (commandIds.ts) over every order of a person's and a
// server's actions up to a length, against a model of the kernel's answers as the review measured them on the real one
// (the reviewer's probe Probe.ordersFixed.test.ts, its findings turned into assertions). A kept id answers by its content
// and state: another content is a reused id, a rejected approval refuses, a commit answers as a duplicate (a simulation
// too), a waiting approval answers the same approval (a simulation answers as any); the gateway's refusal of a lost right
// comes before the kernel looks at the id (`gatewayStatus`, as HttpApiClient marks a refusal that is not a 422). The
// screen posts as FormRenderer.submit does: a simulation of exactly what it sends (or none, as the shop floor and the
// document screens), the lookup of what got no answer before other content goes out, then the execute, whose answer may
// be lost on the way there or back. Third review of #871 (its probe Probe.ordersStrict.test.ts): an earlier send counts
// as told only when the lookup returns it as `found`, and "may still wait" tells only of what was not committed, so the
// property catches a lookup that misses a commit.

type State = 'pending' | 'committed' | 'rejected';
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
const refused = (code: string) => answer('refused', { errors: [{ code, message: code } as TypedError] });
/** A refusal before the kernel (the gateway's access check): a 403, as HttpApiClient marks it (`gatewayStatus`). */
const gatewayRefused = (code: string) => answer('refused', { errors: [{ code, message: code } as TypedError], gatewayStatus: 403 });

class Kernel {
  readonly kept = new Map<string, { content: string; state: State }>();
  access = true;
  hold = true;
  readonly invalid = new Set<string>();

  answer(mode: 'simulate' | 'execute', id: string, content: string): CommandResult {
    if (!this.access) return gatewayRefused('auth.missing-scope');
    const kept = this.kept.get(id);
    if (kept) {
      if (kept.content !== content) return refused('kernel.command-id-reused');
      if (kept.state === 'rejected') return refused('approval.rejected');
      if (kept.state === 'committed') return answer(mode === 'simulate' ? 'simulated' : 'committed', { duplicate: true });
      return mode === 'simulate' ? answer('simulated') : answer('pending-approval', { approvalId: `approval-${id}` });
    }
    if (this.invalid.has(content)) return refused('some.rule');
    if (mode === 'simulate') return answer('simulated');
    this.kept.set(id, { content, state: this.hold ? 'pending' : 'committed' });
    return this.hold ? answer('pending-approval', { approvalId: `approval-${id}` }) : answer('committed');
  }

  /** A person decides every approval that waits: approved, the command commits. */
  decide(state: 'committed' | 'rejected') {
    for (const kept of this.kept.values()) if (kept.state === 'pending') kept.state = state;
  }

  pending(content: string) {
    return [...this.kept.values()].filter((k) => k.content === content && k.state === 'pending').length;
  }
}

const OPS = ['post A', 'post B', 'lost-before A', 'lost-after A', 'lost-after B', 'approve', 'reject', 'access', 'hold', 'invalid A'] as const;
type Op = (typeof OPS)[number];
type Loss = 'none' | 'before' | 'after';

interface Screen {
  /** Simulates exactly what it sends before the execute (the form); the shop floor and the document screens do not. */
  simulateFirst: boolean;
  /** Looks up what got no answer before other content goes out (lookUpUnanswered). */
  lookUp: boolean;
}

/** What went wrong in one order of actions (empty: nothing). */
async function run(ops: readonly Op[], screen: Screen): Promise<string[]> {
  let n = 0;
  const ids = new BoundIds<string>(() => `id${++n}`);
  const kernel = new Kernel();
  const wrong: string[] = [];
  /** The sends whose fate the person was never told (no answer came), by id: their content. */
  const untold = new Map<string, string>();
  /** The ids the person was told about (an answer, or that it may wait): a later lost retry of them tells nothing new. */
  const known = new Set<string>();
  const rejections = new Map<string, number>();
  /** Every answer the screen gets: never a reused id, and a rejection once per id (its ids are spent then). */
  const heard = (id: string, result: CommandResult) => {
    if (result.errors.some((e) => e.code === 'kernel.command-id-reused')) wrong.push('kernel.command-id-reused answered');
    if (result.errors.some((e) => e.code === 'approval.rejected')) {
      const times = (rejections.get(id) ?? 0) + 1;
      rejections.set(id, times);
      if (times > 1) wrong.push('the same rejection answered twice');
    }
  };
  /** An answer the person sees, which says what became of the id (the gateway's refusal of a lost right does not). */
  const told = (id: string, result?: CommandResult) => {
    if (result?.errors.some((e) => e.code === 'auth.missing-scope')) return;
    untold.delete(id);
    known.add(id);
  };

  /** "May still wait for approval" is only true of what waits (or was never kept), not of what was committed. */
  const mayStillWait = (id: string) => {
    if (kernel.kept.get(id)?.state !== 'committed') told(id);
  };

  const post = async (content: string, loss: Loss) => {
    const key = content;
    const id = ids.for(key);
    if (screen.simulateFirst) {
      const preview = kernel.answer('simulate', id, content);
      heard(id, preview);
      if (preview.status === 'refused') {
        if (spendsIds(preview.errors)) {
          ids.spend(key);
          told(id, preview);
        }
        return;
      }
    }
    let mayWait: string[] = [];
    const lookedUp = new Map<string, string>();
    if (screen.lookUp) {
      const lookup = await lookUpUnanswered(ids, key, async (sent) => {
        const earlier = sent as { id: string; content: string };
        const looked = kernel.answer('simulate', earlier.id, earlier.content);
        heard(earlier.id, looked);
        lookedUp.set(earlier.content, earlier.id);
        return looked;
      });
      // Refused before the kernel: nothing else goes out, and nothing is known of the earlier sends.
      if ('refused' in lookup) return;
      // Found committed: the form tells each one found, and that the others may still wait; nothing else goes out.
      if (lookup.found.length > 0) {
        for (const send of lookup.found) told(lookedUp.get(send.key) ?? '', send.result);
        for (const key of lookup.mayWait) {
          ids.check(key);
          mayStillWait(lookedUp.get(key) ?? '');
        }
        return;
      }
      mayWait = lookup.mayWait;
    }
    ids.send(key, { id, content });
    if (loss === 'before') return;
    const result = kernel.answer('execute', id, content);
    if (kernel.pending(content) > 1) wrong.push('two approvals wait for the same content');
    if (loss === 'after') {
      // Unless the person was told about it before (it waits, or may), what became of it is unknown to them.
      if (!known.has(id)) untold.set(id, content);
      return;
    }
    heard(id, result);
    told(id, result);
    ids.settle(key, outcomeOf(result), result.approvalId);
    if (result.status !== 'committed' && result.status !== 'pending-approval') return;
    // Told with this answer ("may still wait for approval"): not looked up again.
    for (const key of mayWait) {
      ids.check(key);
      mayStillWait(lookedUp.get(key) ?? '');
    }
    // Other content accepted while an earlier send's fate is unknown to the person, and that one is (or may become) a
    // document: two documents where one was meant, and the person was never told.
    for (const [earlier, was] of untold) {
      const state = kernel.kept.get(earlier)?.state;
      if (was !== content && (state === 'committed' || state === 'pending')) wrong.push('other content accepted while an unanswered send was kept, untold');
    }
  };

  for (const op of ops) {
    if (op === 'post A') await post('A', 'none');
    else if (op === 'post B') await post('B', 'none');
    else if (op === 'lost-before A') await post('A', 'before');
    else if (op === 'lost-after A') await post('A', 'after');
    else if (op === 'lost-after B') await post('B', 'after');
    else if (op === 'approve') kernel.decide('committed');
    else if (op === 'reject') kernel.decide('rejected');
    else if (op === 'access') kernel.access = !kernel.access;
    else if (op === 'hold') kernel.hold = !kernel.hold;
    else if (kernel.invalid.has('A')) kernel.invalid.delete('A');
    else kernel.invalid.add('A');
  }
  return [...new Set(wrong)];
}

/** Every order of OPS up to `length` actions: the shortest order for each thing that went wrong. */
async function everyOrder(length: number, screen: Screen) {
  const found = new Map<string, string>();
  const go = async (prefix: Op[]) => {
    if (prefix.length > 0) for (const what of await run(prefix, screen)) if (!found.has(what)) found.set(what, prefix.join(' > '));
    if (prefix.length === length) return;
    for (const op of OPS) await go([...prefix, op]);
  };
  await go([]);
  return Object.fromEntries(found);
}

describe('#812 command ids over every order of up to 5 actions (second review of #871)', () => {
  it('the form: simulated first, the unanswered looked up: no reused id, one approval per content, a rejection once, nothing posted twice untold', async () => {
    expect(await everyOrder(5, { simulateFirst: true, lookUp: true })).toEqual({});
  }, 60000);

  it('the same without the simulation first: nothing goes wrong either', async () => {
    expect(await everyOrder(5, { simulateFirst: false, lookUp: true })).toEqual({});
  }, 60000);

  it('without the lookup (a screen of separate bookings): ids are never reused, nor approvals doubled, nor a rejection answered twice', async () => {
    const found = await everyOrder(5, { simulateFirst: false, lookUp: false });
    expect(Object.keys(found)).toEqual(['other content accepted while an unanswered send was kept, untold']);
  }, 60000);

  it('the checker catches the double document: without the lookup, a correction after a lost answer posts both', async () => {
    expect(await run(['lost-after A', 'post B'], { simulateFirst: true, lookUp: false })).toEqual(['other content accepted while an unanswered send was kept, untold']);
    expect(await run(['lost-after A', 'post B'], { simulateFirst: true, lookUp: true })).toEqual([]);
  });
});

describe('#812 command ids: what a refusal leaves (second review of #871)', () => {
  const fresh = () => {
    let n = 0;
    return new BoundIds<string>(() => `id${++n}`);
  };

  it('a refusal of a first send unbinds its ids: the corrected payload goes under them, the server kept nothing', () => {
    const ids = fresh();
    const first = ids.send('A');
    ids.settle('A', 'refused');

    expect(ids.for('A2')).toBe(first);
    expect(ids.send('A2')).toBe(first);
  });

  it('a rejected approval spends its ids: the same or corrected payload is a new command with new ids', () => {
    const ids = fresh();
    const first = ids.send('A');
    ids.settle('A', 'held', 'approval-1');
    ids.send('A');
    ids.settle('A', 'spent');

    expect(ids.for('A')).not.toBe(first);
    expect(ids.for('A2')).not.toBe(first);
    expect(ids.isBound('A')).toBe(false);
  });

  it('a refusal of a retry after no answer keeps the ids bound: other content never takes them', () => {
    const ids = fresh();
    const first = ids.send('A', { id: 'id1' });
    ids.send('A');
    ids.settle('A', 'refused');

    expect(ids.isBound('A')).toBe(true);
    expect(ids.for('A')).toBe(first);
    expect(ids.for('B')).not.toBe(first);
    expect(ids.unanswered('B')).toEqual([{ key: 'A', sent: { id: 'id1' } }]);
  });

  it('a refusal while the payload waits for approval keeps it waiting', () => {
    const ids = fresh();
    ids.send('A');
    ids.settle('A', 'held', 'approval-1');
    ids.send('A');
    ids.settle('A', 'refused');

    expect(ids.isHeld('A')).toBe(true);
    expect(ids.waitingBesides()).toEqual(['approval-1']);
  });

  it('released, a held payload sent again is a new command with new ids', () => {
    const ids = fresh();
    const first = ids.send('A');
    ids.settle('A', 'held', 'approval-1');
    ids.release('A');

    expect(ids.send('A')).not.toBe(first);
  });
});

describe('#812 lookUpUnanswered (second review of #871)', () => {
  const sentA = { commandId: 'id1', note: 'A' };
  const withA = () => {
    let n = 0;
    const ids = new BoundIds<string>(() => `id${++n}`);
    ids.send('A', sentA);
    return ids;
  };

  it('a duplicate is the commit: found, as committed with drawn numbers, and the binding is settled', async () => {
    const ids = withA();
    const simulate = vi.fn(async () => answer('simulated', { duplicate: true, numbers: [{ series: 'SI', number: 'SI-2', preview: true }] }));

    const lookup = await lookUpUnanswered(ids, 'B', simulate);

    expect(simulate).toHaveBeenCalledWith(sentA);
    expect(lookup).toEqual({ found: [{ key: 'A', result: answer('committed', { duplicate: true, numbers: [{ series: 'SI', number: 'SI-2', preview: false }] }) }], mayWait: [] });
    expect(ids.isBound('A')).toBe(false);
  });

  it('not committed: it may wait; checked once other content is accepted, it is not looked up again', async () => {
    const ids = withA();
    const simulate = vi.fn(async () => answer('simulated'));

    expect(await lookUpUnanswered(ids, 'B', simulate)).toEqual({ found: [], mayWait: ['A'] });
    ids.check('A');
    expect(await lookUpUnanswered(ids, 'C', simulate)).toEqual({ found: [], mayWait: [] });
    expect(simulate).toHaveBeenCalledTimes(1);
  });

  it('a rejected approval spends the ids: nothing waits', async () => {
    const ids = withA();

    expect(await lookUpUnanswered(ids, 'B', async () => refused('approval.rejected'))).toEqual({ found: [], mayWait: [] });
    expect(ids.isBound('A')).toBe(false);
  });

  it('the same content is never looked up: sending it again is the retry', async () => {
    const ids = withA();
    const simulate = vi.fn(async () => answer('simulated'));

    expect(await lookUpUnanswered(ids, 'A', simulate)).toEqual({ found: [], mayWait: [] });
    expect(simulate).not.toHaveBeenCalled();
  });

  it('what waits for approval is known, not looked up', async () => {
    const ids = withA();
    ids.settle('A', 'held', 'approval-1');
    const simulate = vi.fn(async () => answer('simulated'));

    expect(await lookUpUnanswered(ids, 'B', simulate)).toEqual({ found: [], mayWait: [] });
    expect(simulate).not.toHaveBeenCalled();
  });

  it('a lookup that fails throws: nothing is to be sent', async () => {
    const ids = withA();

    await expect(lookUpUnanswered(ids, 'B', async () => Promise.reject(new TypeError('Failed to fetch')))).rejects.toThrow('Failed to fetch');
    expect(ids.unanswered('B')).toEqual([{ key: 'A', sent: sentA }]);
  });
});
