import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// The web app on the REAL contracts of docs/specs/standalone-credit-memos.md (#405, SCM61, SCM62, SCM73): credit memos
// whose invoice is not in New Day. contracts/ui-metadata.json is generated from the C# records (design rule 5); the
// screens are generic, so the form a person fills is exactly what this metadata says.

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

describe('real contracts: purchase.post-standalone-credit-memo (SCM61, SCM73)', () => {
  const memo = () => command('purchase.post-standalone-credit-memo');

  it('the vendor is a required picker; the vendor\'s credit memo number, its date and the posting date are required', () => {
    expect(field(memo(), 'vendorId')).toMatchObject({ type: 'reference', reference: { entity: 'vendor' }, required: true });
    expect(field(memo(), 'vendorCreditMemoNo')).toMatchObject({ type: 'text', required: true, label: { en: 'Vendor credit memo no.', et: 'Hankija kreeditarve nr' } });
    expect(field(memo(), 'documentDate')).toMatchObject({ type: 'date', required: true });
    expect(field(memo(), 'postingDate')).toMatchObject({ type: 'date', required: true });
  });

  it('the original invoice is optional text and an optional date; the currency is optional', () => {
    expect(field(memo(), 'originalInvoiceNo')).toMatchObject({ type: 'text', required: false, label: { en: 'Original invoice no.', et: 'Algse arve nr' } });
    expect(field(memo(), 'originalInvoiceDate')).toMatchObject({ type: 'date', required: false, label: { en: 'Original invoice date', et: 'Algse arve kuupäev' } });
    expect(field(memo(), 'currency')).toMatchObject({ required: false });
  });

  it('the lines are the purchase invoice\'s: account and tax category pickers, money in the credit memo\'s currency', () => {
    expect(field(memo(), 'lines').type).toBe('lines');
    // Changed for docs/specs/orders.md (O1, OR201): the line type is shared with matched purchase invoices, so it lists
    // receiptNo and receiptLineNo too; a standalone credit memo refuses them (purchase.receipt-matching-unavailable).
    // Changed for docs/specs/orders.md (O3, S3): a standalone credit memo line may name a return line (returnShipmentNo,
    // returnLineNo) and is then matched to it by the Orders module.
    // Changed for docs/specs/manufacturing.md (M3, MF192, erratum E23/E56): the shared line type carries the charge
    // reference too, so a standalone credit memo of a charge names its receipt line.
    expect((field(memo(), 'lines').fields ?? []).map((f) => f.name)).toEqual(['description', 'quantity', 'unitPrice', 'account', 'taxCategory', 'productGroup', 'receiptNo', 'receiptLineNo', 'returnShipmentNo', 'returnLineNo', 'chargeReceiptNo', 'chargeReceiptLineNo']);
    expect(nested(memo(), 'lines', 'chargeReceiptNo').required).toBe(false);
    expect(nested(memo(), 'lines', 'chargeReceiptLineNo').required).toBe(false);
    // `account` is optional in the shared line contract (orders O1, OR201); a line without one is refused by the handler.
    expect(nested(memo(), 'lines', 'account')).toMatchObject({ type: 'reference', reference: { entity: 'posting-account' }, required: false });
    expect(nested(memo(), 'lines', 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: false });
    expect(nested(memo(), 'lines', 'unitPrice')).toMatchObject({ type: 'money', currencyField: 'currency', required: true });
  });

  it('labels in both languages', () => {
    expect(memo().label).toEqual({ en: 'Post purchase credit memo with lines', et: 'Kinnita ostu kreeditarve ridadega' });
  });
});

describe('real contracts: sales.post-standalone-credit-memo (SCM61, SCM73)', () => {
  const memo = () => command('sales.post-standalone-credit-memo');

  it('the customer and the original invoice number are required; its date, the currency and the reason are optional', () => {
    expect(field(memo(), 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' }, required: true });
    expect(field(memo(), 'originalInvoiceNo')).toMatchObject({ type: 'text', required: true });
    expect(field(memo(), 'originalInvoiceDate')).toMatchObject({ type: 'date', required: false });
    expect(field(memo(), 'postingDate')).toMatchObject({ type: 'date', required: true });
    for (const optional of ['documentDate', 'currency', 'reason']) expect(field(memo(), optional), optional).toMatchObject({ required: false });
  });

  it('the lines are the sales invoice\'s, with a product posting group picker', () => {
    expect(field(memo(), 'lines').type).toBe('lines');
    expect(nested(memo(), 'lines', 'productGroup')).toMatchObject({ type: 'reference', reference: { entity: 'product-posting-group' }, required: true });
    expect(nested(memo(), 'lines', 'unitPrice')).toMatchObject({ type: 'money', currencyField: 'currency' });
  });

  it('labels in both languages', () => {
    expect(memo().label).toEqual({ en: 'Post credit memo with lines', et: 'Kinnita kreeditarve ridadega' });
  });
});

describe('real contracts: the reversals (SCM62)', () => {
  it('each picks the posted credit memo by its number and takes a date', () => {
    expect(field(command('purchase.reverse-credit-memo'), 'creditMemoNo')).toMatchObject({ type: 'reference', reference: { entity: 'purchase-credit-memo' }, required: true });
    expect(field(command('sales.reverse-credit-memo'), 'creditMemoNo')).toMatchObject({ type: 'reference', reference: { entity: 'sales-credit-memo' }, required: true });
    expect(field(command('purchase.reverse-credit-memo'), 'postingDate')).toMatchObject({ type: 'date', required: true });
    expect(command('purchase.reverse-credit-memo').label).toEqual({ en: 'Reverse purchase credit memo', et: 'Tühista ostu kreeditarve' });
    expect(command('sales.reverse-credit-memo').label).toEqual({ en: 'Reverse credit memo', et: 'Tühista kreeditarve' });
  });

  it('the credit memo of an invoice keeps its form: the invoice is still required', () => {
    expect(field(command('purchase.post-credit-memo'), 'invoiceNo')).toMatchObject({ required: true });
    expect(command('purchase.post-credit-memo').fields.map((f) => f.name)).not.toContain('lines');
  });
});
