import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta, QueryMeta, RecordData, RecordMeta } from '../contracts/types';
import { prefillFor } from '../records/recordModel';
import { adaptCatalog, parseJsonExact } from './adapt';

// The web app on the REAL bank contracts of docs/specs/bank-web.md (#370): contracts/ui-metadata.json is generated from
// the C# records (design rule 5) and read the way the browser reads GET /contracts. The screens are generic, so what a
// person can do with a bank entry, a statement or a payment file is exactly what this metadata says.

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function field(c: CommandMeta, name: string): FieldMeta {
  const f = c.fields.find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} has no field ${name}; it has ${c.fields.map((x) => x.name).join(', ')}`);
  return f;
}
function nested(c: CommandMeta, list: string, name: string): FieldMeta {
  const f = (field(c, list).fields ?? []).find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} ${list} have no field ${name}`);
  return f;
}
function query(name: string): QueryMeta {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}
function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}; it has ${(catalog.records ?? []).map((x) => x.entity).join(', ')}`);
  return r;
}

describe('real contracts: bank-entry.post-to-account (BW2-BW19, BW80)', () => {
  it('names the entry and takes lines of account, amount, description, tax category and dimensions, labelled in both languages', () => {
    const post = command('bank-entry.post-to-account');

    expect(post.label).toEqual({ en: 'Post bank entry to account', et: 'Kirjenda pangakanne kontole' });
    expect(field(post, 'entryId').required).toBe(true);
    expect(field(post, 'lines')).toMatchObject({ type: 'lines', required: true });
    expect(nested(post, 'lines', 'account')).toMatchObject({ type: 'reference', reference: { entity: 'posting-account' }, required: true });
    expect(nested(post, 'lines', 'amount')).toMatchObject({ type: 'money', required: false });
    expect(nested(post, 'lines', 'description')).toMatchObject({ type: 'text', required: false });
    expect(nested(post, 'lines', 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: false });
    expect(nested(post, 'lines', 'taxCategory').label).toEqual({ en: 'Tax category', et: 'Maksukategooria' });
  });

  it('the party is an optional customer or vendor picker', () => {
    const post = command('bank-entry.post-to-account');

    expect(field(post, 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' }, required: false });
    expect(field(post, 'vendorId')).toMatchObject({ type: 'reference', reference: { entity: 'vendor' }, required: false });
  });

  it('the reversal takes the entry and a posting date; the rejection an optional reason', () => {
    const reverse = command('bank-entry.reverse-posting');
    expect(reverse.label.et).toBe('Tühista pangakande kirjendus');
    expect(field(reverse, 'postingDate')).toMatchObject({ type: 'date', required: true });

    const reject = command('bank-entry.reject-proposal');
    expect(reject.label).toEqual({ en: 'Reject match proposal', et: 'Lükka sobitamise ettepanek tagasi' });
    expect(field(reject, 'reason').required).toBe(false);
  });
});

describe('real contracts: the bank lists (BW40-BW47)', () => {
  it('bank-entry.list opens bank entries, filters by status with words, ranges by date and amount, newest first', () => {
    const entries = query('bank-entry.list');

    expect(entries.entity).toBe('bank-entry');
    expect(entries.filters).toEqual(expect.arrayContaining(['bankAccount', 'statement', 'status']));
    expect([...(entries.ranges ?? [])].sort()).toEqual(['amount', 'bookingDate']);
    expect(entries.defaultSort).toBe('-bookingDate');
    const status = entries.columns.find((c) => c.name === 'status')!;
    expect(status.options?.map((o) => o.value)).toEqual(['unmatched', 'proposed', 'matched', 'posted', 'duplicate', 'void']);
    expect(status.options?.find((o) => o.value === 'posted')?.label).toEqual({ en: 'Posted to account', et: 'Kirjendatud kontole' });
    expect(entries.columns.find((c) => c.name === 'amount')?.type).toBe('money');
  });

  it('the proposal list opens the entry record; statements, accounts and payment files open their own', () => {
    expect(query('bank-proposal.list').entity).toBe('bank-entry');
    expect(query('bank-statement.list').entity).toBe('bank-statement');
    expect(query('bank-account.list').entity).toBe('company-bank-account');
    expect(query('payment-file.list')).toMatchObject({ entity: 'payment-file', defaultSort: '-executionDate' });
  });
});

describe('real contracts: the bank entry record accepts, rejects, posts and reverses (BW32-BW34)', () => {
  const entry = () => record('bank-entry');

  it('offers each command on the status or proposal kind it fits, with the spec\'s labels', () => {
    const actions = entry().actions ?? [];
    const on = (commandName: string, equals: string) => actions.find((a) => a.command === commandName && a.when?.equals === equals);

    expect(on('payment.record-received', 'record-received')).toMatchObject({ when: { field: 'proposalKind' }, label: { en: 'Accept proposal', et: 'Kinnita ettepanek' } });
    expect(on('payment.record-made', 'record-made')).toMatchObject({ when: { field: 'proposalKind' } });
    expect(on('bank-entry.match-payment', 'link-payment')).toMatchObject({ prefill: { entryId: '$self', paymentNo: 'proposalPaymentNo' } });
    expect(on('bank-entry.reject-proposal', 'proposed')).toMatchObject({ when: { field: 'status' }, label: { en: 'Reject proposal', et: 'Lükka ettepanek tagasi' } });
    expect(on('bank-entry.post-to-account', 'unmatched')).toBeDefined();
    expect(on('bank-entry.post-to-account', 'proposed')).toBeDefined();
    expect(on('bank-entry.unmatch', 'matched')).toBeDefined();
    expect(on('bank-entry.reverse-posting', 'posted')).toMatchObject({ prefill: { entryId: '$self', postingDate: 'bookingDate' } });
    expect(entry()).toMatchObject({ journal: true, numberField: 'postingNo', statusField: 'status' });
  });

  it('"Accept proposal" prefills the payment received from the proposal: party with its name, amount, date, account and the open items', () => {
    const meta = entry();
    const action = (meta.actions ?? []).find((a) => a.command === 'payment.record-received')!;
    const l1: RecordData = {
      id: 'e-1',
      entity: 'bank-entry',
      stream: 'bank.entry/e-1',
      version: 1,
      values: {
        title: 'LHV LHV-2026-11-001 / 1',
        bookingDate: '2026-11-10',
        amount: '434.00',
        paymentAmount: '434.00',
        currency: 'EUR',
        glAccount: '1020',
        reference: '13',
        status: 'proposed',
        proposalKind: 'record-received',
        proposalParty: { id: 'c-1', label: 'Acme OÜ' },
        proposalApplications: [{ documentNo: 'SI-1', amount: '434.00' }],
      },
    };

    const prefill = prefillFor(action, command('payment.record-received'), meta, l1, '2026-12-02');

    expect(prefill).toMatchObject({
      customerId: { id: 'c-1', label: 'Acme OÜ' },
      postingDate: '2026-11-10',
      bankAccount: { id: '1020', label: '1020' },
      amount: '434.00',
      currency: 'EUR',
      reference: '13',
      applications: [{ documentNo: { id: 'SI-1', label: 'SI-1' }, amount: '434.00' }],
    });
    expect(prefill.bankEntryId).toMatchObject({ id: 'e-1' });
  });
});

describe('real contracts: the payment file download (BW51)', () => {
  it('the payment file record offers Download pain.001, hidden when cancelled', () => {
    expect(record('payment-file').downloads).toEqual([
      { id: expect.any(String), route: '/bank/payment-files/{id}', label: { en: 'Download pain.001', et: 'Laadi alla pain.001' }, hideWhen: { field: 'status', equals: 'cancelled' } },
    ]);
  });
});
