import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptExplanation, adaptHistory, adaptRecord, adaptResult, parseJsonExact } from '../src/api/adapt.ts';
import type { CommandResult, ContractCatalog, Explanation, FieldMeta, RecordData, RecordHistory, RecordMeta } from '../src/contracts/types.ts';
import { compareDecimals } from '../src/format/decimal.ts';
import { validateView, type ViewDefinition } from '../src/views/viewDefinition.ts';
import { MockServer, type MockResponse } from './handlers.ts';

// The mock API the e2e tests run against (#118-#120, on the real customer and sales contracts of #207).
// It is not the business logic, but it must speak the server's wire shape and the server's contracts
// (same command shapes, validation codes, fields and results) and tell a consistent story: SI-1 posts
// 372.00 to cust-1's receivables, its VAT line carries the facts the server's TaxLineExplainer states,
// SC-1 reverses it and the balance returns to 0.00. Bodies are read the way the browser reads them (JSON
// text through parseJsonExact and the adapters), so these tests also prove the UI can read what the mock
// says. A mock that drifts from the server makes every e2e test prove the wrong thing.

const HEADERS = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo', 'content-type': 'application/json' };

function call(server: MockServer, method: string, url: string, body = '', headers: Record<string, string | undefined> = HEADERS): MockResponse {
  return server.handle({ method, url, headers, body });
}

/** The response body as the browser sees it: JSON text read with exact numbers. */
function wire(res: MockResponse): unknown {
  return typeof res.body === 'string' ? parseJsonExact(res.body) : parseJsonExact(JSON.stringify(res.body ?? null));
}

/** Metadata (GET /contracts, GET /views) as the browser sees it: HttpApiClient parses it with plain JSON.parse. */
function metadata(res: MockResponse): unknown {
  return JSON.parse(typeof res.body === 'string' ? res.body : JSON.stringify(res.body ?? null));
}

const expectOk = (status: number, what: string) => expect(status >= 200 && status < 300, `${what} (status ${status})`).toBe(true);

const same = (actual: unknown, expected: string) =>
  expect(compareDecimals(String(actual), expected), `${String(actual)} must equal ${expected}`).toBe(0);

