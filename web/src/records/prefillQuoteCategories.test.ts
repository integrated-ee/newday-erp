import { invoiceMeta, invoiceRecord, salesPostCreditMemo } from '../test/recordFixtures';
import { prefillFor } from './recordModel';

// Spec docs/specs/vat-from-item.md T40 (amended 30 Nov 2026, #194 item 59.6, open question 7 (b)): "Create invoice"
// on an accepted quote copies only the tax categories named on the quote's lines. The quote record carries the named
// category as `taxCategory` (null when the line was defaulted) and the category the line got as
// `effectiveTaxCategory`; the prefill copies the command's line fields by name, so a defaulted line reaches the
// invoice form without a category and the invoice defaults it itself (and records where it came from).

const text = (name: string) => ({ name, type: 'text' as const, required: true, label: { en: name, et: name } });
const ref = (name: string, entity: string) => ({ ...text(name), required: false, type: 'reference' as const, reference: { entity } });

const postInvoice = {
  ...salesPostCreditMemo,
  name: 'sales.post-invoice',
  fields: [
    {
      name: 'lines',
      type: 'lines' as const,
      required: true,
      label: { en: 'Lines', et: 'Read' },
      fields: [text('description'), { ...text('quantity'), type: 'decimal' as const }, { ...text('unitPrice'), type: 'decimal' as const }, ref('productGroup', 'product-posting-group'), ref('taxCategory', 'tax-category')],
    },
  ],
};

const action = { command: 'sales.post-invoice', prefill: { lines: 'lines' } };

const quoteRecord = {
  ...invoiceRecord,
  values: {
    lines: [
      { lineNo: '1', description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: null, effectiveTaxCategory: 'STANDARD', taxRate: '24', amount: '300.00', taxAmount: '72.00' },
      { lineNo: '2', description: 'Books', quantity: '1', unitPrice: '50.00', productGroup: 'SERVICES', taxCategory: 'REDUCED-9', effectiveTaxCategory: 'REDUCED-9', taxRate: '9', amount: '50.00', taxAmount: '4.50' },
    ],
  },
};

describe('Create invoice from a quote copies only named tax categories (T40)', () => {
  it('a defaulted quote line reaches the invoice form without a tax category; a named one keeps it', () => {
    const prefill = prefillFor(action, postInvoice, invoiceMeta, quoteRecord, '2026-11-05') as { lines: Record<string, unknown>[] };

    expect(prefill.lines).toHaveLength(2);
    expect('taxCategory' in prefill.lines[0]!).toBe(false);
    expect(prefill.lines[0]).toEqual({ description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: { id: 'SERVICES', label: 'SERVICES' } });
    expect(prefill.lines[1]!['taxCategory']).toEqual({ id: 'REDUCED-9', label: 'REDUCED-9' });
  });

  it('the effective category is never copied into the invoice line, under any name', () => {
    const prefill = prefillFor(action, postInvoice, invoiceMeta, quoteRecord, '2026-11-05') as { lines: Record<string, unknown>[] };

    for (const line of prefill.lines) expect(Object.keys(line)).not.toContain('effectiveTaxCategory');
  });
});
