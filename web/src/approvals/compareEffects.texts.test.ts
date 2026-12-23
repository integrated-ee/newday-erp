import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { ExactNumber } from '../api/exactJson';
import type { ContractSchema } from '../contracts/types';
import { drawsReference, effectChanges, type EffectStep } from './compareEffects';

/*
 * Spec docs/specs/approval-review-card.md, RVA26, RVA45 and RVA46 (#116), written with the implementation: a drawn number is
 * also replaced in the description of a journal entry, in the arguments of a warning and as it is written in a key, by RV48's
 * rule for whole tokens, and a payment reference that is made from it is another one with it. And a number is its value,
 * however the server writes it.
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

describe('RVA46: a number is also found as it is written in a key', () => {
  /** A step with this at the end of the keys of its stream and its record. */
  const keyed = (part: string): Partial<EffectStep> => ({
    events: [{ stream: `sales.invoice/0d000000-0000-4000-8000-000000000001:${part}`, type: 'sales.invoice-posted', data: {} }],
    records: [{ record: `acme.text/0d000000-0000-4000-8000-000000000001:sales-invoice:${part}`, version: 1, data: {} }],
  });
  const paths = (changes: readonly { path: string }[]) => changes.map(({ path }) => path);
  const both = ['steps[0].events[0].stream', 'steps[0].records[0].record'];

  it.each([
    ['2026/7', '2026%2F7', '2026/8', '2026%2F8'],
    ['Müük: 7', 'M%C3%BC%C3%BCk%3A%207', 'Müük: 8', 'M%C3%BC%C3%BCk%3A%208'],
  ])('%s is %s there, and no change', (before, keyBefore, after, keyAfter) => {
    expect(effectChanges(drew(before, keyed(keyBefore)), drew(after, keyed(keyAfter)))).toEqual([]);
  });

  it('is a change when the key names another document, whose number has the drawn one in it', () => {
    expect(paths(effectChanges(drew('2026/7', keyed('2026%2F70')), drew('2026/8', keyed('2026%2F80'))))).toEqual(both);
  });

  it('is a change when the parts of the key are others, though they read the same in a row', () => {
    expect(paths(effectChanges(drew('SI-1', keyed('A%3AB')), drew('SI-1', keyed('A:B'))))).toEqual(both);
  });

  it('is a change when a part without the number is written another way', () => {
    expect(paths(effectChanges(drew('SI-1', keyed('A%20B:SI-1')), drew('SI-2', keyed('A B:SI-2'))))).toEqual(both);
  });

  it('is compared as it is when it is no such text', () => {
    expect(effectChanges(drew('SI-1', keyed('50%:SI-1')), drew('SI-2', keyed('50%:SI-2')))).toEqual([]);
    expect(paths(effectChanges(drew('SI-1', keyed('50%')), drew('SI-2', keyed('60%'))))).toEqual(both);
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

describe('RVA45: the payment reference of an open item is made from the number of its document', () => {
  type Data = Record<string, unknown>;
  const event = (type: string, stream: string, data: Data): Partial<EffectStep> => ({ events: [{ stream, type, data }] });
  /** The open item of a document, as the server opens it with the posting. */
  const opened = (documentNo: string, paymentReference: string | null, more: Data = {}) =>
    event('payments.item-opened', `payments.open-item/x:${documentNo}`, { documentNo, kind: 'sales-invoice', amount: 124, paymentReference, ...more });
  const reference = (before: unknown, after: unknown, member = 'paymentReference') => [{ path: `steps[0].events[0].data.${member}`, before, after }];

  it.each([
    ['13', '26'],
    ['RF82SI1', 'RF55SI2'],
  ])('%s is no change when another document took the number', (before, after) => {
    expect(effectChanges(drew('SI-1', opened('SI-1', before)), drew('SI-2', opened('SI-2', after)))).toEqual([]);
  });

  it('is a change when the number is the same one', () => {
    expect(effectChanges(drew('SI-1', opened('SI-1', '13')), drew('SI-1', opened('SI-1', 'RF82SI1')))).toEqual(reference('13', 'RF82SI1'));
  });

  it('is a change when only one of the two has a reference', () => {
    expect(effectChanges(drew('SI-1', opened('SI-1', '13')), drew('SI-2', opened('SI-2', null)))).toEqual(reference('13', null));
    expect(effectChanges(drew('SI-1', opened('SI-1', null)), drew('SI-2', opened('SI-2', '26')))).toEqual(reference(null, '26'));
  });

  it('is a change when the document is one that was there before', () => {
    expect(effectChanges(drew('SI-1', opened('SI-7', '78')), drew('SI-2', opened('SI-7', '79')))).toEqual(reference('78', '79'));
    // The number was drawn when the card was opened; now it is that of another document.
    expect(effectChanges(drew('SI-1', opened('SI-1', '13')), drew('SI-2', opened('SI-1', '26')))).toEqual(expect.arrayContaining(reference('13', '26')));
  });

  it('is a change when its own document kept the number, though another one drawn beside it moved', () => {
    const both = (receipt: string, paymentReference: string) => [
      step({ ...opened('SI-1', paymentReference), numbers: [{ series: 'RECEIPT', sequence: 1, value: receipt }, { series: 'SALES-INV', sequence: 1, value: 'SI-1' }] }),
    ];
    expect(effectChanges(both('R-1', '13'), both('R-2', '13'))).toEqual([]);
    expect(effectChanges(both('R-1', '13'), both('R-2', '26'))).toEqual(reference('13', '26'));
  });

  it('is no reason to leave out what else changed', () => {
    const due = (no: string, paymentReference: string, dueDate: string) => drew(no, opened(no, paymentReference, { dueDate }));
    expect(effectChanges(due('SI-1', '13', '2027-01-05'), due('SI-2', '26', '2027-01-21'))).toEqual(reference('2027-01-05', '2027-01-21', 'dueDate'));
  });

  it.each([
    ['sales.invoice-posted', 'sales.invoice'],
    ['payments.payment-recorded', 'payments.payment'],
  ])('is not the reference that a person typed: in %s it is compared whatever number was drawn', (type, category) => {
    const typed = (no: string, text: string) => drew(no, event(type, `${category}/x:${no}`, { no, reference: text }));
    expect(effectChanges(typed('SI-1', '13'), typed('SI-2', '13'))).toEqual([]);
    expect(effectChanges(typed('SI-1', '13'), typed('SI-2', '26'))).toEqual(reference('13', '26', 'reference'));
  });

  it('is not a member of that name in another event, which can be made from anything', () => {
    const paid = (documentNo: string, paymentReference: string) => drew(documentNo, event('acme.paid', `acme.payment/x:${documentNo}`, { documentNo, paymentReference }));
    expect(effectChanges(paid('SI-1', '13'), paid('SI-2', '26'))).toEqual(reference('13', '26'));
  });

  it('is nothing that a command can hold, by the contracts', () => {
    const { commands, events } = JSON.parse(readFileSync(resolve(__dirname, '../../../contracts/ui-metadata.json'), 'utf-8')) as Record<'commands' | 'events', { name: string; schema: ContractSchema }[]>;
    const has = (schema: ContractSchema | undefined, name: string): boolean =>
      schema !== undefined && (Object.hasOwn(schema.properties ?? {}, name) || has(schema.items, name) || Object.values(schema.properties ?? {}).some((inner) => has(inner, name)));
    expect(commands.filter(({ schema }) => has(schema, 'reference')).map(({ name }) => name)).toEqual(expect.arrayContaining(['sales.post-invoice', 'payment.record-received']));
    expect(commands.filter(({ schema }) => has(schema, 'paymentReference')).map(({ name }) => name)).toEqual([]);
    expect(Object.keys(events.find(({ name }) => name === 'payments.item-opened')!.schema.properties!)).toEqual(expect.arrayContaining(['documentNo', 'paymentReference']));
  });

  it('is told beside the number, only where there is one', () => {
    expect(drawsReference(drew('SI-1', opened('SI-1', '13')))).toBe(true);
    expect(drawsReference(drew('SI-1', opened('SI-1', null)))).toBe(false);
    expect(drawsReference(drew('SI-1', opened('SI-7', '78')))).toBe(false);
    expect(drawsReference(drew('SI-1', entry('Invoice SI-1')))).toBe(false);
  });
});
