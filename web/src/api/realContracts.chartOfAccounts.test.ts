import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta, QueryMeta, RecordMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// The chart of accounts on the REAL generated metadata (docs/specs/chart-of-accounts.md A1-A11, A19).
// contracts/ui-metadata.json is generated from the C# row, view and command records (design rule 5); the list,
// the record and the forms are generic, so what a person sees and can do is exactly what this metadata says.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function query(name: string): QueryMeta {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}; it has ${catalog.queries.map((x) => x.name).join(', ')}`);
  return q;
}
function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}; it has ${(catalog.records ?? []).map((x) => x.entity).join(', ')}`);
  return r;
}
function column(fields: readonly FieldMeta[], name: string): FieldMeta {
  const f = fields.find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name}; there are ${fields.map((x) => x.name).join(', ')}`);
  return f;
}

describe('real contracts: the chart of accounts list (A1-A5)', () => {
  const list = () => query('account.list');

  it('is a list of accounts titled Chart of accounts / Kontoplaan; a row opens the account by its number', () => {
    expect(list().entity).toBe('account');
    expect(list().label).toEqual({ en: 'Chart of accounts', et: 'Kontoplaan' });
    expect(column(list().columns, 'id').hints?.hidden).toBe(true);
  });

  it('shows number, name, category, blocked, direct posting and the balance as money, labelled in both languages', () => {
    const visible = list().columns.filter((c) => !c.hints?.hidden);
    expect(visible.map((c) => c.name)).toEqual(['no', 'name', 'category', 'blocked', 'directPosting', 'balance']);
    for (const c of visible) {
      expect(c.label.en, c.name).toBeTruthy();
      expect(c.label.et, c.name).toBeTruthy();
    }
    expect(column(list().columns, 'no').label).toEqual({ en: 'No.', et: 'Nr' });
    expect(column(list().columns, 'balance')).toMatchObject({ type: 'money', label: { en: 'Balance', et: 'Saldo' } });
    expect(column(list().columns, 'blocked').type).toBe('boolean');
  });

  it('names every category in both languages', () => {
    const category = column(list().columns, 'category');
    expect(category.type).toBe('enum');
    expect((category.options ?? []).map((o) => o.value)).toEqual(['asset', 'liability', 'equity', 'income', 'expense']);
    for (const option of category.options ?? []) {
      expect(option.label.et, option.value).toBeTruthy();
      expect(option.label.et, option.value).not.toBe(option.value);
    }
  });
});

describe('real contracts: the account record (A6-A9)', () => {
  const account = () => record('account');

  it('is titled by its name, numbered by its number, with History; it is not a document', () => {
    expect(account()).toMatchObject({ stream: 'finance.account', titleField: 'name', numberField: 'no', history: true });
    expect(account().journal ?? false).toBe(false);
    expect(account().label).toEqual({ en: 'G/L account', et: 'Pearaamatukonto' });
  });

  it('shows its fields and balance', () => {
    expect(account().fields.map((f) => f.name)).toEqual(expect.arrayContaining(['no', 'name', 'category', 'directPosting', 'blocked', 'balance']));
    expect(column(account().fields, 'balance').type).toBe('money');
  });

  it('lists its journal lines (the drill-down from the balance)', () => {
    const lines = (account().related ?? []).find((r) => r.query === 'account.journal-line-list');
    expect(lines).toMatchObject({ filter: 'account', label: { en: 'Journal lines', et: 'Kanderead' } });
    const columns = query('account.journal-line-list').columns.filter((c) => !c.hints?.hidden).map((c) => c.name);
    expect(columns).toEqual(expect.arrayContaining(['postingDate', 'documentNo', 'description', 'debit', 'credit']));
    expect(column(query('account.journal-line-list').columns, 'debit').type).toBe('money');
  });

  it('offers Edit / Muuda: account.update prefilled from the record with its version', () => {
    const edit = (account().actions ?? []).find((a) => a.command === 'account.update');
    expect(edit?.label).toEqual({ en: 'Edit', et: 'Muuda' });
    expect(edit?.prefill).toMatchObject({ no: '$self', name: 'name', category: 'category', directPosting: 'directPosting', blocked: 'blocked', expectedVersion: '$version' });
  });
});

describe('real contracts: creating and changing accounts (A10, A11)', () => {
  it('account.create and account.update need setup.admin, so the accountant sees neither New nor Edit', () => {
    expect(command('account.create').scopes).toEqual(['setup.admin']);
    expect(command('account.update').scopes).toEqual(['setup.admin']);
  });

  it('account.update picks the account from the account lookup', () => {
    expect(column(command('account.update').fields, 'no')).toMatchObject({ type: 'reference', reference: { entity: 'account' }, required: true });
  });
});

describe('real contracts: account lookups (A19, #227)', () => {
  it('a purchase line picks only accounts it may post to', () => {
    const lines = column(command('purchase.post-invoice').fields, 'lines');
    // Changed for docs/specs/orders.md (O1, OR201): `account` is optional in the contract, because a line matched to a
    // receipt takes its accounts from the order setup; an unmatched line without one is refused
    // purchase-invoice.account-required. The picker still offers only accounts the line may post to.
    expect(column(lines.fields ?? [], 'account')).toMatchObject({ type: 'reference', reference: { entity: 'posting-account' }, required: false });
  });
});
