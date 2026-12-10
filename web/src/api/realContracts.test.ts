import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// The web app on the REAL customer and sales contracts (#207). contracts/ui-metadata.json is generated
// from the C# command records (design rule 5: one contract); the browser reads GET /contracts with
// parseJsonExact, so it is read the same way here. If the generator or the adapter drifts, the forms a
// person fills in stop matching what the server accepts - these tests pin what the adapter makes of it.

// The exact text of the generated file, as GET /contracts sends it (tests run from web/).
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
const lineFields = (c: CommandMeta) => field(c, 'lines').fields ?? [];
const lineField = (c: CommandMeta, name: string): FieldMeta => {
  const f = lineFields(c).find((x) => x.name === name);
  if (!f) throw new Error(`${c.name} lines have no field ${name}`);
  return f;
};

describe('real contracts: the new record\'s id in <entity>.create', () => {
  it('customer.create: customerId is an id the client generates (type id, hidden), not a customer to look up', () => {
    // [SCENARIO] The server takes the new customer's id from the client (customer.exists when reused).
    // Shown as a reference, the form would ask the person to pick an existing customer to create - the
    // opposite of what the command does. It is generated per intent, like commandId.
    const customerId = field(command('customer.create'), 'customerId');
    expect(customerId.type, 'the new customer\'s id must be a client-generated id').toBe('id');
    expect(customerId.hints?.hidden, 'a person never types the new id').toBe(true);
    expect(customerId.reference, 'the new id must not be a lookup of existing customers').toBeUndefined();
  });

  it('company.create: companyId is the new company\'s id (type id, hidden)', () => {
    const companyId = field(command('company.create'), 'companyId');
    expect(companyId.type, 'the new company\'s id must be a client-generated id').toBe('id');
    expect(companyId.hints?.hidden).toBe(true);
  });

  it('customer.create: the posting group is a reference to customer-posting-group from the metadata alone', () => {
    // [SCENARIO] The designed customer view drops its `lookup` hint; the picker must still be there.
    expect(field(command('customer.create'), 'postingGroup')).toMatchObject({
      type: 'reference',
      reference: { entity: 'customer-posting-group' },
      required: true,
    });
  });

  it('customer.update: customerId stays a reference to customer (the customer being changed)', () => {
    const customerId = field(command('customer.update'), 'customerId');
    expect(customerId.type).toBe('reference');
    expect(customerId.reference).toEqual({ entity: 'customer' });
    expect(customerId.required).toBe(true);
  });

  it('sales.post-invoice: customerId stays a reference to customer (the invoiced customer)', () => {
    const customerId = field(command('sales.post-invoice'), 'customerId');
    expect(customerId.type).toBe('reference');
    expect(customerId.reference).toEqual({ entity: 'customer' });
    expect(customerId.required).toBe(true);
  });

  it('every command has the commandId the client generates, as an id', () => {
    // commandId is only in the metadata's schema, not in its fields; without it no retry is idempotent.
    for (const name of ['customer.create', 'customer.update', 'sales.post-invoice', 'sales.post-credit-memo']) {
      expect(field(command(name), 'commandId').type, `${name}.commandId must be a client-generated id`).toBe('id');
    }
  });
});

