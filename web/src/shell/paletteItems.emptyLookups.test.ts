import { adaptCatalog } from '../api/adapt';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries } from './paletteItems';

// #799, review of #871 (minor 9): an empty `lookups` is a server that sent its lookups and has none, not an older server
// that sends no `lookups` at all. With an empty list nothing can be picked in the palette, so a command with a required,
// visible reference and no form view of its own is left out; the rest stay. Without `lookups` every command stays.

const label = (text: string) => ({ en: text, et: text });
const ref = (name: string, entity: string, extra: Partial<FieldMeta> = {}): FieldMeta => ({ name, type: 'reference', required: true, label: label(name), reference: { entity }, ...extra });
const text = (name: string, required = true): FieldMeta => ({ name, type: 'text', required, label: label(name) });
const cmd = (name: string, fields: FieldMeta[]): CommandMeta => ({ name, module: name.split('.')[0]!, label: label(name), fields, simulate: true, scopes: [] });

const commands = [
  cmd('customer.block', [ref('customerId', 'customer')]), // a required, visible reference, no form view: out
  cmd('gadget.rename', [ref('gadgetId', 'gadget'), text('name')]), // the same with its own form view: stays as the view
  cmd('gadget.note', [ref('gadgetId', 'gadget', { required: false }), text('note')]), // optional reference: stays
  cmd('gadget.touch', [ref('gadgetId', 'gadget', { hints: { hidden: true } })]), // hidden reference: stays
  cmd('gadget.create', [text('name')]), // no reference: stays
];
const views: ViewDefinition[] = [{ id: 'gadget.rename-form', version: 1, kind: 'form', title: label('Rename'), command: 'gadget.rename' }];

/** The palette's ids for a catalogue as the adapter reads it from the server's body. */
function paletteIds(body: Record<string, unknown>): string[] {
  const catalog = adaptCatalog({ version: '1', commands: [], queries: [], records: [], ...body });
  const source = { views, commands, userScopes: [] as string[], developer: false, permitted: () => true, ...(catalog.lookups ? { lookups: catalog.lookups } : {}) };
  return paletteEntries(source)
    .map((entry) => entry.id)
    .sort();
}

describe('#799 an empty lookups list', () => {
  it('the adapter keeps an empty list as sent: it is not the same as no list', () => {
    expect(adaptCatalog({ version: '1', lookups: [] }).lookups).toEqual([]);
    expect(adaptCatalog({ version: '1' }).lookups).toBeUndefined();
  });

  it('sent and empty: a command with a required, visible reference and no form view is left out; the others stay', () => {
    expect(paletteIds({ lookups: [] })).toEqual(['gadget.create', 'gadget.note', 'gadget.touch', 'view:gadget.rename-form']);
  });

  it('not sent (an older server): every command is offered as before', () => {
    expect(paletteIds({})).toEqual(['customer.block', 'gadget.create', 'gadget.note', 'gadget.touch', 'view:gadget.rename-form']);
  });
});
