import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, FieldMeta, LookupMeta } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries, type PaletteEntry } from './paletteItems';

// #799: the palette (Ctrl+K) must not offer a command whose id nobody can pick there: one with a required, visible
// reference to an entity that has no lookup, and no form view of its own. It is worked out from the metadata the web
// already has (`catalog.lookups`), and only when the server sends `lookups` (an older server sends none: the palette
// stays as it was). Such a command keeps its action on its record.
//
// PaletteSource gains the lookups. The member name used here is `lookups` (as the catalogue's `lookups`); the source is
// passed as a variable so this compiles before the member exists.

const label = (text: string) => ({ en: text, et: text });
const ref = (name: string, entity: string, extra: Partial<FieldMeta> = {}): FieldMeta => ({ name, type: 'reference', required: true, label: label(name), reference: { entity }, ...extra });
const text = (name: string, required = true): FieldMeta => ({ name, type: 'text', required, label: label(name) });
const cmd = (name: string, fields: FieldMeta[]): CommandMeta => ({ name, module: name.split('.')[0]!, label: label(name), fields, simulate: true, scopes: [] });
const formView = (id: string, command: string): ViewDefinition => ({ id, version: 1, kind: 'form', title: label(id), command });

/** The command names the palette offers: a command entry by its id, a view entry by its form's command. */
function offeredCommands(entries: readonly PaletteEntry[], views: readonly ViewDefinition[], names: ReadonlySet<string>): string[] {
  return entries
    .map((e) => (e.id.startsWith('view:') ? views.find((v) => `view:${v.id}` === e.id)?.command : e.id))
    .filter((name): name is string => name !== undefined && names.has(name))
    .sort();
}

function offered(commands: readonly CommandMeta[], views: readonly ViewDefinition[], lookups: readonly LookupMeta[] | undefined): string[] {
  const source = { views, commands, userScopes: [] as string[], developer: false, permitted: () => true, ...(lookups ? { lookups } : {}) };
  return offeredCommands(paletteEntries(source), views, new Set(commands.map((c) => c.name)));
}

describe('#799 paletteEntries leaves out a command whose id cannot be picked (synthetic catalogue)', () => {
  const commands = [
    cmd('gadget.approve', [ref('gadgetId', 'gadget'), text('note', false)]), // no lookup for gadget, no form view: out
    cmd('gadget.retire', [ref('gadgetId', 'gadget'), text('reason')]), // the same, with more fields: out
    cmd('gadget.rename', [ref('gadgetId', 'gadget'), text('name')]), // no lookup, but its own form view: stays
    cmd('customer.block', [ref('customerId', 'customer')]), // customer has a lookup: stays
    cmd('gadget.note', [ref('gadgetId', 'gadget', { required: false }), text('note')]), // the reference is optional: stays
    cmd('gadget.touch', [ref('gadgetId', 'gadget', { hints: { hidden: true } })]), // the reference is hidden: stays
    cmd('gadget.create', [text('name')]), // no reference at all: stays
  ];
  const views = [formView('gadget.rename-form', 'gadget.rename')];
  const lookups: LookupMeta[] = [{ entity: 'customer', filters: [] }, { entity: 'vendor', filters: [] }];

  it('with lookups: leaves out the commands with a required, visible reference to an entity without a lookup and no form view', () => {
    const shown = offered(commands, views, lookups);

    expect(shown).not.toContain('gadget.approve');
    expect(shown).not.toContain('gadget.retire');
  });

  it('with lookups: keeps a form view, a reference with a lookup, an optional or hidden reference, and no reference', () => {
    expect(offered(commands, views, lookups)).toEqual(['customer.block', 'gadget.create', 'gadget.note', 'gadget.rename', 'gadget.touch']);
  });

  it('a command with a form view stays as its view entry', () => {
    const source = { views, commands, userScopes: [] as string[], developer: false, permitted: () => true, lookups };
    const ids = paletteEntries(source).map((e) => e.id);

    expect(ids).toContain('view:gadget.rename-form');
    expect(ids).not.toContain('gadget.approve');
  });

  it('control: an older server sends no lookups, so every command is offered as before', () => {
    expect(offered(commands, views, undefined)).toEqual(['customer.block', 'gadget.approve', 'gadget.create', 'gadget.note', 'gadget.rename', 'gadget.retire', 'gadget.touch']);
  });
});

describe('#799 on the real contracts/ui-metadata.json', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const names = new Set(catalog.commands.map((c) => c.name));
  // The shipped form views that matter here: bank-entry.propose has one (BankViews.Propose), so it stays.
  const views: ViewDefinition[] = [formView('sales.invoice', 'sales.post-invoice'), formView('bank-entry.propose', 'bank-entry.propose')];
  const nine = [
    'bank-import.confirm',
    'bank-import.reject',
    'e-invoice.accept-duplicate',
    'e-invoice.assign-vendor',
    'e-invoice.discard-inbound',
    'e-invoice.propose-purchase-invoice',
    'e-invoice.reopen-inbound',
    'project-entry.reject',
    'project-entry.reverse',
  ];
  const withActions = new Set((catalog.records ?? []).flatMap((r) => (r.actions ?? []).map((a) => a.command)));

  it('precondition: the server sends lookups, the nine are in the catalogue and offered without lookups', () => {
    expect(catalog.lookups?.length ?? 0).toBeGreaterThan(0);
    for (const name of nine) expect(names.has(name), `${name} in the catalogue`).toBe(true);
    const before = offered(catalog.commands, views, undefined);
    for (const name of nine) expect(before, `${name} is offered today`).toContain(name);
  });

  it('the nine commands named in the issue are no longer offered', () => {
    const shown = offered(catalog.commands, views, catalog.lookups ?? []);

    expect(nine.filter((name) => shown.includes(name))).toEqual([]);
    if (names.has('sales.discard-invoice-draft')) expect(shown).not.toContain('sales.discard-invoice-draft');
  });

  it('every command taken out of the palette keeps its action on a record', () => {
    const before = offered(catalog.commands, views, undefined);
    const after = new Set(offered(catalog.commands, views, catalog.lookups ?? []));
    const removed = before.filter((name) => !after.has(name));

    expect(removed.length).toBeGreaterThanOrEqual(nine.length);
    expect(removed.filter((name) => !withActions.has(name)), 'removed from the palette but no record offers it').toEqual([]);
  });

  it('keeps bank-entry.propose (its own form view) and commands whose reference has a lookup', () => {
    const lookups = catalog.lookups ?? [];
    const source = { views, commands: catalog.commands, userScopes: [] as string[], developer: false, permitted: () => true, lookups };
    const ids = paletteEntries(source).map((e) => e.id);

    expect(ids).toContain('view:bank-entry.propose');
    expect(ids).toContain('view:sales.invoice');
    expect(ids).toContain('sales.post-credit-memo'); // invoiceNo → sales-invoice, which has a lookup
    expect(ids).toContain('customer.create');
  });
});
