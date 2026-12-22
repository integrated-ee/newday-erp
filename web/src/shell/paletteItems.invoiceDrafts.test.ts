import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries } from './paletteItems';

// #799 after #350 (coordinator): drafts have no lookup, so *Discard invoice draft* leaves the palette (it is offered on
// the draft's record), while *Save invoice draft*, whose draft id is optional (a new draft), stays: it opens the generated
// form and makes a new draft (spec sales-invoice-drafts, Web, Palette). On the real contracts/ui-metadata.json.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const label = (text: string) => ({ en: text, et: text });
const views: ViewDefinition[] = [{ id: 'sales.invoice', version: 1, kind: 'form', title: label('New sales invoice'), command: 'sales.post-invoice' }];
const ids = (lookups: typeof catalog.lookups) =>
  paletteEntries({ views, commands: catalog.commands, userScopes: [], developer: false, permitted: () => true, ...(lookups ? { lookups } : {}) }).map((e) => e.id);

describe('#799 the invoice draft commands in the palette', () => {
  it('precondition: both commands are in the catalogue, and drafts have no lookup', () => {
    const names = catalog.commands.map((c) => c.name);
    expect(names).toContain('sales.discard-invoice-draft');
    expect(names).toContain('sales.save-invoice-draft');
    expect((catalog.lookups ?? []).map((l) => l.entity)).not.toContain('sales-invoice-draft');
  });

  it('Discard invoice draft is not offered; Save invoice draft is', () => {
    const offered = ids(catalog.lookups ?? []);

    expect(offered).not.toContain('sales.discard-invoice-draft');
    expect(offered).toContain('sales.save-invoice-draft');
  });

  it('Discard invoice draft stays an action of the draft record', () => {
    const actions = (catalog.records ?? []).filter((r) => r.entity === 'sales-invoice-draft').flatMap((r) => (r.actions ?? []).map((a) => a.command));

    expect(actions).toContain('sales.discard-invoice-draft');
  });

  it('control: without lookups (an older server) it would be offered', () => {
    expect(ids(undefined)).toContain('sales.discard-invoice-draft');
  });
});