describe('real contracts: sales.post-invoice', () => {
  const invoice = () => command('sales.post-invoice');

  it('lines have description, quantity, unit price, product group, tax category, shipment no., shipment line no. and supply date - and no dimensions', () => {
    // [SCENARIO] Dimensions are an array inside each line (optional on the server); the Slice 1 grid
    // cannot edit a list inside a list, so the adapter leaves them out rather than render a broken column.
    expect(field(invoice(), 'lines').type).toBe('lines');
    expect(lineFields(invoice()).map((f) => f.name)).toEqual(['description', 'quantity', 'unitPrice', 'productGroup', 'taxCategory', 'shipmentNo', 'shipmentLineNo', 'supplyDate']);
  });

  // Changed for #199 (spec ui-hints UH20, UH31): the unit price is money in the invoice currency from the contract
  // ([Money("currency")]); money carries no scale in the client model, so the scale check moves to the quantity.
  it('quantity is a decimal with scale 6 (a number even after parseJsonExact); unit price is money in the invoice currency', () => {
    expect(lineField(invoice(), 'quantity')).toMatchObject({ type: 'decimal', scale: 6, required: true });
    expect(typeof lineField(invoice(), 'quantity').scale, 'scale must be a number, not the text "6"').toBe('number');
    expect(lineField(invoice(), 'unitPrice')).toMatchObject({ type: 'money', currencyField: 'currency', required: true });
    expect(lineField(invoice(), 'unitPrice').scale, 'money shows at least two decimals and never rounds what was typed').toBeUndefined();
  });

  // Changed for the slice-1 polish: this used to expect type 'text' ("the view makes them pickers").
  // The generated metadata now carries `reference`, so the adapter alone makes them pickers.
  // Changed for spec vat-from-item T29: the tax category became optional (left out, the product group's default applies).
  it('product group is a required reference and tax category an optional one, from the generated metadata, without any view', () => {
    // [SCENARIO] A person cannot guess "SERVICES" or "STANDARD"; every form on these commands - designed
    // view or generated - must offer a picker, so the lookup must come from the contract itself.
    expect(lineField(invoice(), 'productGroup')).toMatchObject({ type: 'reference', reference: { entity: 'product-posting-group' }, required: true });
    expect(lineField(invoice(), 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: false });
    expect(lineField(invoice(), 'description')).toMatchObject({ type: 'text', required: true });
  });

  it('top-level fields: dates, currency and reference; nothing nested leaks out as a top-level field', () => {
    const names = invoice().fields.map((f) => f.name);
    expect(names).toEqual(
      expect.arrayContaining(['commandId', 'customerId', 'postingDate', 'lines', 'documentDate', 'supplyDate', 'dueDate', 'currency', 'reference']),
    );
    expect(names.filter((n) => n.includes('[') || n.includes('.')), 'no "lines[].x" or "a.b" path may become a field').toEqual([]);
    expect(names).not.toContain('dimensions');
    expect(field(invoice(), 'postingDate')).toMatchObject({ type: 'date', required: true });
    for (const optional of ['documentDate', 'supplyDate', 'dueDate']) expect(field(invoice(), optional)).toMatchObject({ type: 'date', required: false });
    expect(field(invoice(), 'currency')).toMatchObject({ type: 'text', required: false });
    expect(field(invoice(), 'reference')).toMatchObject({ type: 'text', required: false });
  });
});

describe('real contracts: sales.post-credit-memo', () => {
  // Changed for the slice-1 polish: invoiceNo used to be expected as type 'text'; the metadata now says
  // it references a sales-invoice, so it is a picker of invoices (still sent as the number).
  it('names the invoice by its number (a required reference to sales-invoice), with posting date and an optional document date', () => {
    const memo = command('sales.post-credit-memo');
    expect(field(memo, 'invoiceNo')).toMatchObject({
      type: 'reference',
      reference: { entity: 'sales-invoice' },
      required: true,
      label: { en: 'Invoice no.', et: 'Arve nr' },
    });
    expect(field(memo, 'postingDate')).toMatchObject({ type: 'date', required: true });
    expect(field(memo, 'documentDate')).toMatchObject({ type: 'date', required: false });
    // ui-polish U13 (#246): an optional reason, shown on the credit memo record.
    expect(field(memo, 'reason')).toMatchObject({ type: 'text', required: false, label: { en: 'Reason', et: 'Põhjus' } });
    // issued-numbers-and-annex-warnings IN60 (#409): the optional issued number of a credit memo issued elsewhere.
    expect(field(memo, 'issuedNo')).toMatchObject({ type: 'text', required: false, label: { en: 'Issued no.', et: 'Väljastatud nr' } });
    // docs/specs/orders.md S4 (O3): optional lines credit part of the invoice; without them the whole invoice is credited.
    expect(field(memo, 'lines')).toMatchObject({ type: 'lines', required: false });
    expect(memo.fields.map((f) => f.name).sort()).toEqual(['commandId', 'documentDate', 'invoiceNo', 'issuedNo', 'lines', 'postingDate', 'reason']);
  });
});

