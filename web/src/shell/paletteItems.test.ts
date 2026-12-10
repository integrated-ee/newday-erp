import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, RecordData, RecordMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { canRun } from '../auth/permissions';
import { DEV_USERS } from '../auth/devUsers';
import { actionsFor } from '../records/recordModel';
import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries } from './paletteItems';
import { foldText, searchPalette, type PaletteItem } from './paletteSearch';

// docs/specs/explain-palette-et.md E22-E26 (#243, #244), on the REAL generated contracts (design rule 5: palette
// words are metadata) and views shaped like the ones the modules ship. An Estonian accountant types "arve"; every
// form is listed once; nobody is offered a command they may not run.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const admin = DEV_USERS.find((u) => u.email === 'admin@dev')!.scopes;
const accountant = DEV_USERS.find((u) => u.email === 'accountant@dev')!.scopes;

const form = (id: string, command: string, en: string, et: string): ViewDefinition => ({ id, version: 1, kind: 'form', title: { en, et }, command });
const views: ViewDefinition[] = [
  form('customer.create', 'customer.create', 'Create customer', 'Loo klient'),
  form('customer.update', 'customer.update', 'Change customer', 'Muuda klienti'),
  form('sales.invoice', 'sales.post-invoice', 'New sales invoice', 'Uus müügiarve'),
  form('sales.credit-memo', 'sales.post-credit-memo', 'Credit memo', 'Kreeditarve'),
  { id: 'sales.invoice-list', version: 1, kind: 'grid', title: { en: 'Sales invoices', et: 'Müügiarved' }, query: 'sales.invoice-list' },
  { id: 'account.list', version: 1, kind: 'grid', title: { en: 'Chart of accounts', et: 'Kontoplaan' }, query: 'account.list' },
  // E29: the invoice and credit memo lists, grids without keywords (found only inside the word "arve").
  { id: 'purchase.invoice-list', version: 1, kind: 'grid', title: { en: 'Purchase invoices', et: 'Ostuarved' }, query: 'purchase.invoice-list' },
  { id: 'sales.credit-memo-list', version: 1, kind: 'grid', title: { en: 'Sales credit memos', et: 'Müügi kreeditarved' }, query: 'sales.credit-memo-list' },
];

const entries = (userScopes: readonly string[], developer = false) => paletteEntries({ views, commands: catalog.commands, userScopes, developer });
const ids = (list: readonly PaletteItem[]) => list.map((e) => e.id);

describe('E22: "arve" finds invoices (real contracts)', () => {
  it.each(['et', 'en'] as const)('"arve" in the %s UI finds the sales invoice form and the purchase invoice', (locale) => {
    const found = ids(searchPalette(entries(admin), 'arve', locale));
    expect(found).toContain('view:sales.invoice');
    expect(found).toContain('purchase.post-invoice');
  });

  it('case and diacritics do not matter: "ARVE", "Müügiarve", "muugiarve"', () => {
    for (const query of ['ARVE', 'Müügiarve', 'muugiarve']) {
      expect(ids(searchPalette(entries(admin), query, 'et')), query).toContain('view:sales.invoice');
    }
  });

  it('"uus arve" ranks the new sales invoice first', () => {
    expect(ids(searchPalette(entries(admin), 'uus arve', 'et'))[0]).toBe('view:sales.invoice');
  });

  it('"käibemaks" and "kaibemaks" find the tax category and tax rate commands for an admin', () => {
    for (const query of ['käibemaks', 'kaibemaks']) {
      const found = ids(searchPalette(entries(admin), query, 'et'));
      expect(found, query).toEqual(expect.arrayContaining(['tax.create-category', 'tax.set-rate']));
    }
  });

  it('the generated metadata carries the Estonian palette words for both invoice commands', () => {
    const words = (name: string) => (catalog.commands.find((c) => c.name === name)?.keywords?.et ?? []).join(' ');
    expect(words('sales.post-invoice')).toMatch(/\barve\b/);
    expect(words('purchase.post-invoice')).toMatch(/\barve\b/);
  });
});