let ids = 0;
const newId = () => `00000000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

const LINE = '{"description":"Consulting","quantity":3,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}';
const INVOICE_BODY = (commandId = newId(), customerId = 'cust-1') =>
  `{"commandId":"${commandId}","customerId":"${customerId}","postingDate":"2026-11-05","currency":"EUR","lines":[${LINE}]}`;
const CREDIT_BODY = (commandId = newId(), invoiceNo = 'SI-1', postingDate = '2026-11-05') =>
  `{"commandId":"${commandId}","invoiceNo":"${invoiceNo}","postingDate":"${postingDate}"}`;

function execute(server: MockServer, command: string, body: string): { status: number; result: CommandResult } {
  const res = call(server, 'POST', `/commands/${command}`, body);
  const commandId = (JSON.parse(body) as { commandId: string }).commandId;
  return { status: res.status, result: adaptResult(wire(res), 'committed', commandId) };
}

function postInvoice(server: MockServer, customerId = 'cust-1'): CommandResult {
  const { status, result } = execute(server, 'sales.post-invoice', INVOICE_BODY(newId(), customerId));
  expectOk(status, 'posting SI-1 must succeed');
  expect(result.status).toBe('committed');
  return result;
}

function postCreditMemo(server: MockServer): CommandResult {
  const { status, result } = execute(server, 'sales.post-credit-memo', CREDIT_BODY());
  expectOk(status, 'posting SC-1 must succeed');
  expect(result.status).toBe('committed');
  return result;
}

/** A command the mock must refuse: 4xx with typed errors; returns the errors. */
function refusal(server: MockServer, command: string, body: Record<string, unknown>): { code?: string; field?: string | null; suggestion?: { command?: string } | null }[] {
  const res = call(server, 'POST', `/commands/${command}`, JSON.stringify({ commandId: newId(), ...body }));
  expect(res.status, `${command} must be refused with a 4xx`).toBeGreaterThanOrEqual(400);
  expect(res.status).toBeLessThan(500);
  return (wire(res) as { errors?: { code?: string; field?: string | null; suggestion?: { command?: string } | null }[] }).errors ?? [];
}

function explain(server: MockServer, request: string): { status: number; explanation: Explanation | null; raw: unknown } {
  const res = call(server, 'POST', '/explain', request);
  const raw = wire(res);
  return { status: res.status, explanation: res.status === 200 ? adaptExplanation(raw) : null, raw };
}

const BALANCE = '{"target":{"kind":"balance","party":{"kind":"customer","id":"cust-1"}},"includeFreeText":true}';

function record(server: MockServer, entity: string, id: string): RecordData {
  const res = call(server, 'GET', `/records/${entity}/${id}`);
  expect(res.status, `${entity}/${id} must exist`).toBe(200);
  return adaptRecord(wire(res));
}

function history(server: MockServer, category: string, key: string, freeText: boolean): RecordHistory {
  const res = call(server, 'GET', `/history/${category}/${key}${freeText ? '?includeFreeText=true' : ''}`);
  expect(res.status).toBe(200);
  return adaptHistory(wire(res));
}

const catalogOf = (server: MockServer): ContractCatalog => adaptCatalog(metadata(call(server, 'GET', '/contracts')));

function recordMeta(server: MockServer, entity: string): RecordMeta {
  const meta = (catalogOf(server).records ?? []).find((r) => r.entity === entity);
  if (!meta) throw new Error(`no record type ${entity}`);
  return meta;
}

/** The name of a record type's field by its English label (the spec names record fields by label only). */
function fieldNamed(server: MockServer, entity: string, label: string): string {
  const name = recordMeta(server, entity).fields.find((f) => f.label.en === label)?.name;
  if (!name) throw new Error(`record type ${entity} has no field labelled ${label}`);
  return name;
}

/** The record type's lines field and the name of one of its line fields, by English label. */
function lineFieldNamed(server: MockServer, entity: string, label: string): { lines: string; field: string } {
  const lines = recordMeta(server, entity).fields.find((f) => f.type === 'lines');
  const field = lines?.fields?.find((f) => f.label.en === label)?.name;
  if (!lines || !field) throw new Error(`record type ${entity} has no line field labelled ${label}`);
  return { lines: lines.name, field };
}

/** A query column's name by its English label. */
function columnNamed(server: MockServer, query: string, label: string): string {
  const name = catalogOf(server).queries.find((q) => q.name === query)?.columns.find((c) => c.label.en === label)?.name;
  if (!name) throw new Error(`query ${query} has no column labelled ${label}`);
  return name;
}

const refId = (value: unknown) => (typeof value === 'object' && value !== null ? (value as { id?: unknown }).id : value);
const errorCode = (res: MockResponse) => ((wire(res) as { errors?: { code?: string }[] }).errors ?? [])[0]?.code;

// The command names of the generated file the server serves (tests run from web/).
const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const realCommandNames = (JSON.parse(uiMetadataText) as { commands: { name: string }[] }).commands.map((c) => c.name);

describe('mock: the contracts are the server\'s', () => {
  const server = new MockServer();
  const catalog = catalogOf(server);
  const command = (name: string) => {
    const c = catalog.commands.find((x) => x.name === name);
    if (!c) throw new Error(`no command ${name}`);
    return c;
  };
  const field = (name: string, f: string): FieldMeta => {
    const found = command(name).fields.find((x) => x.name === f);
    if (!found) throw new Error(`${name} has no field ${f}`);
    return found;
  };

  it('GET /contracts serves every command of contracts/ui-metadata.json, plus period.reopen', () => {
    // [SCENARIO] Design rule 5 (one contract): the mock must not keep a hand-written second definition of
    // a command the server already has. period.reopen is the one the server does not have yet.
    const names = catalog.commands.map((c) => c.name);
    expect(names).toEqual(expect.arrayContaining(realCommandNames));
    expect(names).toContain('period.reopen');
  });

  it('customer.update is "Change customer": customerId a reference to customer, the real fields, expectedVersion; no number', () => {
    const update = command('customer.update');
    expect(update.label).toEqual({ en: 'Change customer', et: 'Muuda klienti' });
    expect(field('customer.update', 'customerId')).toMatchObject({ type: 'reference', required: true, reference: { entity: 'customer' } });
    // Spec slice-4/parties (#248) adds the contact details, the structured address, the language and blocked.
    for (const name of ['name', 'postingGroup', 'paymentTermsDays', 'registrationNumber', 'vatNumber', 'address', 'expectedVersion',
      'email', 'phone', 'contactName', 'postalCode', 'city', 'countryCode', 'languageCode', 'blocked']) {
      expect(update.fields.some((f) => f.name === name), name).toBe(true);
    }
    // The customer number is drawn by the kernel (decision 1): no command takes it, and the mock invents no field.
    expect(update.fields.some((f) => f.name === 'number'), 'the server has no number field on customer.update').toBe(false);
  });

  it('customer.create: customerId is generated by the client (hidden id); the posting group is a code picked from its lookup (generated reference)', () => {
    expect(field('customer.create', 'customerId')).toMatchObject({ type: 'id', hints: { hidden: true } });
    expect(field('customer.create', 'postingGroup')).toMatchObject({ type: 'reference', reference: { entity: 'customer-posting-group' }, required: true });
  });

  it('sales.post-credit-memo names the invoice by its number: invoiceNo (picked from sales-invoice), postingDate, documentDate', () => {
    expect(command('sales.post-credit-memo').label.en).toBe('Post credit memo');
    expect(field('sales.post-credit-memo', 'invoiceNo')).toMatchObject({ type: 'reference', reference: { entity: 'sales-invoice' }, required: true, label: { en: 'Invoice no.', et: 'Arve nr' } });
    expect(field('sales.post-credit-memo', 'postingDate').required).toBe(true);
    expect(field('sales.post-credit-memo', 'documentDate').required).toBe(false);
  });

  it('sales.post-invoice lines: description, quantity, unit price, product group, tax category, shipment no., shipment line no., supply date (orders O2, #139)', () => {
    expect((field('sales.post-invoice', 'lines').fields ?? []).map((f) => f.name)).toEqual(['description', 'quantity', 'unitPrice', 'productGroup', 'taxCategory', 'shipmentNo', 'shipmentLineNo', 'supplyDate']);
  });
});

describe('mock: views', () => {
  const server = new MockServer();
  const catalog = catalogOf(server);
  const views = metadata(call(server, 'GET', '/views')) as ViewDefinition[];
  const formFor = (command: string) => {
    const view = views.find((v) => v.kind === 'form' && v.command === command);
    if (!view) throw new Error(`no form view for ${command}`);
    return view;
  };

  it('the invoice form: totals Net, VAT, Total read from net, tax, total of sales.invoice-posted', () => {
    const invoice = views.find((v) => v.id === 'sales.invoice')!;
    expect(invoice.command).toBe('sales.post-invoice');
    expect(invoice.title.en).toBe('New sales invoice');
    expect(invoice.totals?.map((t) => [t.label.en, t.event, t.field])).toEqual([
      ['Net', 'sales.invoice-posted', 'net'],
      ['VAT', 'sales.invoice-posted', 'tax'],
      ['Total', 'sales.invoice-posted', 'total'],
    ]);
  });

  // Changed for #199 (spec ui-hints UH36): the money hint moved into the contract ([Money("currency")]), so the view
  // carries no hints at all; the unit price is still in the invoice currency, from the metadata.
  it('the invoice form hints: product group and tax category are lookups, the unit price is in the invoice currency', () => {
    // Lookups come from the generated reference (ADR 0009 item 9); money from the generated money hint.
    expect(views.find((v) => v.id === 'sales.invoice')!.fieldHints).toBeUndefined();
    const lines = catalog.commands.find((c) => c.name === 'sales.post-invoice')!.fields.find((f) => f.name === 'lines')!;
    expect(lines.fields?.find((f) => f.name === 'unitPrice')).toMatchObject({ type: 'money', currencyField: 'currency' });
  });

  it('the credit memo form: "Credit memo", the invoice number picked from the sales-invoice lookup', () => {
    const credit = views.find((v) => v.id === 'sales.credit-memo')!;
    expect(credit.command).toBe('sales.post-credit-memo');
    expect(credit.title.en).toBe('Credit memo');
    expect(credit.fieldHints?.['invoiceNo'], 'the picker comes from the generated reference').toBeUndefined();
    expect(credit.totals?.map((t) => [t.event, t.field])).toEqual([
      ['sales.credit-memo-posted', 'net'],
      ['sales.credit-memo-posted', 'tax'],
      ['sales.credit-memo-posted', 'total'],
    ]);
  });

  it.each(['customer.create', 'customer.update'])('the %s form picks the posting group from customer-posting-group', (command) => {
    expect(formFor(command).fieldHints?.['postingGroup'], 'the picker comes from the generated reference').toBeUndefined();
  });

  it('every view the mock serves is valid against the catalog it serves', () => {
    // [SCENARIO] An invalid view is not rendered (the generated form is shown instead), so a mock view that
    // does not fit the real contract would make the e2e tests run against a layout no one designed.
    for (const view of views) expect(validateView(view, catalog, views), view.id).toEqual([]);
  });

  it('the sales invoice list names the designed invoice form that creates its rows (#221)', () => {
    // [SCENARIO] #221: Sales invoices offers New sales invoice; the server's sales.invoice-list says the same.
    const list = views.find((v) => v.id === 'sales.invoice-list');
    expect(list?.create).toEqual({ view: 'sales.invoice' });
    expect(views.find((v) => v.id === 'sales.invoice')).toMatchObject({ kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' } });
  });
});

describe('mock: catalog of record types', () => {
  const server = new MockServer();
  const byEntity = (entity: string): RecordMeta => recordMeta(server, entity);

  it('ships customer, sales-invoice and sales-credit-memo', () => {
    // Other slices add their record types beside these (currencies spec X61, X63: currency and schedule).
    expect((catalogOf(server).records ?? []).map((r) => r.entity)).toEqual(expect.arrayContaining(['customer', 'sales-credit-memo', 'sales-invoice']));
  });

  it('customer: labels, stream sales.customer, title, history; Balance explains the customer balance; related invoices; Edit', () => {
    const customer = byEntity('customer');
    expect(customer.label).toEqual({ en: 'Customer', et: 'Klient' });
    expect(customer.stream).toBe('sales.customer');
    expect(customer.titleField).toBe('name');
    expect(customer.history).toBe(true);
    const balance = customer.fields.find((f) => f.label.en === 'Balance')!;
    expect(balance.type).toBe('money');
    expect(balance.hints?.importance).toBe('primary');
    expect(balance.hints?.explain).toEqual({ kind: 'balance', party: 'customer' });
    const days = customer.fields.find((f) => f.label.en === 'Payment terms (days)')!;
    expect(days.type).toBe('integer');
    expect(customer.related?.[0]).toMatchObject({ query: 'sales.invoice-list', filter: 'customerId' });
    expect(customer.related?.[0]?.label.en).toBe('Sales invoices');
    const edit = customer.actions?.find((a) => a.command === 'customer.update');
    expect(edit?.label?.en).toBe('Edit');
  });

  it('customer Edit prefills the customer and its version, so a stale edit is refused (optimistic concurrency)', () => {
    const edit = byEntity('customer').actions!.find((a) => a.command === 'customer.update')!;
    expect(edit.prefill).toMatchObject({ customerId: '$self', expectedVersion: '$version' });
  });

  it('sales-invoice: stream sales.invoice, number "no" as title and number, status options, journal, Total explains the document, Credit while posted', () => {
    const invoice = byEntity('sales-invoice');
    expect(invoice.label).toEqual({ en: 'Sales invoice', et: 'Müügiarve' });
    expect(invoice.stream).toBe('sales.invoice');
    expect(invoice.titleField).toBe('no');
    expect(invoice.numberField).toBe('no');
    expect(invoice.history).toBe(true);
    expect(invoice.journal).toBe(true);
    const status = invoice.fields.find((f) => f.name === invoice.statusField)!;
    expect(status.options).toEqual([
      { value: 'posted', label: { en: 'Posted', et: 'Kinnitatud' } },
      { value: 'credited', label: { en: 'Credited', et: 'Krediteeritud' } },
    ]);
    const total = invoice.fields.find((f) => f.label.en === 'Total')!;
    expect(total.hints?.explain).toEqual({ kind: 'document', numberField: 'no' });
    const lines = invoice.fields.find((f) => f.type === 'lines')!;
    expect(lines.fields!.map((f) => f.label.en)).toEqual(
      expect.arrayContaining(['Description', 'Quantity', 'Unit price', 'Product posting group', 'Tax category', 'Amount']),
    );
    const quantity = lines.fields!.find((f) => f.label.en === 'Quantity')!;
    expect(quantity.type).toBe('decimal');
    // A number in the metadata must reach the UI as a number (a scale "6" would be a string after parseJsonExact).
    expect(quantity.scale === undefined || typeof quantity.scale === 'number', 'scale must be a number when given').toBe(true);
    expect(lines.fields!.find((f) => f.label.en === 'Unit price')!.type).toBe('money');
    const credit = invoice.actions?.find((a) => a.command === 'sales.post-credit-memo');
    expect(credit?.label?.en).toBe('Credit');
    expect(credit?.prefill).toEqual({ invoiceNo: 'no', postingDate: '$today' });
    expect(credit?.when).toEqual({ field: invoice.statusField, equals: 'posted' });
    expect(invoice.related?.[0]?.label.en).toBe('Credit memos');
    expect(invoice.related?.[0]).toMatchObject({ query: 'sales.credit-memo-list', filter: 'invoiceId' });
  });

  it('sales-credit-memo: labels, stream sales.credit-memo, history, journal', () => {
    const memo = byEntity('sales-credit-memo');
    expect(memo.label).toEqual({ en: 'Credit memo', et: 'Kreeditarve' });
    expect(memo.stream).toBe('sales.credit-memo');
    expect(memo.titleField).toBe('no');
    expect(memo.history).toBe(true);
    expect(memo.journal).toBe(true);
  });
});

describe('mock: records', () => {
  it('a seeded customer, with its stream', () => {
    const server = new MockServer();
    const customer = record(server, 'customer', 'cust-2');
    expect(customer.id).toBe('cust-2');
    expect(customer.entity).toBe('customer');
    expect(customer.stream).toBe('sales.customer/cust-2');
    expect(customer.values['name']).toBe('Aknad ja Uksed AS');
    same(customer.values['paymentTermsDays'], '21');
    expect(customer.version).toBeGreaterThanOrEqual(2);
  });

  it('unknown ids are 404, as are customers of another company', () => {
    const server = new MockServer();
    expect(call(server, 'GET', '/records/customer/cust-404').status).toBe(404);
    expect(call(server, 'GET', '/records/sales-invoice/SI-1').status).toBe(404); // no invoices after a reset
    expect(call(server, 'GET', '/records/sales-credit-memo/SC-1').status).toBe(404);
    expect(call(server, 'GET', '/records/customer/cust-4').status).toBe(404); // cust-4 is in company naidis
  });

  it('every route needs the dev token', () => {
    const server = new MockServer();
    const anonymous = { 'x-company-id': 'demo', 'content-type': 'application/json' };
    expect(call(server, 'GET', '/records/customer/cust-1', '', anonymous).status).toBe(401);
    expect(call(server, 'GET', '/history/sales.customer/cust-2', '', anonymous).status).toBe(401);
    expect(call(server, 'POST', '/explain', BALANCE, anonymous).status).toBe(401);
  });
});

describe('mock: seeded history (C2)', () => {
  it('cust-2: created by accountant@dev with 14 days, then the agent intake changed 14 -> 21 for accountant@dev', () => {
    const h = history(new MockServer(), 'sales.customer', 'cust-2', true);
    expect(h.record).toBe('sales.customer/cust-2');
    expect(h.changes).toHaveLength(2);
    const [created, changed] = h.changes;
    expect(created!.actor).toEqual({ id: 'accountant@dev', kind: 'person' });
    expect(Date.parse(created!.at)).toBe(Date.parse('2026-11-02T09:05:00Z'));
    expect(created!.fields.find((f) => f.field === 'paymentTermsDays')?.after).toBe('14');

    expect(changed!.command).toBe('customer.update');
    expect(changed!.actor).toEqual({ id: 'intake', kind: 'agent' });
    expect(changed!.onBehalfOf).toEqual({ id: 'accountant@dev', kind: 'person' });
    expect(Date.parse(changed!.at)).toBe(Date.parse('2026-11-04T14:40:00Z'));
    expect(changed!.fields).toEqual([{ field: 'paymentTermsDays', before: '14', after: '21' }]);
    expect(changed!.reason).toBe('The signed contract says 21 days.');
    expect([changed!.fromVersion, changed!.toVersion]).toEqual([1, 2]);
  });

  it('the reason only with includeFreeText=true (design rule 7)', () => {
    const h = history(new MockServer(), 'sales.customer', 'cust-2', false);
    expect(h.changes[1]!.reason).toBeNull();
    expect(h.changes[1]!.actor).toEqual({ id: 'intake', kind: 'agent' }); // ids are always returned
  });

  it('cust-1 was created by accountant@dev on 2026-11-02 09:00 UTC', () => {
    const h = history(new MockServer(), 'sales.customer', 'cust-1', true);
    expect(h.changes[0]!.actor).toEqual({ id: 'accountant@dev', kind: 'person' });
    expect(Date.parse(h.changes[0]!.at)).toBe(Date.parse('2026-11-02T09:00:00Z'));
  });

  it('a stream with no events: version 0, no changes', () => {
    const h = history(new MockServer(), 'sales.invoice', 'SI-404', true);
    expect(h.version).toBe(0);
    expect(h.changes).toEqual([]);
  });
});

describe('mock: customer.update (the real contract)', () => {
  it('admin@dev changes only the payment terms: a change by that person, the rest unchanged', () => {
    // [SCENARIO] null/absent members mean "unchanged" on the server: Edit sends what the form holds, but a
    // command that names one field must not blank the others.
    const server = new MockServer();
    const current = record(server, 'customer', 'cust-2');
    const body = `{"commandId":"${newId()}","customerId":"cust-2","paymentTermsDays":30,"expectedVersion":${current.version}}`;
    const { status, result } = execute(server, 'customer.update', body);
    expectOk(status, 'customer.update must succeed');
    expect(result.status).toBe('committed');

    const h = history(server, 'sales.customer', 'cust-2', true);
    expect(h.changes).toHaveLength(3);
    const last = h.changes[2]!;
    expect(last.command).toBe('customer.update');
    expect(last.actor).toEqual({ id: 'admin@dev', kind: 'person' });
    expect(last.onBehalfOf).toBeNull();
    expect(last.fields).toContainEqual({ field: 'paymentTermsDays', before: '21', after: '30' });
    expect(Date.parse(last.at)).toBe(Date.parse('2026-11-05T09:00:00Z'));
    const after = record(server, 'customer', 'cust-2');
    same(after.values['paymentTermsDays'], '30');
    expect(after.values['name'], 'an absent name means unchanged').toBe('Aknad ja Uksed AS');
    expect(after.version).toBe(current.version + 1);
  });

  it('a stale expectedVersion is refused customer.version-conflict on expectedVersion and changes nothing', () => {
    // [SCENARIO] Two people opened the same customer; the second save must not silently overwrite the first.
    const server = new MockServer();
    const current = record(server, 'customer', 'cust-2');
    const errors = refusal(server, 'customer.update', { customerId: 'cust-2', paymentTermsDays: 45, expectedVersion: current.version - 1 });
    expect(errors[0]).toMatchObject({ code: 'customer.version-conflict', field: 'expectedVersion' });
    same(record(server, 'customer', 'cust-2').values['paymentTermsDays'], '21');
    expect(history(server, 'sales.customer', 'cust-2', true).changes).toHaveLength(2);
  });

  it('an unknown customer is refused customer.not-found', () => {
    const errors = refusal(new MockServer(), 'customer.update', { customerId: 'cust-404', paymentTermsDays: 30 });
    expect(errors[0]?.code).toBe('customer.not-found');
  });
});

describe('mock: customer.create (the real contract)', () => {
  const customerId = '7a1c2f4e-3b5d-4e6f-8a9b-0c1d2e3f4a5b';

  it('creates the customer under the client\'s customerId; payment terms default to 14; history by the person', () => {
    const server = new MockServer();
    const body = `{"commandId":"${newId()}","customerId":"${customerId}","name":"Saare Kala OÜ","postingGroup":"DOMESTIC","registrationNumber":"16000001"}`;
    const { status, result } = execute(server, 'customer.create', body);
    expectOk(status, 'customer.create must succeed');
    expect(result.status).toBe('committed');

    const created = record(server, 'customer', customerId);
    expect(created.stream).toBe(`sales.customer/${customerId}`);
    expect(created.values['name']).toBe('Saare Kala OÜ');
    expect(refId(created.values[fieldNamed(server, 'customer', 'Posting group')])).toBe('DOMESTIC');
    same(created.values['paymentTermsDays'], '14');
    const h = history(server, 'sales.customer', customerId, true);
    expect(h.changes).toHaveLength(1);
    expect(h.changes[0]).toMatchObject({ command: 'customer.create', actor: { id: 'admin@dev', kind: 'person' } });
  });

  it.each<[string, Record<string, unknown>, string, string]>([
    ['no name', { name: '  ', postingGroup: 'DOMESTIC' }, 'customer.name-required', 'name'],
    ['an empty posting group', { name: 'Saare Kala OÜ', postingGroup: '' }, 'customer.posting-group-not-found', 'postingGroup'],
    ['an unknown posting group', { name: 'Saare Kala OÜ', postingGroup: 'XYZ' }, 'customer.posting-group-not-found', 'postingGroup'],
    ['negative payment terms', { name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC', paymentTermsDays: -1 }, 'customer.payment-terms-invalid', 'paymentTermsDays'],
  ])('%s is refused %s on %s', (_name, body, code, field) => {
    const server = new MockServer();
    const errors = refusal(server, 'customer.create', { customerId: newId(), ...body });
    expect(errors).toContainEqual(expect.objectContaining({ code, field }));
  });

  it('a customerId already used is refused customer.exists (the client must draw a new one per intent)', () => {
    const server = new MockServer();
    const first = { customerId, name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC' };
    expectOk(call(server, 'POST', '/commands/customer.create', JSON.stringify({ commandId: newId(), ...first })).status, 'the first create');
    const errors = refusal(server, 'customer.create', { ...first, name: 'Teine OÜ' });
    expect(errors[0]?.code).toBe('customer.exists');
    expect(record(server, 'customer', customerId).values['name']).toBe('Saare Kala OÜ');
  });

  it('there is no duplicate registration number rule (the server has none)', () => {
    const server = new MockServer();
    const reg = String(record(server, 'customer', 'cust-1').values['registrationNumber'] ?? '');
    const body = JSON.stringify({ commandId: newId(), customerId: newId(), name: 'Teine Puit OÜ', postingGroup: 'DOMESTIC', registrationNumber: reg || '12345678' });
    expectOk(call(server, 'POST', '/commands/customer.create', body).status, 'a second customer with the same registration number');
  });
});

describe('mock: posting SI-1 (U4, E1)', () => {
  it('commits SI-1 on the stream sales.invoice/SI-1 with the server\'s event data', () => {
    const server = new MockServer();
    const result = postInvoice(server);
    expect(result.numbers.map((n) => n.number)).toContain('SI-1');
    const posted = result.events.find((e) => e.type === 'sales.invoice-posted')!;
    expect(posted.stream).toBe('sales.invoice/SI-1');
    expect(posted.data['no']).toBe('SI-1');
    expect(refId(posted.data['customerId'])).toBe('cust-1');
    expect(posted.data['customerName']).toBe('Põhja Puit OÜ');
    expect(posted.data['postingDate']).toBe('2026-11-05');
    expect(posted.data['dueDate']).toBe('2026-11-19'); // 14 days of payment terms
    expect(posted.data['currency']).toBe('EUR');
    same(posted.data['net'], '300.00');
    same(posted.data['tax'], '72.00');
    same(posted.data['total'], '372.00');
  });

  it('a given due date wins over the payment terms', () => {
    const server = new MockServer();
    const body = `{"commandId":"${newId()}","customerId":"cust-1","postingDate":"2026-11-05","dueDate":"2026-12-31","lines":[${LINE}]}`;
    const { result } = execute(server, 'sales.post-invoice', body);
    expect(result.events.find((e) => e.type === 'sales.invoice-posted')!.data['dueDate']).toBe('2026-12-31');
  });

  it('the invoice record at /records/sales-invoice/SI-1: number, posted, customer, dates, lines with their codes, totals', () => {
    const server = new MockServer();
    postInvoice(server);
    const invoice = record(server, 'sales-invoice', 'SI-1');
    expect(invoice.id).toBe('SI-1');
    expect(invoice.stream).toBe('sales.invoice/SI-1');
    expect(invoice.values['no']).toBe('SI-1');
    expect(invoice.values['status']).toBe('posted');
    expect(refId(invoice.values[fieldNamed(server, 'sales-invoice', 'Customer')])).toBe('cust-1');
    expect(invoice.values['postingDate']).toBe('2026-11-05');
    expect(invoice.values['dueDate']).toBe('2026-11-19');
    expect(invoice.values['currency']).toBe('EUR');
    const group = lineFieldNamed(server, 'sales-invoice', 'Product posting group');
    const category = lineFieldNamed(server, 'sales-invoice', 'Tax category');
    const lines = invoice.values[group.lines] as Record<string, unknown>[];
    expect(lines).toHaveLength(1);
    same(lines[0]!['quantity'], '3');
    expect(refId(lines[0]![group.field])).toBe('SERVICES');
    expect(refId(lines[0]![category.field])).toBe('STANDARD');
    same(invoice.values['tax'], '72.00');
    same(invoice.values['total'], '372.00');
  });

  it('the customer balance becomes 372.00', () => {
    const server = new MockServer();
    postInvoice(server);
    same(record(server, 'customer', 'cust-1').values['balance'], '372.00');
  });

  it('E1: explaining the balance lists SI-1 with its command, the person, the time and the source document', () => {
    const server = new MockServer();
    postInvoice(server);
    const { status, explanation } = explain(server, BALANCE);
    expect(status).toBe(200);
    same(explanation!.amount, '372.00');
    expect(explanation!.currency).toBe('EUR');
    expect(explanation!.entryCount).toBe(1);
    expect(explanation!.truncated).toBe(false);
    const entry = explanation!.entries[0]!;
    expect(entry.documentNo).toBe('SI-1');
    expect(entry.postingDate).toBe('2026-11-05');
    expect(entry.sequence).toMatch(/^\d+$/);
    expect(entry.command.command).toBe('sales.post-invoice');
    expect(entry.command.actor).toEqual({ id: 'admin@dev', kind: 'person' });
    expect(entry.command.onBehalfOf).toBeNull();
    expect(Date.parse(entry.command.committedAt)).toBe(Date.parse('2026-11-05T09:00:00Z'));
    expect(entry.command.streams).toContain('sales.invoice/SI-1');
  });

  it('the raw explain body is the server shape: signed amounts and events with streams', () => {
    const server = new MockServer();
    postInvoice(server);
    const raw = explain(server, '{"target":{"kind":"document","documentNo":"SI-1"},"includeFreeText":true}').raw as {
      entries: { lines: { account: string; amount: unknown }[]; command: { events: { stream: string; type: string }[] } }[];
    };
    const lines = raw.entries[0]!.lines;
    same(lines.find((l) => l.account === '1200')!.amount, '372.00');
    same(lines.find((l) => l.account === '3000')!.amount, '-300.00');
    same(lines.find((l) => l.account === '2410')!.amount, '-72.00');
    expect(raw.entries[0]!.command.events).toContainEqual(expect.objectContaining({ stream: 'sales.invoice/SI-1', type: 'sales.invoice-posted' }));
  });

  it('the journal of SI-1: receivables 1200 "SI-1 {customer}" first, revenue 3000 "SI-1 Teenused", VAT 2410 "SI-1 Standardmäär 24%"', () => {
    // [SCENARIO] The server's journal: one entry, receivables first, then revenue per sales account, then one
    // 2410 line per (tax category, rate) described in the company's language (Estonian for the demo
    // companies, whatever the UI language).
    const server = new MockServer();
    postInvoice(server);
    const { explanation } = explain(server, '{"target":{"kind":"document","documentNo":"SI-1"},"includeFreeText":true}');
    expect(explanation!.entries).toHaveLength(1);
    const lines = explanation!.entries[0]!.lines;
    expect(lines.map((l) => l.account)).toEqual(['1200', '3000', '2410']);
    const [receivable, revenue, vat] = lines;
    same(receivable!.debit, '372.00');
    expect(receivable!.party).toEqual({ kind: 'customer', id: 'cust-1' });
    expect(receivable!.description, 'the receivables line names the customer').toBe('SI-1 Põhja Puit OÜ');
    same(revenue!.credit, '300.00');
    expect(revenue!.description, 'the revenue line names its product posting group').toBe('SI-1 Teenused');
    same(vat!.credit, '72.00');
    expect(vat!.description).toBe('SI-1 Standardmäär 24%');
    same(explanation!.entries[0]!.amount, '0');
  });

  it('E2: explaining the 2410 line states the tax category, treatment, the dated rate, the tax date and the base', () => {
    const server = new MockServer();
    postInvoice(server);
    const doc = explain(server, '{"target":{"kind":"document","documentNo":"SI-1"},"includeFreeText":true}').explanation!;
    const entry = doc.entries[0]!;
    const vat = entry.lines.find((l) => l.account === '2410')!;
    const { status, explanation } = explain(
      server,
      `{"target":{"kind":"line","sequence":${entry.sequence},"line":${vat.index}},"includeFreeText":true}`,
    );
    expect(status).toBe(200);
    same(explanation!.amount, '-72.00');
    const line = explanation!.entries.flatMap((e) => e.lines).find((l) => l.account === '2410')!;
    const facts = Object.fromEntries(line.facts.map((f) => [f.code, { label: f.label, value: f.value }]));
    expect(facts).toEqual({
      'tax.category': { label: 'Tax category', value: 'STANDARD' },
      'tax.treatment': { label: 'Tax treatment', value: 'normal' },
      'tax.rate': { label: 'Tax rate (%)', value: '24' },
      'tax.valid-from': { label: 'Rate valid from', value: '2025-07-01' },
      'tax.date': { label: 'Tax date', value: '2026-11-05' },
      'tax.base': { label: 'Tax base', value: '300.00' },
    });
    const source = (code: string) => line.facts.find((f) => f.code === code)?.source;
    expect(source('tax.category')).toBe('finance.tax-category/demo:STANDARD');
    expect(source('tax.base')).toBe('sales.invoice/SI-1');
  });

  it('one 2410 line per tax category and rate; tax per line rounded half away from zero', () => {
    // 100.00 at 24% and 0.50 at 13% (ACCOMMODATION): 24.00 and 0.065 -> 0.07 (half away from zero, not
    // half-even 0.06). Each rate gets its own VAT line, so the VAT return can be built from the ledger.
    const server = new MockServer();
    const lines = [
      '{"description":"Consulting","quantity":1,"unitPrice":100.00,"productGroup":"SERVICES","taxCategory":"STANDARD"}',
      '{"description":"Room","quantity":1,"unitPrice":0.50,"productGroup":"SERVICES","taxCategory":"ACCOMMODATION"}',
    ];
    const body = `{"commandId":"${newId()}","customerId":"cust-1","postingDate":"2026-11-05","lines":[${lines.join(',')}]}`;
    const { status, result } = execute(server, 'sales.post-invoice', body);
    expectOk(status, 'an invoice with two tax categories');
    const vat = result.journalLines.filter((l) => l.account === '2410');
    expect(vat).toHaveLength(2);
    const byDescription = Object.fromEntries(vat.map((l) => [l.description, l.credit]));
    same(byDescription['SI-1 Standardmäär 24%'], '24.00');
    same(byDescription['SI-1 Majutusteenus 13%'], '0.07');
    same(result.events.find((e) => e.type === 'sales.invoice-posted')!.data['tax'], '24.07');
  });

  it('unknown targets are 404 explain.not-found', () => {
    const server = new MockServer();
    postInvoice(server);
    const doc = call(server, 'POST', '/explain', '{"target":{"kind":"document","documentNo":"SI-404"},"includeFreeText":true}');
    expect(doc.status).toBe(404);
    expect(errorCode(doc)).toBe('explain.not-found');
    const entry = call(server, 'POST', '/explain', '{"target":{"kind":"entry","sequence":999999},"includeFreeText":true}');
    expect(entry.status).toBe(404);
    expect(errorCode(entry)).toBe('explain.not-found');
  });

  it('a balance with nothing posted is 200 with 0 and no entries', () => {
    const { status, explanation } = explain(new MockServer(), BALANCE);
    expect(status).toBe(200);
    same(explanation!.amount, '0');
    expect(explanation!.entries).toEqual([]);
  });
});

describe('mock: sales.post-invoice refusals (the server\'s codes and fields)', () => {
  const line = { description: 'Consulting', quantity: 3, unitPrice: 100, productGroup: 'SERVICES', taxCategory: 'STANDARD' };
  const invoice = (over: Record<string, unknown> = {}, lineOver: Record<string, unknown> = {}) => ({
    customerId: 'cust-1',
    postingDate: '2026-11-05',
    lines: [{ ...line, ...lineOver }],
    ...over,
  });

  it('no lines is refused invoice.no-lines', () => {
    expect(refusal(new MockServer(), 'sales.post-invoice', invoice({ lines: [] })).map((e) => e.code)).toContain('invoice.no-lines');
  });

  it.each<[string, Record<string, unknown>, string, string]>([
    ['a line without a description', invoice({}, { description: '' }), 'invoice.description-required', 'lines[0].description'],
    ['a zero quantity', invoice({}, { quantity: 0 }), 'invoice.quantity-invalid', 'lines[0].quantity'],
    ['a negative unit price', invoice({}, { unitPrice: -1 }), 'invoice.unit-price-invalid', 'lines[0].unitPrice'],
    ['an unknown product group', invoice({}, { productGroup: 'NOPE' }), 'setup.missing-posting-setup', 'lines[0].productGroup'],
    ['an unknown tax category', invoice({}, { taxCategory: 'NOPE' }), 'tax.category-not-found', 'lines[0].taxCategory'],
    ['an unknown customer', invoice({ customerId: 'cust-404' }), 'customer.not-found', 'customerId'],
  ])('%s is refused %s on %s', (_name, body, code, field) => {
    expect(refusal(new MockServer(), 'sales.post-invoice', body)).toContainEqual(expect.objectContaining({ code, field }));
  });

  it('a currency other than EUR is refused currency.not-found', () => {
    expect(refusal(new MockServer(), 'sales.post-invoice', invoice({ currency: 'USD' })).map((e) => e.code)).toContain('currency.not-found');
  });

  it('a closed period is refused period.closed on postingDate with the next step period.reopen (U7)', () => {
    const errors = refusal(new MockServer(), 'sales.post-invoice', invoice({ postingDate: '2026-10-15' }));
    expect(errors).toContainEqual(expect.objectContaining({ code: 'period.closed', field: 'postingDate' }));
    expect(errors.find((e) => e.code === 'period.closed')?.suggestion?.command).toBe('period.reopen');
  });

  it('a refused invoice draws no number and posts nothing', () => {
    const server = new MockServer();
    refusal(server, 'sales.post-invoice', invoice({}, { taxCategory: 'NOPE' }));
    postInvoice(server);
    expect(record(server, 'sales-invoice', 'SI-1').values['no']).toBe('SI-1');
    same(record(server, 'customer', 'cust-1').values['balance'], '372.00');
  });
});

describe('mock: credit memo SC-1 (U6, V4)', () => {
  it('reverses every line of SI-1 and links SC-1 to it', () => {
    const server = new MockServer();
    postInvoice(server);
    const result = postCreditMemo(server);
    expect(result.numbers.map((n) => n.number)).toContain('SC-1');
    const posted = result.events.find((e) => e.type === 'sales.credit-memo-posted')!;
    expect(posted.stream).toBe('sales.credit-memo/SC-1');
    expect(posted.data['no']).toBe('SC-1');
    expect(posted.data['invoiceNo']).toBe('SI-1');
    same(posted.data['total'], '372.00');
    const credited = result.events.find((e) => e.type === 'sales.invoice-credited')!;
    expect(credited.stream).toBe('sales.invoice/SI-1');
    expect(credited.data).toMatchObject({ invoiceNo: 'SI-1', creditMemoNo: 'SC-1' });

    const line = (account: string) => result.journalLines.find((l) => l.account === account)!;
    same(line('1200').credit, '372.00');
    same(line('3000').debit, '300.00');
    same(line('2410').debit, '72.00');
    expect(line('2410').description).toBe('SC-1 Standardmäär 24%');
  });

  it('the VAT line of SC-1 carries the same tax category and dated rate', () => {
    const server = new MockServer();
    postInvoice(server);
    postCreditMemo(server);
    const doc = explain(server, '{"target":{"kind":"document","documentNo":"SC-1"},"includeFreeText":true}').explanation!;
    const vat = doc.entries[0]!.lines.find((l) => l.account === '2410')!;
    same(vat.debit, '72.00');
    const facts = Object.fromEntries(vat.facts.map((f) => [f.code, f.value]));
    expect(facts).toMatchObject({ 'tax.category': 'STANDARD', 'tax.rate': '24', 'tax.valid-from': '2025-07-01' });
    same(String(facts['tax.base']).replace(/^-/, ''), '300.00');
  });

  it('the invoice becomes credited; the credit memo record at SC-1 links to it', () => {
    const server = new MockServer();
    postInvoice(server);
    postCreditMemo(server);
    expect(record(server, 'sales-invoice', 'SI-1').values['status']).toBe('credited');
    const memo = record(server, 'sales-credit-memo', 'SC-1');
    expect(memo.stream).toBe('sales.credit-memo/SC-1');
    expect(memo.values['no']).toBe('SC-1');
    expect(refId(memo.values[fieldNamed(server, 'sales-credit-memo', 'Invoice')])).toBe('SI-1');
  });

  it('the customer balance returns to 0.00 and its explanation lists both entries, in order', () => {
    const server = new MockServer();
    postInvoice(server);
    postCreditMemo(server);
    same(record(server, 'customer', 'cust-1').values['balance'], '0.00');
    const { explanation } = explain(server, BALANCE);
    same(explanation!.amount, '0');
    expect(explanation!.entryCount).toBe(2);
    expect(explanation!.entries.map((e) => e.documentNo)).toEqual(['SI-1', 'SC-1']);
    const memo = explanation!.entries[1]!;
    expect(memo.command.command).toBe('sales.post-credit-memo');
    expect(memo.command.streams).toContain('sales.credit-memo/SC-1');
  });

  it('crediting an already credited invoice is refused invoice.already-credited on invoiceNo', () => {
    const server = new MockServer();
    postInvoice(server);
    postCreditMemo(server);
    const errors = refusal(server, 'sales.post-credit-memo', { invoiceNo: 'SI-1', postingDate: '2026-11-05' });
    expect(errors[0]).toMatchObject({ code: 'invoice.already-credited', field: 'invoiceNo' });
    same(record(server, 'customer', 'cust-1').values['balance'], '0.00');
  });

  it('a credit memo dated before its invoice is refused credit-memo.before-invoice on postingDate', () => {
    const server = new MockServer();
    postInvoice(server);
    const errors = refusal(server, 'sales.post-credit-memo', { invoiceNo: 'SI-1', postingDate: '2026-11-04' });
    expect(errors).toContainEqual(expect.objectContaining({ code: 'credit-memo.before-invoice', field: 'postingDate' }));
    expect(record(server, 'sales-invoice', 'SI-1').values['status']).toBe('posted');
  });

  it('an unknown invoice is refused invoice.not-found', () => {
    const server = new MockServer();
    postInvoice(server);
    expect(refusal(server, 'sales.post-credit-memo', { invoiceNo: 'SI-404', postingDate: '2026-11-05' })[0]?.code).toBe('invoice.not-found');
  });

  it('simulating the credit memo shows the reversing lines and writes nothing', () => {
    const server = new MockServer();
    postInvoice(server);
    const commandId = newId();
    const res = call(server, 'POST', '/commands/sales.post-credit-memo/simulate', CREDIT_BODY(commandId));
    expectOk(res.status, 'simulate must succeed');
    const result = adaptResult(wire(res), 'simulated', commandId);
    expect(result.status).toBe('simulated');
    same(result.journalLines.find((l) => l.account === '1200')!.credit, '372.00');
    expect(record(server, 'sales-invoice', 'SI-1').values['status']).toBe('posted');
  });
});

describe('mock: queries and lookups', () => {
  it('sales.invoice-list filters by customerId; a row\'s id is the invoice number', () => {
    const server = new MockServer();
    expect(wire(call(server, 'GET', '/queries/sales.invoice-list?customerId=cust-1'))).toEqual([]);
    postInvoice(server);
    const rows = wire(call(server, 'GET', '/queries/sales.invoice-list?customerId=cust-1')) as Record<string, unknown>[];
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({ id: 'SI-1', postingDate: '2026-11-05', dueDate: '2026-11-19' });
    expect(rows[0]![columnNamed(server, 'sales.invoice-list', 'No.')]).toBe('SI-1');
    same(rows[0]!['total'], '372.00');
    expect(wire(call(server, 'GET', '/queries/sales.invoice-list?customerId=cust-2'))).toEqual([]);
    expect((wire(call(server, 'GET', '/queries/sales.invoice-list')) as unknown[]).length).toBe(1);
  });

  it('sales.credit-memo-list filters by invoiceId (the invoice number)', () => {
    const server = new MockServer();
    postInvoice(server);
    postCreditMemo(server);
    const rows = wire(call(server, 'GET', '/queries/sales.credit-memo-list?invoiceId=SI-1')) as Record<string, unknown>[];
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({ id: 'SC-1' });
    expect(wire(call(server, 'GET', '/queries/sales.credit-memo-list?invoiceId=SI-9'))).toEqual([]);
  });

  it('customer posting groups: DOMESTIC, EU, FOREIGN with their descriptions (label = code)', () => {
    const options = wire(call(new MockServer(), 'GET', '/lookup/customer-posting-group?q=')) as { id: string; label: string; detail?: string }[];
    expect(options).toEqual([
      { id: 'DOMESTIC', label: 'DOMESTIC', detail: 'Kodumaised kliendid' },
      { id: 'EU', label: 'EU', detail: 'Kliendid teistes EL-i liikmesriikides' },
      { id: 'FOREIGN', label: 'FOREIGN', detail: 'Kliendid väljaspool EL-i' },
    ]);
  });

  it('product posting groups: SERVICES and GOODS', () => {
    const options = wire(call(new MockServer(), 'GET', '/lookup/product-posting-group?q=')) as { id: string; label: string; detail?: string }[];
    expect(options.map((o) => o.id)).toEqual(['SERVICES', 'GOODS']);
    expect(options[0]).toMatchObject({ id: 'SERVICES', label: 'SERVICES' });
    expect(options[0]!.detail).toContain('Teenused');
    expect(options[1]!.detail).toContain('Kaubad');
  });

  it('tax categories: STANDARD, ACCOMMODATION, REDUCED-9, ZERO', () => {
    const options = wire(call(new MockServer(), 'GET', '/lookup/tax-category?q=')) as { id: string; label: string; detail?: string }[];
    expect(options.map((o) => o.id)).toEqual(['STANDARD', 'ACCOMMODATION', 'REDUCED-9', 'ZERO']);
    expect(options[0]).toMatchObject({ id: 'STANDARD', label: 'STANDARD' });
    expect(options[0]!.detail).toContain('Standardmäär');
    expect(options[1]!.detail).toContain('Majutusteenus');
  });

  it('sales invoices can be looked up by number: id = label = number, detail = customer · date · total currency (U11)', () => {
    const server = new MockServer();
    postInvoice(server);
    const options = wire(call(server, 'GET', '/lookup/sales-invoice?q=SI')) as { id: string; label: string; detail?: string }[];
    // 3 x 100.00 + 24% VAT = 372.00
    expect(options).toContainEqual(expect.objectContaining({ id: 'SI-1', label: 'SI-1', detail: 'Põhja Puit OÜ · 2026-11-05 · 372.00 EUR' }));
  });

  it('customers can be looked up by name', () => {
    const options = wire(call(new MockServer(), 'GET', '/lookup/customer?q=Aknad')) as { id: string; label: string }[];
    expect(options).toContainEqual(expect.objectContaining({ id: 'cust-2', label: 'Aknad ja Uksed AS' }));
  });
});

describe('mock: clock', () => {
  it('the first committed command after a reset is 09:00Z; each further commit adds a minute; simulate and refusals do not count', () => {
    const server = new MockServer();
    server.reset();
    const simulateId = newId();
    expectOk(call(server, 'POST', '/commands/sales.post-invoice/simulate', INVOICE_BODY(simulateId)).status, 'simulate must succeed');
    expect(call(server, 'POST', '/commands/sales.post-credit-memo', CREDIT_BODY(newId(), 'SI-404')).status).toBeGreaterThanOrEqual(400);
    postInvoice(server);
    postCreditMemo(server);
    const { explanation } = explain(server, BALANCE);
    expect(explanation!.entries.map((e) => Date.parse(e.command.committedAt))).toEqual([
      Date.parse('2026-11-05T09:00:00Z'),
      Date.parse('2026-11-05T09:01:00Z'),
    ]);
  });

  it('POST /__reset restarts the clock and clears invoices', () => {
    const server = new MockServer();
    postInvoice(server);
    call(server, 'POST', '/__reset');
    expect(call(server, 'GET', '/records/sales-invoice/SI-1').status).toBe(404);
    postInvoice(server);
    const { explanation } = explain(server, BALANCE);
    expect(Date.parse(explanation!.entries[0]!.command.committedAt)).toBe(Date.parse('2026-11-05T09:00:00Z'));
  });
});
