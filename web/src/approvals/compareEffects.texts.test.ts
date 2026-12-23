import { ExactNumber } from '../api/exactJson';
import { effectChanges, type EffectStep } from './compareEffects';

/*
 * Spec docs/specs/approval-review-card.md, RVA26 (#116), written with the implementation: a drawn number is also replaced in
 * the description of a journal entry and in the arguments of a warning, by RV48's rule for whole tokens. And a number is its
 * value, however the server writes it.
 */

const step = (fields: Partial<EffectStep>): EffectStep => ({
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

/** An answer that drew the invoice number `no`. */
const drew = (no: string, fields: Partial<EffectStep>) => [step({ numbers: [{ series: 'SALES-INV', sequence: 1, value: no }], ...fields })];

const entry = (description: string): Partial<EffectStep> => ({ journalEntries: [{ postingDate: '2026-12-22', documentNo: null, description, currency: 'EUR', lines: [] }] });
const warning = (args: Record<string, string>): Partial<EffectStep> => ({ warnings: [{ code: 'sales.look', message: 'Look at the invoice.', args }] });

describe('RVA26: the number in the texts of an entry and of a warning', () => {
  it('is no change in the description of a journal entry', () => {
    expect(effectChanges(drew('SI-10', entry('Invoice SI-10, December')), drew('SI-11', entry('Invoice SI-11, December')))).toEqual([]);
  });

  it('is a change there when it was not the one that was drawn, or only part of a longer one', () => {
    const at = 'steps[0].journalEntries[0].description';
    const paid = [entry('Pays SI-7'), entry('Pays SI-8')] as const;
    expect(effectChanges(drew('SI-10', paid[0]), drew('SI-11', paid[1]))).toEqual([{ path: at, before: 'Pays SI-7', after: 'Pays SI-8' }]);
    const longer = [entry('Pays SI-10'), entry('Pays SI-20')] as const;
    expect(effectChanges(drew('SI-1', longer[0]), drew('SI-2', longer[1]))).toEqual([{ path: at, before: 'Pays SI-10', after: 'Pays SI-20' }]);
  });

  it('is no change in an argument of a warning, whatever the argument is called', () => {
    expect(effectChanges(drew('SI-10', warning({ no: 'SI-10', document: 'SI-10' })), drew('SI-11', warning({ no: 'SI-11', document: 'SI-11' })))).toEqual([]);
  });

  it.each(['account', 'accountNo', 'amount', 'openQuantity', 'dueDate', 'count'])('is a change in %s, which holds no document number though it looks like one', (name) => {
    const changes = effectChanges(drew('1200', warning({ [name]: '1200' })), drew('1201', warning({ [name]: '1201' })));
    expect(changes).toEqual([{ path: `steps[0].warnings[0].args.${name}`, before: '1200', after: '1201' }]);
  });
});

describe('a number is its value', () => {
  const total = (value: unknown) => [step({ events: [{ stream: 'sales.invoice/x:SI-1', type: 'sales.invoice-posted', data: { total: value } }] })];
  const written = (text: string) => new ExactNumber(text);

  it('is the same however it is written', () => {
    for (const same of [1200, written('1200.00'), written('1200.0000'), written('1.2e3'), written('12E+2')]) expect(effectChanges(total(1200), total(same)), String(same)).toEqual([]);
    for (const zero of [0, written('0.00'), written('-0.0'), written('0e7')]) expect(effectChanges(total(0), total(zero)), String(zero)).toEqual([]);
  });

  it('is told by its last digit, also where a number of JavaScript has no room for it', () => {
    const [before, after] = [written('90071992547409.931'), written('90071992547409.932')];
    expect(Number(before.text)).toBe(Number(after.text));
    expect(effectChanges(total(before), total(after))).toEqual([{ path: 'steps[0].events[0].data.total', before, after }]);
  });

  it('is not a text of the same digits, nor its negative', () => {
    expect(effectChanges(total(1200), total('1200'))).toHaveLength(1);
    expect(effectChanges(total(1200), total(-1200))).toHaveLength(1);
  });
});
