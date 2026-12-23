import { effectChanges, sameEffect, type EffectStep } from './compareEffects';

/*
 * Spec docs/specs/approval-review-card.md, "When the effect differs", RV48 and RV49 (#116), as rules of their own: what the
 * person saw is what is approved. A drawn number may differ, and nothing else may, however much it looks like one.
 */

const DEMO = '0d000000-0000-4000-8000-000000000001';
const CUSTOMER = '00000000-0000-4000-8000-0000000011c1';

const step = (fields: Partial<EffectStep> = {}): EffectStep => ({
  command: 'sales.post-invoice',
  commandId: '11111111-0000-4000-8000-000000000001',
  succeeded: true,
  events: [],
  records: [],
  journalEntries: [],
  numbers: [],
  warnings: [],
  errors: [],
  ...fields,
});

const drew = (...values: string[]) => values.map((value, i) => ({ series: 'SALES-INV', sequence: 7 + i, value }));

/** R1's effect with the invoice number `no`; the entry's receivables account and the due date may be another. */
function invoice(no: string, { account = '1200', dueDate = '2027-01-05', warning = 'The customer also has SI-10 open.' } = {}): EffectStep[] {
  return [
    step({ command: 'approval.approve', commandId: '22222222-0000-4000-8000-000000000001', events: [{ stream: `approval/${DEMO}:a1`, type: 'approval.approved', data: { approvalId: 'a1' } }] }),
    step({
      numbers: drew(no),
      events: [
        {
          stream: `sales.invoice/${DEMO}:${no}`,
          type: 'sales.invoice-posted',
          data: { no, customerId: CUSTOMER, dueDate, total: 124, receivablesAccount: account, lines: [{ lineNo: 1, description: 'Monthly fee', quantity: 1, amount: 100, salesAccount: '3000' }] },
        },
      ],
      journalEntries: [
        {
          postingDate: '2026-12-22',
          documentNo: no,
          description: null,
          currency: 'EUR',
          lines: [
            { account, amount: 124, description: `${no} Põhja Kohvik OÜ` },
            { account: '3000', amount: -100, description: 'Monthly fee' },
            { account: '2410', amount: -24, description: null },
          ],
        },
      ],
      warnings: [{ code: 'customer.open-invoice', message: warning }],
    }),
  ];
}

const same = (shown: EffectStep[], now: EffectStep[]) => {
  expect(effectChanges(shown, now)).toEqual([]);
  expect(sameEffect(shown, now)).toBe(true);
};

/** Different, and told as exactly these rows. */
const differs = (shown: EffectStep[], now: EffectStep[], ...rows: { path: string; before: unknown; after: unknown }[]) => {
  expect(sameEffect(shown, now)).toBe(false);
  expect(effectChanges(shown, now)).toEqual(rows);
};

/** Different, whatever the rows say. */
const different = (shown: EffectStep[], now: EffectStep[]) => {
  expect(sameEffect(shown, now)).toBe(false);
  expect(effectChanges(shown, now)).not.toEqual([]);
};

describe('RV48: only the drawn number differs', () => {
  it('is the same effect: in keys, number members, the entry and a line description', () => {
    same(invoice('SI-1'), invoice('SI-2'));
    same(invoice('1200'), invoice('1201'));
  });

  it('is the same effect when the new number is longer', () => {
    same(invoice('SI-9', { warning: 'Nothing special.' }), invoice('SI-10', { warning: 'Nothing special.' }));
  });

  it('reads the number in the text of a warning, also at the end of a sentence', () => {
    same(invoice('SI-1', { warning: 'There is a gap before SI-1.' }), invoice('SI-2', { warning: 'There is a gap before SI-2.' }));
  });

  it('follows the number into a later step, which did not draw it', () => {
    const settled = (no: string) => [
      ...invoice(no),
      step({ command: 'payment.apply', events: [{ stream: `sales.invoice/${DEMO}:${no}`, type: 'payment.applied', data: { invoiceNo: no, amount: 124 } }] }),
    ];
    same(settled('SI-1'), settled('SI-2'));
  });

  it('replaces the number in the key of a saved record and in members named number', () => {
    const saved = (no: string) => [step({ numbers: drew(no), records: [{ record: `sales.quote/${DEMO}:${no}`, version: 1, data: { number: no } }] })];
    same(saved('Q-1'), saved('Q-2'));
  });

  it('compares the numbers by series and order, not by sequence or value', () => {
    same([step({ numbers: [{ series: 'SALES-INV', sequence: 1, value: 'SI-1' }] })], [step({ numbers: [{ series: 'SALES-INV', sequence: 9, value: 'SI-9' }] })]);
    different([step({ numbers: [{ series: 'SALES-INV', sequence: 1, value: 'SI-1' }] })], [step({ numbers: [{ series: 'SALES-CM', sequence: 1, value: 'SI-1' }] })]);
    different([step({ numbers: drew('SI-1') })], [step({ numbers: drew('SI-1', 'SI-2') })]);
  });

  it('takes the longest number first, so a short one inside it is not found', () => {
    const two = (invoiceNo: string) => [step({ numbers: drew('1', invoiceNo), events: [{ stream: `sales.invoice/${DEMO}:${invoiceNo}`, type: 'x', data: { no: invoiceNo } }] })];
    same(two('SI-1'), two('SI-2'));
  });
});

