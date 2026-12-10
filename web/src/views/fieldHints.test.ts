import type { CommandMeta, ContractCatalog, FieldMeta } from '../contracts/types';
import { commandIdField } from '../test/fixtures';
import { applyFieldHints } from './fieldHints';
import { validateView, type ViewDefinition, type ViewIssue, type ViewIssueCode } from './viewDefinition';

// View field hints (real contracts, #207). The generated metadata says only what the C# record says:
// a posting group, a product group and a tax category are plain text codes, and a unit price is a
// plain decimal. A designed view adds what a person needs: `lookup` makes a code a picker (a person
// cannot guess "DOMESTIC" or "STANDARD"), `currencyField` makes a price money in the invoice's currency.
// Views can be written by agents, so a hint that does not fit its field must be refused by validateView
// with a stable code, and applyFieldHints must ignore it rather than turn a date into a picker.

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

// The real commands as the adapter yields them from contracts/ui-metadata.json (hand-built here from
// the metadata so these tests do not depend on the adapter).
const customerCreate: CommandMeta = {
  name: 'customer.create',
  module: 'customer',
  label: { en: 'Create customer', et: 'Loo klient' },
  simulate: false,
  fields: [
    commandIdField,
    { name: 'customerId', type: 'id', required: true, label: { en: 'Customer', et: 'Klient' }, hints: { hidden: true } },
    { name: 'name', type: 'text', required: true, label: { en: 'Name', et: 'Nimi' } },
    { name: 'postingGroup', type: 'text', required: true, label: { en: 'Posting group', et: 'Konteerimisgrupp' } },
    { name: 'paymentTermsDays', type: 'integer', required: false, label: { en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' } },
    { name: 'registrationNumber', type: 'text', required: false, label: { en: 'Registration number', et: 'Registrikood' } },
    { name: 'vatNumber', type: 'text', required: false, label: { en: 'VAT number', et: 'KMKR number' } },
    { name: 'address', type: 'text', required: false, label: { en: 'Address', et: 'Aadress' } },
  ],
};

const invoiceLines: FieldMeta[] = [
  { name: 'description', type: 'text', required: true, label: { en: 'Description', et: 'Kirjeldus' } },
  { name: 'quantity', type: 'decimal', required: true, scale: 6, label: { en: 'Quantity', et: 'Kogus' } },
  { name: 'unitPrice', type: 'decimal', required: true, scale: 6, label: { en: 'Unit price', et: 'Ühikuhind' } },
  { name: 'productGroup', type: 'text', required: true, label: { en: 'Product posting group', et: 'Toote konteerimisgrupp' } },
  { name: 'taxCategory', type: 'text', required: true, label: { en: 'Tax category', et: 'Maksukategooria' } },
];

const salesPostInvoice: CommandMeta = {
  name: 'sales.post-invoice',
  module: 'sales',
  label: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
  simulate: true,
  fields: [
    commandIdField,
    { name: 'customerId', type: 'reference', required: true, reference: { entity: 'customer' }, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'lines', type: 'lines', required: true, label: { en: 'Lines', et: 'Read' }, fields: invoiceLines },
    { name: 'documentDate', type: 'date', required: false, label: { en: 'Document date', et: 'Dokumendi kuupäev' } },
    { name: 'supplyDate', type: 'date', required: false, label: { en: 'Supply date', et: 'Tarne kuupäev' } },
    { name: 'dueDate', type: 'date', required: false, label: { en: 'Due date', et: 'Maksetähtaeg' } },
    { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
    { name: 'reference', type: 'text', required: false, label: { en: 'Reference', et: 'Viide' } },
  ],
};

const salesPostCreditMemo: CommandMeta = {
  name: 'sales.post-credit-memo',
  module: 'sales',
  label: { en: 'Post credit memo', et: 'Kinnita kreeditarve' },
  simulate: true,
  fields: [
    commandIdField,
    { name: 'invoiceNo', type: 'text', required: true, label: { en: 'Invoice no.', et: 'Arve nr' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'documentDate', type: 'date', required: false, label: { en: 'Document date', et: 'Dokumendi kuupäev' } },
  ],
};

/** A top-level decimal amount with its currency, to prove currencyField also works outside lines. */
const postAdjustment: CommandMeta = {
  name: 'finance.post-adjustment',
  module: 'finance',
  label: { en: 'Post adjustment', et: 'Kinnita korrigeerimine' },
  simulate: true,
  fields: [
    commandIdField,
    { name: 'amount', type: 'decimal', required: true, scale: 6, label: { en: 'Amount', et: 'Summa' } },
    { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
  ],
};

const catalog: ContractCatalog = { version: '1', commands: [customerCreate, salesPostInvoice, salesPostCreditMemo, postAdjustment], queries: [] };

/** The designed sales invoice of the mock (delta spec, "Views"). */
const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }, { field: 'reference' }] },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: {
    'lines[].productGroup': { lookup: 'product-posting-group' },
    'lines[].taxCategory': { lookup: 'tax-category' },
    'lines[].unitPrice': { currencyField: 'currency' },
  },
  totals: [
    { label: { en: 'Net', et: 'Neto' }, event: 'sales.invoice-posted', field: 'net' },
    { label: { en: 'VAT', et: 'KM' }, event: 'sales.invoice-posted', field: 'tax' },
    { label: { en: 'Total', et: 'Kokku' }, event: 'sales.invoice-posted', field: 'total' },
  ],
};

const customerView: ViewDefinition = {
  id: 'customer.create',
  version: 1,
  kind: 'form',
  title: { en: 'Create customer', et: 'Loo klient' },
  command: 'customer.create',
  fieldHints: { postingGroup: { lookup: 'customer-posting-group' } },
};

/** A view with only these hints for `command`. */
const hinted = (command: string, fieldHints: Record<string, unknown>): ViewDefinition =>
  ({ id: 'v', version: 1, kind: 'form', title: { en: 'V', et: 'V' }, command, fieldHints }) as ViewDefinition;

const field = (command: CommandMeta, name: string): FieldMeta => {
  const f = command.fields.find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name} in ${command.name}`);
  return f;
};
const lineField = (command: CommandMeta, name: string): FieldMeta => {
  const f = field(command, 'lines').fields?.find((x) => x.name === name);
  if (!f) throw new Error(`no line field ${name} in ${command.name}`);
  return f;
};

describe('applyFieldHints: lookup', () => {
  it('a text field with a lookup hint becomes a reference to that entity, keeping name, label and required', () => {
    // [SCENARIO] The real customer.create has postingGroup as text; the customer form's view says it is a
    // customer-posting-group. A reference is what renders the picker (GET /lookup/customer-posting-group).
    const result = applyFieldHints(customerCreate, customerView);
    const postingGroup = field(result, 'postingGroup');
    expect(postingGroup.type, 'a hinted posting group must be a reference').toBe('reference');
    expect(postingGroup.reference, 'the reference must search the hinted entity').toEqual({ entity: 'customer-posting-group' });
    expect(postingGroup.name).toBe('postingGroup');
    expect(postingGroup.label, 'the label must still come from the metadata').toEqual({ en: 'Posting group', et: 'Konteerimisgrupp' });
    expect(postingGroup.required, 'a hint must not change whether the contract requires the field').toBe(true);
  });

  it('lines[] paths hint the fields of the lines: product group and tax category become references', () => {
    // [SCENARIO] Every invoice line needs a product posting group and a tax category (sales.post-invoice
    // refuses unknown codes with setup.missing-posting-setup / tax.category-not-found), so both are pickers.
    const result = applyFieldHints(salesPostInvoice, invoiceView);
    expect(lineField(result, 'productGroup')).toMatchObject({ type: 'reference', reference: { entity: 'product-posting-group' }, required: true });
    expect(lineField(result, 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' }, required: true });
    expect(lineField(result, 'productGroup').label).toEqual({ en: 'Product posting group', et: 'Toote konteerimisgrupp' });
  });

  it('a line hint does not touch a top-level field of the same name, nor the other line fields', () => {
    const result = applyFieldHints(salesPostInvoice, invoiceView);
    expect(lineField(result, 'description'), 'description has no hint').toEqual(lineField(salesPostInvoice, 'description'));
    expect(lineField(result, 'quantity'), 'quantity has no hint: it stays a decimal with scale 6').toEqual(lineField(salesPostInvoice, 'quantity'));
    expect(field(result, 'currency'), 'the currency field is only named by a hint, not changed by it').toEqual(field(salesPostInvoice, 'currency'));
    expect(field(result, 'customerId')).toEqual(field(salesPostInvoice, 'customerId'));
  });

  it('keeps the order of the fields and of the line fields', () => {
    const result = applyFieldHints(salesPostInvoice, invoiceView);
    expect(result.fields.map((f) => f.name)).toEqual(salesPostInvoice.fields.map((f) => f.name));
    expect(field(result, 'lines').fields!.map((f) => f.name)).toEqual(invoiceLines.map((f) => f.name));
  });
});

describe('applyFieldHints: currencyField', () => {
  it('a decimal line field with a currencyField hint becomes money in that currency, without the decimal scale', () => {
    // [SCENARIO] The real unit price is a decimal with scale 6. Shown as money it must read "100.00 EUR",
    // not "100.000000": money pads to at least 2 decimals and never rounds what was typed, so the
    // contract's scale must not come along.
    const result = applyFieldHints(salesPostInvoice, invoiceView);
    const unitPrice = lineField(result, 'unitPrice');
    expect(unitPrice.type, 'a hinted unit price must be money').toBe('money');
    expect(unitPrice.currencyField, 'the money must be in the currency of the invoice').toBe('currency');
    expect(unitPrice.scale, 'the decimal scale 6 must not make money show 6 decimals').toBeUndefined();
    expect(unitPrice.label).toEqual({ en: 'Unit price', et: 'Ühikuhind' });
    expect(unitPrice.required).toBe(true);
  });

  it('a top-level decimal with a currencyField hint becomes money too', () => {
    const result = applyFieldHints(postAdjustment, hinted('finance.post-adjustment', { amount: { currencyField: 'currency' } }));
    expect(field(result, 'amount')).toMatchObject({ name: 'amount', type: 'money', currencyField: 'currency', required: true });
    expect(field(result, 'amount').scale).toBeUndefined();
  });
});

describe('applyFieldHints: hints that do not fit are ignored', () => {
  // validateView reports these; applyFieldHints must never turn a field into something it cannot be
  // (a date picked from a lookup, a description shown as money) or invent a field.
  it.each<[string, Record<string, unknown>]>([
    ['an unknown top-level path', { ghost: { lookup: 'customer' } }],
    ['an unknown line path', { 'lines[].ghost': { lookup: 'customer' } }],
    ['a line field named as if it were top-level', { productGroup: { lookup: 'product-posting-group' } }],
    ['a lines[] path on a field that is not lines', { 'postingDate[].x': { lookup: 'customer' } }],
    ['lookup on a date', { postingDate: { lookup: 'calendar' } }],
    ['lookup on a decimal line field', { 'lines[].quantity': { lookup: 'unit' } }],
    ['lookup on the lines field itself', { lines: { lookup: 'invoice-line' } }],
    ['lookup on a field that already is a reference', { customerId: { lookup: 'vendor' } }],
    ['currencyField on a text field', { reference: { currencyField: 'currency' } }],
    ['currencyField on a text line field', { 'lines[].description': { currencyField: 'currency' } }],
    ['currencyField on a date', { dueDate: { currencyField: 'currency' } }],
  ])('%s leaves the command as it is', (_name, hints) => {
    const result = applyFieldHints(salesPostInvoice, hinted('sales.post-invoice', hints));
    expect(result.fields, 'a hint that does not fit must change nothing').toEqual(salesPostInvoice.fields);
  });

  it('one bad hint does not stop the good ones', () => {
    const result = applyFieldHints(
      salesPostInvoice,
      hinted('sales.post-invoice', { postingDate: { lookup: 'calendar' }, 'lines[].taxCategory': { lookup: 'tax-category' } }),
    );
    expect(field(result, 'postingDate')).toEqual(field(salesPostInvoice, 'postingDate'));
    expect(lineField(result, 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' } });
  });
});

describe('applyFieldHints: purity', () => {
  it('without a view, or a view without hints, returns the same command object', () => {
    // [SCENARIO] The doc promises the same object when there is nothing to apply, so renders that do not
    // use hints do not get a new command (and new layout) every time.
    expect(applyFieldHints(salesPostInvoice, undefined)).toBe(salesPostInvoice);
    const withoutHints: ViewDefinition = { ...invoiceView };
    delete withoutHints.fieldHints;
    expect(applyFieldHints(salesPostInvoice, withoutHints)).toBe(salesPostInvoice);
  });

  it('never mutates the command or the view', () => {
    const commandBefore = JSON.parse(JSON.stringify(salesPostInvoice)) as unknown;
    const viewBefore = JSON.parse(JSON.stringify(invoiceView)) as unknown;
    const result = applyFieldHints(salesPostInvoice, invoiceView);
    expect(result, 'with hints the result must be a new command').not.toBe(salesPostInvoice);
    expect(salesPostInvoice, 'the catalog command must keep its contract shape').toEqual(commandBefore);
    expect(invoiceView).toEqual(viewBefore);
    expect(lineField(salesPostInvoice, 'unitPrice').type, 'the unhinted command must still say decimal').toBe('decimal');
  });
});

const issues = (view: unknown) => validateView(view, catalog);
const hasIssue = (list: ViewIssue[], code: ViewIssueCode, path: string) =>
  expect(list, `expected ${code} at ${path}`).toContainEqual(expect.objectContaining({ code, path }));
/** An issue with this code whose path is `path` or a member of it (e.g. `fieldHints.x.lookup`). */
const hasIssueAt = (list: ViewIssue[], code: ViewIssueCode, path: string) =>
  expect(
    list.some((i) => i.code === code && (i.path === path || i.path.startsWith(`${path}.`))),
    `expected ${code} at ${path}; got ${JSON.stringify(list.map((i) => [i.code, i.path]))}`,
  ).toBe(true);

function broken(base: ViewDefinition, mutate: (v: Json) => void): unknown {
  const copy = JSON.parse(JSON.stringify(base)) as Json;
  mutate(copy);
  return copy;
}

describe('validateView: fieldHints', () => {
  it('the designed invoice view (lookups on product group and tax category, unit price in the currency) is valid', () => {
    expect(issues(invoiceView)).toEqual([]);
  });

  it('the customer form with a posting group lookup is valid', () => {
    expect(issues(customerView)).toEqual([]);
  });

  it('a section may place a field the hints made a lookup with the lookup widget', () => {
    // [SCENARIO] Placements are checked against the command WITH the hints applied: invoiceNo is text in
    // the contract, a lookup of sales invoices in the credit memo view, so `widget: 'lookup'` fits.
    const view: ViewDefinition = {
      id: 'sales.credit-memo',
      version: 1,
      kind: 'form',
      title: { en: 'Credit memo', et: 'Kreeditarve' },
      command: 'sales.post-credit-memo',
      preview: 'journal-lines',
      sections: [{ id: 'main', fields: [{ field: 'invoiceNo', widget: 'lookup' }, { field: 'postingDate' }, { field: 'documentDate' }] }],
      fieldHints: { invoiceNo: { lookup: 'sales-invoice' } },
    };
    expect(issues(view)).toEqual([]);
  });

  it('without the hint the same placement is incompatible-widget (text is not a lookup)', () => {
    const view: ViewDefinition = {
      id: 'sales.credit-memo',
      version: 1,
      kind: 'form',
      title: { en: 'Credit memo', et: 'Kreeditarve' },
      command: 'sales.post-credit-memo',
      sections: [{ id: 'main', fields: [{ field: 'invoiceNo', widget: 'lookup' }, { field: 'postingDate' }] }],
    };
    hasIssue(issues(view), 'view.incompatible-widget', 'sections[0].fields[0].widget');
  });

  it.each([
    ['an unknown top-level field', 'ghost'],
    ['an unknown line field', 'lines[].ghost'],
    ['a line field written as top-level', 'productGroup'],
    ['a lines[] path under a field that has no lines', 'postingDate[].day'],
  ])('%s is unknown-field at fieldHints.<path>', (_name, path) => {
    // An agent that misspells a path must be told which one, or its hint silently does nothing.
    hasIssue(issues(broken(invoiceView, (v) => (v.fieldHints[path] = { lookup: 'customer' }))), 'view.unknown-field', `fieldHints.${path}`);
  });

  it.each([
    ['a date', 'postingDate'],
    ['a decimal line field', 'lines[].quantity'],
    ['the lines field', 'lines'],
  ])('lookup on %s is incompatible-widget', (_name, path) => {
    hasIssueAt(issues(broken(invoiceView, (v) => (v.fieldHints[path] = { lookup: 'x' }))), 'view.incompatible-widget', `fieldHints.${path}`);
  });

  it('lookup on an integer is allowed: a line-number picker (production-web.md mechanism 6, PW116)', () => {
    const found = issues(broken(customerView, (v) => (v.fieldHints['paymentTermsDays'] = { lookup: 'customer' })));
    expect(found.filter((i) => i.path === 'fieldHints.paymentTermsDays')).toEqual([]);
  });

  it.each([
    ['a text field', 'reference'],
    ['a text line field', 'lines[].description'],
    ['a date', 'dueDate'],
  ])('currencyField on %s (not a decimal) is invalid-shape', (_name, path) => {
    hasIssueAt(issues(broken(invoiceView, (v) => (v.fieldHints[path] = { currencyField: 'currency' }))), 'view.invalid-shape', `fieldHints.${path}`);
  });

  it.each([
    ['a field that does not exist', 'ghost'],
    ['a top-level field that is not text (a date)', 'postingDate'],
    ['a line field rather than a top-level one', 'description'],
    ['the lines field', 'lines'],
  ])('currencyField naming %s is invalid-shape', (_name, currencyField) => {
    // The currency must be one top-level text value the form holds (and defaults to the base currency).
    hasIssueAt(
      issues(broken(invoiceView, (v) => (v.fieldHints['lines[].unitPrice'] = { currencyField }))),
      'view.invalid-shape',
      'fieldHints.lines[].unitPrice',
    );
  });

  it.each<[string, unknown]>([
    ['a string', 'product-posting-group'],
    ['null', null],
    ['a number', 7],
    ['an array', ['product-posting-group']],
    ['an object with neither lookup nor currencyField', {}],
    ['an object with only unknown members', { picker: 'product-posting-group' }],
  ])('a hint that is %s is invalid-shape', (_name, hint) => {
    hasIssueAt(issues(broken(invoiceView, (v) => (v.fieldHints['lines[].productGroup'] = hint))), 'view.invalid-shape', 'fieldHints.lines[].productGroup');
  });

  it.each<[string, unknown]>([
    ['a string', 'lines[].productGroup'],
    ['an array', [{ lookup: 'tax-category' }]],
    ['a number', 3],
  ])('fieldHints that is %s returns invalid-shape instead of throwing', (_name, value) => {
    let list: ViewIssue[] = [];
    expect(() => {
      list = issues(broken(invoiceView, (v) => (v.fieldHints = value)));
    }).not.toThrow();
    hasIssueAt(list, 'view.invalid-shape', 'fieldHints');
  });

  it('reports every bad hint, not just the first', () => {
    const list = issues(
      broken(invoiceView, (v) => {
        v.fieldHints['ghost'] = { lookup: 'x' };
        v.fieldHints['postingDate'] = { lookup: 'x' };
        v.fieldHints['reference'] = { currencyField: 'currency' };
      }),
    );
    hasIssue(list, 'view.unknown-field', 'fieldHints.ghost');
    hasIssueAt(list, 'view.incompatible-widget', 'fieldHints.postingDate');
    hasIssueAt(list, 'view.invalid-shape', 'fieldHints.reference');
  });
});
