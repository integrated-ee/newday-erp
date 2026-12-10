import type { CommandMeta, ContractCatalog } from '../contracts/types';
import { applyFieldHints } from './fieldHints';
import { validateView, type ViewDefinition } from './viewDefinition';

// Spec docs/specs/slice-4/ui-hints.md UH27 (#199): amounts are money in the contract now. A view (shipped before #199,
// or designed by a tenant) that still hints the same currency field must keep working — validateView drops a whole
// view on any issue — while a hint that contradicts the contract is still refused.

const invoice: CommandMeta = {
  name: 'sales.post-invoice',
  module: 'sales',
  label: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
  simulate: true,
  fields: [
    { name: 'commandId', type: 'id', required: true, label: { en: 'Command id', et: 'Käsu id' } },
    { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
    { name: 'otherCurrency', type: 'text', required: false, label: { en: 'Other currency', et: 'Muu valuuta' } },
    { name: 'fee', type: 'money', required: false, label: { en: 'Fee', et: 'Tasu' } },
    {
      name: 'lines',
      type: 'lines',
      required: true,
      label: { en: 'Lines', et: 'Read' },
      fields: [
        { name: 'quantity', type: 'decimal', scale: 6, required: true, label: { en: 'Quantity', et: 'Kogus' } },
        { name: 'unitPrice', type: 'money', currencyField: 'currency', required: true, label: { en: 'Unit price', et: 'Ühiku hind' } },
      ],
    },
  ],
};

const catalog: ContractCatalog = { version: 'test', commands: [invoice], queries: [] };

const view = (fieldHints: ViewDefinition['fieldHints']): ViewDefinition => ({
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  fieldHints,
});

describe('UH27 a currency hint on a field the contract already makes money', () => {
  it('naming the same currency field is accepted (no issue, the view stays usable)', () => {
    expect(validateView(view({ 'lines[].unitPrice': { currencyField: 'currency' } }), catalog)).toEqual([]);
  });

  it('naming another currency field is refused', () => {
    const issues = validateView(view({ 'lines[].unitPrice': { currencyField: 'otherCurrency' } }), catalog);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.invalid-shape', path: 'fieldHints.lines[].unitPrice.currencyField' }));
  });

  it('on money in the base currency (no currency field) it is refused: the contract says base currency', () => {
    const issues = validateView(view({ fee: { currencyField: 'currency' } }), catalog);
    expect(issues).toContainEqual(expect.objectContaining({ code: 'view.invalid-shape', path: 'fieldHints.fee.currencyField' }));
  });

  it('the accepted hint changes nothing: the field stays as the contract says', () => {
    const hinted = applyFieldHints(invoice, view({ 'lines[].unitPrice': { currencyField: 'currency' } }));
    const unitPrice = hinted.fields.find((f) => f.name === 'lines')!.fields!.find((f) => f.name === 'unitPrice');
    expect(unitPrice).toEqual(invoice.fields[4]!.fields![1]);
  });
});