describe('RV49: a real change behind a number', () => {
  it('tells another account, though the drawn number is the same text', () => {
    // Drawn 1200 -> 1201, and the account 1200 -> 1201 with it: exactly what a careless replacement hides.
    differs(
      invoice('1200'),
      invoice('1201', { account: '1201' }),
      { path: 'steps[1].events[0].data.receivablesAccount', before: '1200', after: '1201' },
      { path: 'steps[1].journalEntries[0].lines[0].account', before: '1200', after: '1201' },
    );
  });

  it('does not take account 1200 for the number when only the number changed', () => {
    different(invoice('1200', { account: '1200' }), invoice('1201', { account: '1201' }));
    same(invoice('1200', { account: '1200' }), invoice('1201', { account: '1200' }));
  });

  it('tells SI-11 from SI-10 when SI-1 was drawn', () => {
    differs(
      invoice('SI-1'),
      invoice('SI-2', { warning: 'The customer also has SI-11 open.' }),
      { path: 'steps[1].warnings[0].message', before: 'The customer also has SI-10 open.', after: 'The customer also has SI-11 open.' },
    );
    // SI-1 -> SI-2 with SI-10 -> SI-20: a replacement of part of the text calls these the same.
    different(invoice('SI-1'), invoice('SI-2', { warning: 'The customer also has SI-20 open.' }));
  });

  it.each([
    ['a letter before', 'XSI-1', 'XSI-2'],
    ['a letter after', 'SI-1b', 'SI-2b'],
    ['a letter with a mark after', 'SI-1ä', 'SI-2ä'],
    ['a digit after', 'SI-19', 'SI-29'],
  ])('needs a whole token: %s', (_name, before, after) => {
    different(invoice('SI-1', { warning: `See ${before} too` }), invoice('SI-2', { warning: `See ${after} too` }));
  });

  it('keeps which number is where: two documents that changed places are a change', () => {
    const two = (numbers: string[], first: string, second: string) => [
      step({ numbers: drew(...numbers), events: [{ stream: 's/a', type: 'a', data: { no: first } }, { stream: 's/b', type: 'b', data: { no: second } }] }),
    ];
    same(two(['SI-1', 'SI-2'], 'SI-1', 'SI-2'), two(['SI-2', 'SI-3'], 'SI-2', 'SI-3'));
    different(two(['SI-1', 'SI-2'], 'SI-1', 'SI-2'), two(['SI-2', 'SI-3'], 'SI-3', 'SI-2'));
  });

  it.each<[string, unknown, unknown]>([
    ['an amount', { amount: 1200 }, { amount: 1201 }],
    ['an amount written as text', { amount: '1200' }, { amount: '1201' }],
    ['a quantity', { quantity: 1200 }, { quantity: 1201 }],
    ['an account', { account: '1200' }, { account: '1201' }],
    ['an account whose name ends in No', { accountNo: '1200' }, { accountNo: '1201' }],
    ['a bank account whose name ends in No', { bankAccountNo: '1200' }, { bankAccountNo: '1201' }],
    ['a number that is not text', { lineNo: 1200 }, { lineNo: 1201 }],
    ['a description of a document line', { lines: [{ description: 'Credit of 1200' }] }, { lines: [{ description: 'Credit of 1201' }] }],
    ['a name', { name: '1200' }, { name: '1201' }],
    ['a UUID with the number as a group of its own', { customerId: '00000000-1200-4000-8000-000000000001' }, { customerId: '00000000-1201-4000-8000-000000000001' }],
  ])('never replaces the number in %s', (_name, before, after) => {
    const one = (no: string, data: unknown) => [step({ numbers: drew(no), events: [{ stream: 's/a', type: 'a', data }] })];
    different(one('1200', before), one('1201', after));
    same(one('1200', before), one('1201', before));
  });

  it('never replaces the number inside a UUID in a key', () => {
    const keyed = (no: string, group: string) => [step({ numbers: drew(no), events: [{ stream: `sales.customer/${DEMO}:00000000-${group}-4000-8000-000000000001`, type: 'a', data: {} }] })];
    different(keyed('1200', '1200'), keyed('1201', '1201'));
    same(keyed('1200', '1200'), keyed('1201', '1200'));
  });

  it.each([
    ['a date', '2026', '2027', 'Due on 2026-12-22', 'Due on 2027-12-22'],
    ['an amount with decimals', '1200', '1201', 'Total 1200.00 EUR', 'Total 1201.00 EUR'],
  ])('never replaces the number inside %s in a text', (_name, no, next, before, after) => {
    different(invoice(no, { warning: before }), invoice(next, { warning: after }));
  });
});