describe('E23: each form once', () => {
  it('a command with a form view is listed only as the view', () => {
    const list = ids(entries(admin));
    for (const [view, command] of [
      ['view:customer.create', 'customer.create'],
      ['view:customer.update', 'customer.update'],
      ['view:sales.invoice', 'sales.post-invoice'],
      ['view:sales.credit-memo', 'sales.post-credit-memo'],
    ]) {
      expect(list).toContain(view);
      expect(list).not.toContain(command);
    }
    // A command without a form view is still listed as a command.
    expect(list).toContain('purchase.post-invoice');
  });

  it('the view is found by its command\'s label too ("post sales invoice", "kinnita müügiarve")', () => {
    const postLabel = catalog.commands.find((c) => c.name === 'sales.post-invoice')!.label;
    expect(ids(searchPalette(entries(admin), postLabel.en, 'en'))[0]).toBe('view:sales.invoice');
    expect(ids(searchPalette(entries(admin), postLabel.et, 'et'))[0]).toBe('view:sales.invoice');
  });

  it('every entry id and every target is unique', () => {
    const list = entries(admin, true);
    expect(new Set(list.map((e) => e.id)).size).toBe(list.length);
    expect(new Set(list.map((e) => e.to)).size).toBe(list.length);
  });

  it('entries go to the view or to the command form', () => {
    const list = entries(admin);
    expect(list.find((e) => e.id === 'view:sales.invoice')?.to).toBe('/views/sales.invoice');
    expect(list.find((e) => e.id === 'purchase.post-invoice')?.to).toBe('/commands/purchase.post-invoice');
  });
});

describe('E24: the widget catalog is for developers', () => {
  it('is listed in development only', () => {
    expect(ids(entries(admin, true))).toContain('nav.catalog');
    expect(ids(entries(admin, false))).not.toContain('nav.catalog');
    expect(searchPalette(entries(admin, false), 'widget', 'en')).toEqual([]);
  });
});

describe('E25: only what the user may run', () => {
  it('the accountant is not offered setup commands; the admin is', () => {
    const forAccountant = ids(entries(accountant));
    const forAdmin = ids(entries(admin));
    for (const setup of ['account.create', 'company.create', 'tax.set-rate', 'period.reopen', 'currency.create']) {
      expect(forAccountant, setup).not.toContain(setup);
      expect(forAdmin, setup).toContain(setup);
    }
    expect(forAccountant).toContain('view:sales.invoice');
    expect(forAccountant).toContain('purchase.post-invoice');
  });

  it('a form view of a command the user may not run is not offered', () => {
    const setupForm = form('account.new', 'account.create', 'New G/L account', 'Uus pearaamatukonto');
    const list = paletteEntries({ views: [...views, setupForm], commands: catalog.commands, userScopes: accountant, developer: false });
    expect(ids(list)).not.toContain('view:account.new');
  });

  it('a grid view is offered to everyone who may read (no command)', () => {
    expect(ids(entries(accountant))).toContain('view:account.list');
  });

  it('a user with no scopes sees no commands at all', () => {
    expect(entries([]).filter((e) => e.kind === 'command')).toEqual([]);
  });
});

describe('canRun (E25, E26)', () => {
  const command = (scopes?: string[]): CommandMeta => ({ name: 'x.do', module: 'x', label: { en: 'Do', et: 'Tee' }, fields: [], simulate: false, ...(scopes ? { scopes } : {}) });

  it('needs every listed scope', () => {
    expect(canRun(command(['setup.admin']), admin)).toBe(true);
    expect(canRun(command(['setup.admin']), accountant)).toBe(false);
    expect(canRun(command(['sales.post', 'setup.admin']), accountant)).toBe(false);
  });

  it('a command without listed scopes is offered; an unknown command is not', () => {
    expect(canRun(command(), [])).toBe(true);
    expect(canRun(command([]), [])).toBe(true);
    expect(canRun(undefined, admin)).toBe(false);
  });
});