describe('real contracts: labels from the metadata, in both languages', () => {
  it.each([
    ['customer.create', { en: 'Create customer', et: 'Loo klient' }],
    ['customer.update', { en: 'Change customer', et: 'Muuda klienti' }],
    ['sales.post-invoice', { en: 'Post sales invoice', et: 'Kinnita müügiarve' }],
    ['sales.post-credit-memo', { en: 'Post credit memo', et: 'Kinnita kreeditarve' }],
  ])('%s is labelled %j', (name, label) => {
    // The label is the button and the history's command name; it must be the generated one, not a mock's.
    expect(command(name).label).toEqual(label);
  });

  it('field labels come from the metadata in en and et', () => {
    expect(field(command('customer.create'), 'postingGroup').label).toEqual({ en: 'Posting group', et: 'Konteerimisgrupp' });
    expect(lineField(command('sales.post-invoice'), 'productGroup').label).toEqual({ en: 'Product posting group', et: 'Toote konteerimisgrupp' });
    expect(lineField(command('sales.post-invoice'), 'taxCategory').label).toEqual({ en: 'Tax category', et: 'Maksukategooria' });
    expect(field(command('customer.update'), 'expectedVersion')).toMatchObject({
      type: 'integer',
      required: false,
      label: { en: 'Expected version', et: 'Oodatav versioon' },
    });
  });
});

// Changed for #199 (spec ui-hints UH23): the new record's id is the member the metadata marks newId: true ([NewId] on
// the C# record), not "<entity>Id" in "<entity>.create"; the fixtures say newId where the old rule guessed it.
describe('the new record id rule on the server shape', () => {
  const uuid = (path: string, required = true) => ({ path, kind: 'uuid', required, nullable: !required, labels: { en: path, et: path }, hints: {} });
  const server = (name: string, fields: unknown[]) => ({
    version: 'sha256:test',
    languages: ['en', 'et'],
    commands: [{ name, module: name.split('.')[0], tool: name.replace(/[.-]/g, '_'), labels: { en: name, et: name }, hints: {}, schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' } } }, fields }],
    events: [],
  });
  const only = (raw: unknown, name: string) => {
    const f = adaptCatalog(raw).commands[0]!.fields.find((x) => x.name === name);
    if (!f) throw new Error(`no field ${name}`);
    return f;
  };

  it('vendor.create: a required uuid vendorId is the new record\'s id (hidden)', () => {
    expect(only(server('vendor.create', [{ ...uuid('vendorId'), newId: true }]), 'vendorId')).toMatchObject({ type: 'id', hints: { hidden: true } });
  });

  // Changed for the slice-1 polish: the two tests below used to rely on the "<entity>Id => reference" name
  // guess. That guess is gone; a reference exists only where the metadata says `reference`.
  it('vendor.update: vendorId is a reference to vendor when the metadata says so, plain text when it does not', () => {
    expect(only(server('vendor.update', [{ ...uuid('vendorId'), reference: 'vendor' }]), 'vendorId')).toMatchObject({
      type: 'reference',
      reference: { entity: 'vendor' },
    });
    expect(only(server('vendor.update', [uuid('vendorId')]), 'vendorId').type, 'without `reference` no lookup is guessed').toBe('text');
  });

  it('in a create command, a uuid referencing another entity stays a reference to it', () => {
    // A sales order created for a customer: customerId is that customer, not the new order's id.
    const raw = server('order.create', [{ ...uuid('orderId'), newId: true }, { ...uuid('customerId'), reference: 'customer' }]);
    expect(only(raw, 'orderId').type).toBe('id');
    expect(only(raw, 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' } });
  });
});
