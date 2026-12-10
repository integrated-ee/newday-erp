import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta, RecordMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// The web app on the REAL vendor and purchase contracts (docs/specs/slice-2/purchases.md, P51, P54-P58).
// contracts/ui-metadata.json is generated from the C# records (design rule 5); the browser reads GET /contracts
// with parseJsonExact, so it is read the same way here. The screens are generic (views as data), so what a person
// can do on a vendor or a purchase invoice is exactly what this metadata says.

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
function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}; it has ${(catalog.records ?? []).map((x) => x.entity).join(', ')}`);
  return r;
}

describe('real contracts: vendors (P5-P20, P55)', () => {
  it('vendor.create: vendorId is the new record\'s id the client generates, not a vendor to look up', () => {
    // [SCENARIO] P5: like customer.create, a retry with the same id creates nothing new (vendor.exists otherwise).
    const vendorId = field(command('vendor.create'), 'vendorId');
    expect(vendorId.type).toBe('id');
    expect(vendorId.hints?.hidden).toBe(true);
    expect(vendorId.reference).toBeUndefined();
  });

  it('vendor.create: the posting group is a required picker of vendor posting groups, not customer ones', () => {
    // [SCENARIO] P6/P55: a vendor posting group decides the payables account; a customer group is not one.
    expect(field(command('vendor.create'), 'postingGroup')).toMatchObject({ type: 'reference', reference: { entity: 'vendor-posting-group' }, required: true });
  });

  it('vendor.create: name is required, payment terms optional (14 days when left empty)', () => {
    expect(field(command('vendor.create'), 'name')).toMatchObject({ type: 'text', required: true });
    expect(field(command('vendor.create'), 'paymentTermsDays')).toMatchObject({ type: 'integer', required: false });
  });

  it('vendor.update and the bank account commands name the vendor by a reference to vendor', () => {
    for (const name of ['vendor.update', 'vendor.request-bank-account-change', 'vendor.confirm-bank-account-change', 'vendor.reject-bank-account-change']) {
      expect(field(command(name), 'vendorId'), name).toMatchObject({ type: 'reference', reference: { entity: 'vendor' }, required: true });
    }
  });

  it('vendor.update has no bank account field: a change of bank accounts is only ever a request (P19)', () => {
    expect(command('vendor.update').fields.map((f) => f.name)).not.toContain('bankAccounts');
  });

  it('vendor.confirm-bank-account-change requires the version the person looked at (P17)', () => {
    expect(field(command('vendor.confirm-bank-account-change'), 'expectedVersion')).toMatchObject({ type: 'integer', required: true });
  });

  it('labels in both languages', () => {
    expect(command('vendor.create').label).toEqual({ en: 'Create vendor', et: 'Loo hankija' });
    expect(command('vendor.confirm-bank-account-change').label).toEqual({ en: 'Confirm bank account change', et: 'Kinnita pangakonto muudatus' });
    expect(field(command('vendor.create'), 'postingGroup').label).toEqual({ en: 'Posting group', et: 'Konteerimisgrupp' });
  });
});

describe('real contracts: purchase.post-invoice (P21, P57)', () => {
  const invoice = () => command('purchase.post-invoice');

  it('the vendor is a required picker; the vendor\'s invoice number and date and the posting date are required', () => {
    expect(field(invoice(), 'vendorId')).toMatchObject({ type: 'reference', reference: { entity: 'vendor' }, required: true });
    expect(field(invoice(), 'vendorInvoiceNo')).toMatchObject({ type: 'text', required: true, label: { en: 'Vendor invoice no.', et: 'Hankija arve nr' } });
    expect(field(invoice(), 'documentDate')).toMatchObject({ type: 'date', required: true });
    expect(field(invoice(), 'postingDate')).toMatchObject({ type: 'date', required: true });
    for (const optional of ['supplyDate', 'dueDate']) expect(field(invoice(), optional)).toMatchObject({ type: 'date', required: false });
    expect(field(invoice(), 'currency')).toMatchObject({ required: false });
  });

  it('lines have description, quantity, unit price, a G/L account picker and a tax category picker - and no dimensions', () => {
    // [SCENARIO] P57: a person cannot guess "4100" or "RC-PURCHASE"; both are pickers from the contract alone.
    expect(field(invoice(), 'lines').type).toBe('lines');
    // Changed for spec vat-from-item T29: an optional product posting group follows (decision 4).
    // Changed for docs/specs/orders.md (O1, OR201): a line may be matched to a receipt line (receiptNo, receiptLineNo),
    // and `account` is no longer required in the contract: a matched line takes its accounts from the order setup, an
    // unmatched line without one is refused purchase-invoice.account-required.
    // Changed for docs/specs/orders.md (O3, S3): a credit memo line may name a return line (returnShipmentNo,
    // returnLineNo); the shared line type lists them, and a purchase invoice line naming one is refused.
    // Changed for docs/specs/manufacturing.md (M3, MF192): a line may name a landed-cost charge to a receipt line
    // (chargeReceiptNo, chargeReceiptLineNo); both are optional.
    expect((field(invoice(), 'lines').fields ?? []).map((f) => f.name)).toEqual(['description', 'quantity', 'unitPrice', 'account', 'taxCategory', 'productGroup', 'receiptNo', 'receiptLineNo', 'returnShipmentNo', 'returnLineNo', 'chargeReceiptNo', 'chargeReceiptLineNo']);
    expect(nested(invoice(), 'lines', 'chargeReceiptNo').required).toBe(false);
    expect(nested(invoice(), 'lines', 'chargeReceiptLineNo').required).toBe(false);
    expect(nested(invoice(), 'lines', 'account')).toMatchObject({ type: 'reference', reference: { entity: 'posting-account' }, required: false }); // finance's lookup since #227
    expect(nested(invoice(), 'lines', 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: false });
    // Changed for #199 (spec ui-hints UH20, UH31): money in the invoice currency from the contract, no scale.
    expect(nested(invoice(), 'lines', 'unitPrice')).toMatchObject({ type: 'money', currencyField: 'currency', required: true });
    expect(nested(invoice(), 'lines', 'unitPrice').scale).toBeUndefined();
  });

  it('purchase.post-credit-memo picks the purchase invoice by its number', () => {
    expect(field(command('purchase.post-credit-memo'), 'invoiceNo')).toMatchObject({ type: 'reference', reference: { entity: 'purchase-invoice' }, required: true });
    expect(field(command('purchase.post-credit-memo'), 'vendorCreditMemoNo')).toMatchObject({ type: 'text', required: false });
  });

  it('labels in both languages', () => {
    expect(invoice().label).toEqual({ en: 'Post purchase invoice', et: 'Kinnita ostuarve' });
    expect(command('purchase.post-credit-memo').label).toEqual({ en: 'Post purchase credit memo', et: 'Kinnita ostu kreeditarve' });
  });
});

describe('real contracts: vendor and purchase records and lists (P54, P56, P58)', () => {
  it('the vendor list and the purchase invoice list are queries the navigation can show', () => {
    const names = catalog.queries.map((q) => q.name);
    expect(names).toEqual(expect.arrayContaining(['vendor.list', 'purchase.invoice-list', 'purchase.credit-memo-list']));
    expect(catalog.queries.find((q) => q.name === 'vendor.list')?.entity).toBe('vendor');
    expect(catalog.queries.find((q) => q.name === 'purchase.invoice-list')?.entity).toBe('purchase-invoice');
  });

  it('the vendor record shows its balance as an explainable amount and has History', () => {
    // [SCENARIO] P56: the balance owed explains to the vendor's payables entries (P47).
    const vendor = record('vendor');
    expect(vendor.history).toBe(true);
    const balance = vendor.fields.find((f) => f.name === 'balance');
    expect(balance?.hints?.explain).toEqual({ kind: 'balance', party: 'vendor' });
  });

  it('the vendor record shows the bank accounts in effect apart from the pending change', () => {
    // [SCENARIO] P56/P14: a person must see which IBAN payments use now and which one is only asked for.
    const names = record('vendor').fields.map((f) => f.name);
    expect(names).toEqual(expect.arrayContaining(['bankAccounts', 'pendingBankAccounts']));
  });

  it('the vendor record offers confirm and reject only while a change is pending, prefilled with the record version', () => {
    const actions = record('vendor').actions ?? [];
    const confirm = actions.find((a) => a.command === 'vendor.confirm-bank-account-change');
    expect(confirm, 'the vendor record must offer the confirmation').toBeTruthy();
    expect(confirm!.prefill).toMatchObject({ vendorId: '$self', expectedVersion: '$version' });
    expect(confirm!.when, 'confirm must be offered only while a change is pending').toBeTruthy();
    expect(actions.map((a) => a.command)).toEqual(expect.arrayContaining(['vendor.reject-bank-account-change', 'vendor.request-bank-account-change', 'purchase.post-invoice', 'vendor.update']));
  });

  it('a posted purchase invoice shows its journal and offers Credit while it is not credited', () => {
    const invoice = record('purchase-invoice');
    expect(invoice.journal).toBe(true);
    expect(invoice.numberField).toBe('number');
    const credit = (invoice.actions ?? []).find((a) => a.command === 'purchase.post-credit-memo');
    expect(credit?.prefill).toMatchObject({ invoiceNo: '$self' });
    expect(credit?.when).toBeTruthy();
  });
});

// P52's "the web app asks for both" is proven by docs/specs/ui-permissions.md U86 and U90 (#346): the web app asks for
// every scope the token service advertises, and the advertised scopes cover every scope a seeded role needs
// (src/auth/scope.test.ts, tests/NewDay.Host.Tests/Identity/WebScopesTests.cs).