describe('record actions (E26)', () => {
  const meta: RecordMeta = {
    entity: 'account',
    label: { en: 'G/L account', et: 'Pearaamatukonto' },
    stream: 'finance.account',
    titleField: 'name',
    fields: [],
    actions: [
      { command: 'account.update', prefill: { no: '$self' } },
      { command: 'sales.post-invoice', prefill: {} },
    ],
  };
  const record: RecordData = { id: '1200', entity: 'account', stream: 'finance.account/c:1200', version: 1, values: { name: 'Nõuded' } };
  const permitted = (scopes: readonly string[]) => (name: string) => canRun(catalog.commands.find((c) => c.name === name), scopes);

  it('an action whose command the user may not run is not offered', () => {
    expect(actionsFor(meta, record, permitted(accountant)).map((a) => a.command)).toEqual(['sales.post-invoice']);
    expect(actionsFor(meta, record, permitted(admin)).map((a) => a.command)).toEqual(['account.update', 'sales.post-invoice']);
  });
});

describe('E29: "arve" finds the invoice lists inside their compound words, after the prefix matches', () => {
  const lists = ['view:sales.invoice-list', 'view:purchase.invoice-list', 'view:sales.credit-memo-list'];
  // An entry "has a word starting with arve" when one of its label or keyword words (either language) does. Words
  // are split here at anything that is not a letter or digit, so compound words like "müügiarved" stay whole.
  const words = (e: PaletteItem) =>
    [e.label.en, e.label.et, ...(e.keywords?.en ?? []), ...(e.keywords?.et ?? []), e.id, e.detail ?? '']
      .flatMap((text) => foldText(text).split(/[^a-z0-9]+/))
      .filter((w) => w !== '');
  const hasWordStarting = (e: PaletteItem, prefix: string) => words(e).some((w) => w.startsWith(prefix));

  it('the three grid views carry no keyword and no word starting with "arve" (the premise of the scenario)', () => {
    const all = entries(admin);
    for (const id of lists) {
      const entry = all.find((e) => e.id === id);
      expect(entry, id).toBeDefined();
      expect(hasWordStarting(entry!, 'arve'), id).toBe(false);
    }
  });

  it('"arve" (UI et) finds all three lists', () => {
    const found = ids(searchPalette(entries(admin), 'arve', 'et'));
    expect(found).toEqual(expect.arrayContaining(lists));
  });

  it('the lists rank after every entry that has a word starting with "arve" (sales and purchase invoice first)', () => {
    const result = searchPalette(entries(admin), 'arve', 'et');
    const found = ids(result);
    const prefixed = result.filter((e) => hasWordStarting(e, 'arve')).map((e) => e.id);
    // The sales invoice form and the purchase invoice command are among the prefix matches (E22).
    expect(prefixed).toEqual(expect.arrayContaining(['view:sales.invoice', 'purchase.post-invoice']));
    const lastPrefixed = Math.max(...prefixed.map((id) => found.indexOf(id)));
    for (const id of lists) {
      expect(found.indexOf(id), id).toBeGreaterThan(lastPrefixed);
    }
    // And no inside-word match is interleaved among the prefix matches: the prefix matches are exactly the head.
    expect(found.slice(0, prefixed.length).sort()).toEqual([...prefixed].sort());
  });

  it('"kreeditarve" finds the credit memo list', () => {
    expect(ids(searchPalette(entries(admin), 'kreeditarve', 'et'))).toContain('view:sales.credit-memo-list');
  });

  it('"arve" also finds the lists for the accountant (grids need no command scope)', () => {
    expect(ids(searchPalette(entries(accountant), 'arve', 'et'))).toEqual(expect.arrayContaining(lists));
  });
});

describe('E31: one typo still finds the sales invoice (real contracts, UI en)', () => {
  it.each([
    ['inovice', 'two neighbouring letters swapped'],
    ['invocie', 'two neighbouring letters swapped'],
    ['invoce', 'one letter missing'],
    ['invoicce', 'one letter extra'],
  ])('"%s" (%s) finds the sales invoice entry', (query) => {
    const found = ids(searchPalette(entries(admin), query, 'en'));
    expect(found).toContain('view:sales.invoice');
    expect(found).toContain('purchase.post-invoice');
    // A typo match must not drag in unrelated entries: the chart of accounts has no word near "invoice".
    expect(found).not.toContain('view:account.list');
  });
});