describe('RV42: what the table under T26 lists', () => {
  it('is one row for a value that changed', () => {
    differs(invoice('SI-1'), invoice('SI-1', { dueDate: '2027-01-21' }), { path: 'steps[1].events[0].data.dueDate', before: '2027-01-05', after: '2027-01-21' });
  });

  it('shows the values as they are when a number changed too', () => {
    differs(invoice('SI-1'), invoice('SI-2', { dueDate: '2027-01-21' }), { path: 'steps[1].events[0].data.dueDate', before: '2027-01-05', after: '2027-01-21' });
  });

  it('tells null, missing and zero apart', () => {
    const one = (data: Record<string, unknown>) => [step({ events: [{ stream: 's/a', type: 'a', data }] })];
    differs(one({ terms: null }), one({ terms: 0 }), { path: 'steps[0].events[0].data.terms', before: null, after: 0 });
    differs(one({}), one({ terms: 0 }), { path: 'steps[0].events[0].data.terms', before: undefined, after: 0 });
    differs(one({ blocked: true }), one({}), { path: 'steps[0].events[0].data.blocked', before: true, after: undefined });
  });

  it('does not mind the order of members, and minds the order of the steps', () => {
    const one = (data: unknown) => [step({ events: [{ stream: 's/a', type: 'a', data }] })];
    same(one({ a: 1, b: 2 }), one({ b: 2, a: 1 }));
    const [first, second] = invoice('SI-1') as [EffectStep, EffectStep];
    different([first, second], [second, first]);
  });

  it('is one row for what was added or is gone, also in the middle', () => {
    const shown = invoice('SI-1');
    const now = structuredClone(shown);
    const fee = { account: '4000', amount: 1, description: 'Fee' };
    now[1]!.journalEntries[0]!.lines.splice(1, 0, fee);
    differs(shown, now, { path: 'steps[1].journalEntries[0].lines[1]', before: undefined, after: fee });
    differs(now, shown, { path: 'steps[1].journalEntries[0].lines[1]', before: fee, after: undefined });
  });

  it.each(['events', 'records', 'warnings'] as const)('is one row for one more of %s', (list) => {
    const extra = { events: { stream: 's/z', type: 'z', data: {} }, records: { record: 'r/z', version: 1, data: {} }, warnings: { code: 'z', message: 'Z' } }[list];
    const shown = invoice('SI-1');
    const now = structuredClone(shown);
    (now[1]![list] as unknown[]).unshift(extra);
    differs(shown, now, { path: `steps[1].${list}[0]`, before: undefined, after: extra });
  });

  it('is one row for a step that was added', () => {
    const extra = step({ command: 'audit.note', commandId: '33333333-0000-4000-8000-000000000001' });
    differs(invoice('SI-1'), [...invoice('SI-1'), extra], { path: 'steps[2]', before: undefined, after: extra });
  });
});

describe('any order of numbers, any one change (property)', () => {
  /** A small seeded generator (mulberry32), so a failure can be run again. */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };

  /** Every leaf that holds no drawn number, as a function that changes it. */
  function changes(value: unknown, numbers: string[], path = ''): (() => void)[] {
    if (typeof value !== 'object' || value === null) return [];
    return Object.entries(value).flatMap(([key, child]) => {
      const at = `${path}.${key}`;
      if (/\.numbers\.\d+\.(value|sequence)$/.test(at)) return [];
      if (typeof child === 'object' && child !== null) return changes(child, numbers, at);
      if (typeof child === 'string' && numbers.some((n) => child.includes(n))) return [];
      return [() => ((value as Record<string, unknown>)[key] = typeof child === 'number' ? child + 1 : typeof child === 'boolean' ? !child : `${String(child)}~`)];
    });
  }

  it('is the same for other numbers, and never the same after one other change', () => {
    for (let seed = 1; seed <= 150; seed++) {
      const next = random(seed);
      const prefix = ['SI-', '', 'A/', '2026-'][Math.floor(next() * 4)]!;
      const from = 1 + Math.floor(next() * 3000);
      const to = from + 1 + Math.floor(next() * 300);
      const shown = invoice(`${prefix}${from}`, { warning: 'Nothing special.' });
      const now = invoice(`${prefix}${to}`, { warning: 'Nothing special.' });
      expect(sameEffect(shown, now), `seed ${seed}`).toBe(true);
      const all = changes(now, [`${prefix}${to}`]);
      all[Math.floor(next() * all.length)]!();
      expect(sameEffect(shown, now), `seed ${seed}, changed`).toBe(false);
      expect(effectChanges(shown, now), `seed ${seed}, rows`).toHaveLength(1);
    }
  });
});
