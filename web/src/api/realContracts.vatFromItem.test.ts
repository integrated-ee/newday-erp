import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// Spec docs/specs/vat-from-item.md T29-T30 on the REAL generated metadata: the customer and vendor forms are
// generated from customer.create/update and vendor.create/update, so the VAT treatment shows on them exactly when
// the contract has it; the line tax category is optional wherever a line has one.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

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
const lineField = (c: CommandMeta, name: string): FieldMeta => {
  const f = (field(c, 'lines').fields ?? []).find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} lines have no field ${name}`);
  return f;
};

describe('VAT treatment on the customer and vendor forms (T30)', () => {
  it.each([
    ['customer.create', true],
    ['customer.update', false],
    ['vendor.create', true],
    ['vendor.update', false],
  ] as const)('%s has a VAT treatment select of domestic, eu, non-eu (required: %s)', (name, required) => {
    // [SCENARIO] T29/T30 (amended 30 Nov, #194 item 59.1): stated on create (the create form view preselects
    // domestic); on update, empty keeps the party's treatment.
    const treatment = field(command(name), 'vatTreatment');
    expect(treatment).toMatchObject({ type: 'enum', required });
    expect((treatment.options ?? []).map((o) => o.value)).toEqual(['domestic', 'eu', 'non-eu']);
    expect(treatment.label.en).toBe('VAT treatment');
    expect(treatment.label.et).not.toBe('');
    expect(treatment.label.et).not.toBe(treatment.label.en);
  });

  it.each(['customer', 'vendor'])('the %s record shows the VAT treatment', (entity) => {
    const record = (catalog.records ?? []).find((r) => r.entity === entity);
    expect(record, `the real metadata has no record ${entity}`).toBeDefined();
    expect(record!.fields.map((f) => f.name)).toContain('vatTreatment');
  });
});

describe('the line tax category is optional (T29)', () => {
  it.each(['sales.post-invoice', 'sales.create-quote', 'purchase.post-invoice'])('%s: an optional tax category picker', (name) => {
    // [SCENARIO] T29: the live simulation must not wait for it (ADR 0009 item 8 waits only for required fields).
    expect(lineField(command(name), 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: false });
  });

  it('purchase lines have an optional product posting group picker', () => {
    expect(lineField(command('purchase.post-invoice'), 'productGroup')).toMatchObject({ type: 'reference', reference: { entity: 'product-posting-group' }, required: false });
  });
});
