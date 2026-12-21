// Seed data of the local mock API. Commands are the server's: GET /contracts serves the generated
// contracts/ui-metadata.json as it is (design rule 5: one contract), so the forms, payloads and
// labels are the real ones. The mock adds only what the server does not serve yet — record types,
// queries (lists), views, lookups, companies and the queue — and one command the server lacks
// (period.reopen). See docs/adr/0005-record-and-explain-ui.md.

import uiMetadata from '../../contracts/ui-metadata.json';
import type { CommandMeta, FieldMeta, QueryMeta, RecordMeta } from '../src/contracts/types.ts';
import type { Company, QueueItem } from '../src/api/client.ts';
import type { ViewDefinition, ViewSection } from '../src/views/viewDefinition.ts';
import { PRODUCTION_VIEWS } from './productionViews.ts';
import { PLANNING_VIEWS } from './planningViews.ts';
import { TOY_LIST_PRICE } from './salesOrders.ts';

/** The generated UI metadata of the server, unchanged. */
export const SERVER_METADATA = uiMetadata as unknown as { version: string; languages: string[]; commands: { name: string }[]; events: unknown[] };

/** Commands the server does not have yet, in the client shape. */
const periodReopen: CommandMeta = {
  name: 'period.reopen',
  module: 'period',
  label: { et: 'Ava periood uuesti', en: 'Reopen period' },
  simulate: true,
  scopes: ['setup.admin'],
  fields: [
    { name: 'commandId', type: 'id', required: true, label: { et: 'Käsu id', en: 'Command id' }, hints: { hidden: true } },
    {
      name: 'period',
      type: 'text',
      required: true,
      maxLength: 7,
      label: { et: 'Periood (AAAA-KK)', en: 'Period (YYYY-MM)' },
      hints: { importance: 'primary' },
    },
  ],
};

/**
 * annual-report.record-filing (spec annual-report, increment C) until contracts/ui-metadata.json is generated with it; the
 * generated one wins.
 */
const recordFiling: CommandMeta = {
  name: 'annual-report.record-filing',
  module: 'reporting',
  label: { et: 'Märgi majandusaasta aruanne esitatuks', en: 'Record annual report filing' },
  simulate: true,
  scopes: ['annual-report.file'],
  fields: [
    { name: 'commandId', type: 'id', required: true, label: { et: 'Käsu id', en: 'Command id' }, hints: { hidden: true } },
    { name: 'definition', type: 'text', required: true, label: { et: 'Aruande vorm', en: 'Definition' } },
    { name: 'fiscalYearStart', type: 'date', required: true, label: { et: 'Majandusaasta algus', en: 'Fiscal year start' } },
    { name: 'on', type: 'date', required: true, label: { et: 'Esitamise kuupäev', en: 'Filing date' } },
    { name: 'expectedHash', type: 'text', required: true, label: { et: 'Oodatav faili räsi', en: 'Expected file hash' } },
  ],
};

const NOT_GENERATED = [recordFiling].filter((own) => !SERVER_METADATA.commands.some((c) => c.name === own.name));

/** Every command name the mock answers. */
export const COMMAND_NAMES = new Set([...SERVER_METADATA.commands.map((c) => c.name), ...NOT_GENERATED.map((c) => c.name), periodReopen.name]);

/** The scope a command needs in the mock: the one the generated metadata names (the server's scope catalog), else by module. */
export function scopeOf(command: string): string {
  const declared = ([...SERVER_METADATA.commands, ...NOT_GENERATED].find((c) => c.name === command) as { scopes?: string[] } | undefined)?.scopes?.[0];
  if (declared) return declared;
  if (command.startsWith('customer.')) return 'customer.write';
  if (command.startsWith('sales.')) return 'sales.post';
  return 'setup.admin';
}

// ---------- Setup records the pickers list (from the Estonian country pack) ----------

export const POSTING_GROUPS = [
  { id: 'DOMESTIC', label: 'DOMESTIC', detail: 'Kodumaised kliendid' },
  { id: 'EU', label: 'EU', detail: 'Kliendid teistes EL-i liikmesriikides' },
  { id: 'FOREIGN', label: 'FOREIGN', detail: 'Kliendid väljaspool EL-i' },
];

/** Vendor posting groups (the setup list, spec ui-polish U41). */
export const VENDOR_POSTING_GROUPS = [
  { code: 'DOMESTIC', description: 'Kodumaised hankijad', payablesAccount: '2100' },
  { code: 'EU', description: 'Hankijad teistes EL-i liikmesriikides', payablesAccount: '2100' },
];

/** The general posting setup: business group × product group → accounts (spec ui-polish U42). */
export const GENERAL_POSTING_SETUP: { businessGroup: string; productGroup: string; salesAccount: string | null; purchaseAccount: string | null }[] = [
  { businessGroup: 'DOMESTIC', productGroup: 'GOODS', salesAccount: '3000', purchaseAccount: '4100' },
  { businessGroup: 'DOMESTIC', productGroup: 'SERVICES', salesAccount: '3000', purchaseAccount: '4100' },
  { businessGroup: 'EU', productGroup: 'SERVICES', salesAccount: '3000', purchaseAccount: null },
  { businessGroup: 'FOREIGN', productGroup: 'SERVICES', salesAccount: '3000', purchaseAccount: null },
];

export const PRODUCT_GROUPS = [
  { id: 'SERVICES', label: 'SERVICES', detail: 'Teenused' },
  { id: 'GOODS', label: 'GOODS', detail: 'Kaubad' },
];

/** Tax categories with their dated rate (what the tax engine reads). */
export const TAX_CATEGORIES: { id: string; name: string; rate: string; validFrom: string | null; treatment: string }[] = [
  { id: 'STANDARD', name: 'Standardmäär', rate: '24', validFrom: '2025-07-01', treatment: 'normal' },
  { id: 'ACCOMMODATION', name: 'Majutusteenus', rate: '13', validFrom: '2025-01-01', treatment: 'normal' },
  { id: 'REDUCED-9', name: 'Vähendatud määr 9%', rate: '9', validFrom: '2025-01-01', treatment: 'normal' },
  { id: 'ZERO', name: 'Maksumäär 0%', rate: '0', validFrom: null, treatment: 'zero-rated' },
];

// ---------- Lists and record types (not generated by the server yet) ----------

const money = (name: string, et: string, en: string, hints?: FieldMeta['hints']): FieldMeta => ({
  name,
  type: 'money',
  required: true,
  label: { et, en },
  ...(hints ? { hints } : {}),
});

const customerList: QueryMeta = {
  name: 'customer.list',
  label: { et: 'Kliendid', en: 'Customers' },
  entity: 'customer',
  columns: [
    { name: 'id', type: 'id', required: true, label: { et: 'Id', en: 'Id' } },
    { name: 'name', type: 'text', required: true, label: { et: 'Nimi', en: 'Name' } },
    { name: 'registrationNumber', type: 'text', required: false, label: { et: 'Registrikood', en: 'Registration number' } },
    { name: 'vatNumber', type: 'text', required: false, label: { et: 'KMKR number', en: 'VAT number' } },
    { name: 'paymentTermsDays', type: 'integer', required: false, label: { et: 'Maksetähtaeg', en: 'Payment terms' } },
    { name: 'balance', type: 'money', required: false, label: { et: 'Saldo', en: 'Balance' }, hints: { explain: { kind: 'balance', party: 'customer' } } },
  ],
  // As the server's [Searchable] / [Sortable] (spec list-usability LU1).
  filters: [],
  ranges: [],
  search: ['name', 'registrationNumber', 'vatNumber'],
  sortable: ['name'],
  defaultSort: 'name',
};

const invoiceStatus: FieldMeta = {
  name: 'status',
  type: 'enum',
  required: true,
  label: { et: 'Olek', en: 'Status' },
  options: [
    { value: 'posted', label: { et: 'Kinnitatud', en: 'Posted' } },
    { value: 'credited', label: { et: 'Krediteeritud', en: 'Credited' } },
  ],
};

const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { et: 'Müügiarved', en: 'Sales invoices' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'id', required: true, label: { et: 'Id', en: 'Id' } },
    // `number` as the server's list row (spec list-usability LU1: sort=number); the records keep `no`.
    { name: 'number', type: 'text', required: true, label: { et: 'Number', en: 'No.' } },
    // Spec issued-numbers-and-annex-warnings IN50: the number the invoice was issued under elsewhere, after the number.
    { name: 'issuedNo', type: 'text', required: false, label: { et: 'Väljastatud nr', en: 'Issued no.' } },
    { name: 'customerName', type: 'text', required: true, label: { et: 'Klient', en: 'Customer' } },
    { name: 'customerId', type: 'text', required: true, label: { et: 'Kliendi id', en: 'Customer id' }, hints: { hidden: true } },
    { name: 'postingDate', type: 'date', required: true, label: { et: 'Kuupäev', en: 'Date' } },
    { name: 'dueDate', type: 'date', required: true, label: { et: 'Maksetähtaeg', en: 'Due date' } },
    money('total', 'Summa', 'Total', { explain: { kind: 'document', numberField: 'number' } }),
    invoiceStatus,
  ],
  filters: ['customerId', 'status'],
  ranges: ['postingDate'],
  search: ['number', 'customerName', 'issuedNo'],
  sortable: ['number', 'customerName', 'postingDate', 'dueDate'],
  defaultSort: '-postingDate',
};

const creditMemoList: QueryMeta = {
  name: 'sales.credit-memo-list',
  label: { et: 'Kreeditarved', en: 'Credit memos' },
  entity: 'sales-credit-memo',
  columns: [
    { name: 'id', type: 'id', required: true, label: { et: 'Id', en: 'Id' } },
    { name: 'number', type: 'text', required: true, label: { et: 'Number', en: 'No.' } },
    { name: 'issuedNo', type: 'text', required: false, label: { et: 'Väljastatud nr', en: 'Issued no.' } },
    { name: 'invoiceNo', type: 'text', required: true, label: { et: 'Arve', en: 'Invoice' } },
    { name: 'invoiceId', type: 'text', required: true, label: { et: 'Arve id', en: 'Invoice id' }, hints: { hidden: true } },
    { name: 'customerName', type: 'text', required: true, label: { et: 'Klient', en: 'Customer' } },
    { name: 'postingDate', type: 'date', required: true, label: { et: 'Kuupäev', en: 'Date' } },
    money('total', 'Summa', 'Total', { explain: { kind: 'document', numberField: 'number' } }),
  ],
  filters: ['invoiceId'],
  ranges: ['postingDate'],
  search: ['number', 'invoiceNo', 'customerName', 'issuedNo'],
  sortable: ['number', 'customerName', 'postingDate'],
  defaultSort: '-postingDate',
};

const customerRecord: RecordMeta = {
  entity: 'customer',
  label: { et: 'Klient', en: 'Customer' },
  stream: 'sales.customer',
  titleField: 'name',
  history: true,
  fields: [
    { name: 'name', type: 'text', required: true, label: { et: 'Nimi', en: 'Name' } },
    { name: 'registrationNumber', type: 'text', required: false, label: { et: 'Registrikood', en: 'Registration number' }, hints: { importance: 'primary' } },
    { name: 'vatNumber', type: 'text', required: false, label: { et: 'KMKR number', en: 'VAT number' }, hints: { importance: 'primary' } },
    { name: 'paymentTermsDays', type: 'integer', required: false, label: { et: 'Maksetähtaeg (päeva)', en: 'Payment terms (days)' }, hints: { importance: 'primary' } },
    { name: 'address', type: 'text', required: false, label: { et: 'Aadress', en: 'Address' } },
    { name: 'postingGroup', type: 'text', required: true, label: { et: 'Konteerimisgrupp', en: 'Posting group' } },
    money('balance', 'Saldo', 'Balance', { importance: 'primary', explain: { kind: 'balance', party: 'customer' } }),
  ],
  related: [
    {
      id: 'invoices',
      label: { et: 'Müügiarved', en: 'Sales invoices' },
      query: 'sales.invoice-list',
      filter: 'customerId',
      columns: ['number', 'postingDate', 'dueDate', 'total', 'status'],
    },
  ],
  actions: [
    {
      command: 'customer.update',
      label: { et: 'Muuda', en: 'Edit' },
      prefill: {
        customerId: '$self',
        name: 'name',
        postingGroup: 'postingGroup',
        paymentTermsDays: 'paymentTermsDays',
        registrationNumber: 'registrationNumber',
        vatNumber: 'vatNumber',
        address: 'address',
        expectedVersion: '$version',
      },
    },
  ],
  // History's "Restore this version" (spec slice-1-hardening H17), as the server describes it.
  restore: {
    command: 'customer.restore-version',
    label: { et: 'Taasta see versioon', en: 'Restore this version' },
    prefill: { customerId: '$self', version: '$historyVersion', expectedVersion: '$version' },
  },
};

const invoiceRecord: RecordMeta = {
  entity: 'sales-invoice',
  label: { et: 'Müügiarve', en: 'Sales invoice' },
  stream: 'sales.invoice',
  titleField: 'no',
  numberField: 'no',
  statusField: 'status',
  history: true,
  journal: true,
  fields: [
    { name: 'no', type: 'text', required: true, label: { et: 'Number', en: 'No.' } },
    invoiceStatus,
    { name: 'customer', type: 'reference', required: true, label: { et: 'Klient', en: 'Customer' }, reference: { entity: 'customer' }, hints: { importance: 'primary' } },
    { name: 'postingDate', type: 'date', required: true, label: { et: 'Kande kuupäev', en: 'Posting date' }, hints: { importance: 'primary' } },
    { name: 'dueDate', type: 'date', required: true, label: { et: 'Maksetähtaeg', en: 'Due date' }, hints: { importance: 'primary' } },
    { name: 'currency', type: 'text', required: true, label: { et: 'Valuuta', en: 'Currency' } },
    { name: 'reference', type: 'text', required: false, label: { et: 'Viide', en: 'Reference' } },
    // Spec ui-polish U15: the credit memo that credited the invoice, a link to it.
    { name: 'creditMemoNo', type: 'text', required: false, label: { et: 'Kreeditarve', en: 'Credit memo' }, reference: { entity: 'sales-credit-memo' } },
    {
      name: 'lines',
      type: 'lines',
      required: true,
      label: { et: 'Arve read', en: 'Invoice lines' },
      fields: [
        { name: 'description', type: 'text', required: true, label: { et: 'Kirjeldus', en: 'Description' } },
        { name: 'quantity', type: 'decimal', required: true, scale: 6, label: { et: 'Kogus', en: 'Quantity' } },
        { name: 'unitPrice', type: 'money', required: true, label: { et: 'Ühikuhind', en: 'Unit price' } },
        { name: 'productGroup', type: 'text', required: true, label: { et: 'Toote konteerimisgrupp', en: 'Product posting group' } },
        { name: 'taxCategory', type: 'text', required: true, label: { et: 'Maksukategooria', en: 'Tax category' } },
        { name: 'amount', type: 'money', required: true, label: { et: 'Summa', en: 'Amount' } },
      ],
    },
    money('net', 'Neto', 'Net'),
    money('tax', 'Käibemaks', 'VAT'),
    money('total', 'Kokku', 'Total', { importance: 'primary', explain: { kind: 'document', numberField: 'no' } }),
  ],
  related: [{ id: 'credit-memos', label: { et: 'Kreeditarved', en: 'Credit memos' }, query: 'sales.credit-memo-list', filter: 'invoiceId' }],
  actions: [
    {
      command: 'sales.post-credit-memo',
      label: { et: 'Krediteeri', en: 'Credit' },
      prefill: { invoiceNo: 'no', postingDate: '$today' },
      when: { field: 'status', equals: 'posted' },
    },
  ],
};

const creditMemoRecord: RecordMeta = {
  entity: 'sales-credit-memo',
  label: { et: 'Kreeditarve', en: 'Credit memo' },
  stream: 'sales.credit-memo',
  titleField: 'no',
  numberField: 'no',
  // Spec ui-polish U16: a posted credit memo shows its status tag.
  statusField: 'status',
  history: true,
  journal: true,
  fields: [
    { name: 'no', type: 'text', required: true, label: { et: 'Number', en: 'No.' } },
    { name: 'status', type: 'enum', required: true, label: { et: 'Olek', en: 'Status' }, options: [{ value: 'posted', label: { et: 'Kinnitatud', en: 'Posted' } }] },
    // U13: why the invoice was credited.
    { name: 'reason', type: 'text', required: false, label: { et: 'Põhjus', en: 'Reason' } },
    { name: 'invoice', type: 'reference', required: true, label: { et: 'Arve', en: 'Invoice' }, reference: { entity: 'sales-invoice' }, hints: { importance: 'primary' } },
    { name: 'customer', type: 'reference', required: true, label: { et: 'Klient', en: 'Customer' }, reference: { entity: 'customer' }, hints: { importance: 'primary' } },
    { name: 'postingDate', type: 'date', required: true, label: { et: 'Kande kuupäev', en: 'Posting date' }, hints: { importance: 'primary' } },
    money('net', 'Neto', 'Net'),
    money('tax', 'Käibemaks', 'VAT'),
    money('total', 'Kokku', 'Total', { importance: 'primary', explain: { kind: 'document', numberField: 'no' } }),
  ],
};

/** The toy providers the mock's worlds have installed, by slot (price-rules PR10, reservation-due-date-numbering-rules RDN10, RDN50). */
const TOY_RULE_PROVIDERS: Record<string, unknown> = {
  'sales.price': TOY_LIST_PRICE,
  'manufacturing.reserve-material': { name: 'toy.priority', module: 'toy', labels: { en: 'Toy priority', et: 'Toy priority' } },
  'finance.due-date': { name: 'toy.month-end', module: 'toy', labels: { en: 'Toy month end', et: 'Toy month end' } },
};

/** The record types and lists the server generates (contracts/ui-metadata.json) that the mock serves as they are. */
const GENERATED = uiMetadata as unknown as { queries?: { name: string }[]; records?: { entity: string }[] };
const GENERATED_RULES = uiMetadata as unknown as { rules?: { slot: string; providers?: unknown[] }[] };
/** The setup lists and records (spec ui-polish U40-U46), as the server generates them. */
export const SETUP_LISTS = [
  'customer-posting-group.list',
  'vendor-posting-group.list',
  'product-posting-group.list',
  'general-posting-setup.list',
  'tax-category.list',
  'accounting-period.list',
  'number-series.list',
];
const PRODUCTION_QUERIES = [
  'production.order-list',
  'production.posting-list',
  'production.wip',
  'production.wip-reconciliation',
  'production.absorption',
  'production.fixed-overhead-actual',
  'production.unit-costs',
  'stock.reservations',
  'item.costing-method-change-effect',
];
const PRODUCTION_RECORDS = ['production-order', 'production-posting', 'item'];
/** Planning (spec planning MRP87): the plan reads, the set list and record, the setup lists. */
const PLANNING_QUERIES = ['planning.requirements', 'planning.proposals', 'planning.proposal-set-list', 'planning.item-parameter-list', 'planning.sourcing-list', 'planning.cut-pattern-list'];
const SETUP_RECORDS = ['customer-posting-group', 'vendor-posting-group', 'product-posting-group', 'general-posting-setup', 'tax-category', 'accounting-period', 'number-series'];
// The purchase invoices and the open items (spec filter-pickers section 6) with their reference filters (`filterLookups`).
const GENERATED_QUERIES = [
  'account.list',
  'account.journal-line-list',
  'currency.list',
  'schedule.list',
  'schedule.run-list',
  'purchase.invoice-list',
  'open-item.list',
  // General and recurring journals (specs general-journal-ui, recurring-journal-ui RJ80).
  'journal.list',
  'journal.recurring-list',
  ...SETUP_LISTS,
  // Production (spec production-web PW126): the five Manufacturing lists, the record's related lists and the effect of a
  // costing method change (the item form's query preview).
  ...PRODUCTION_QUERIES,
  ...PLANNING_QUERIES,
  // Sales orders (spec price-rules PR56): the list the record's number is found from.
  'sales.order-list',
];
// purchase-invoice and open-item: their lists' rows are records (role grid, LU56); the mock serves the lists, not the records.
const GENERATED_RECORDS = ['account', 'currency', 'schedule', 'purchase-invoice', 'open-item', 'general-journal', 'recurring-journal', ...SETUP_RECORDS, ...PRODUCTION_RECORDS, 'planning-proposal-set', 'sales-order'];

/** The navigation sections the server's views name (spec reports-and-navigation-ui, Sections and their entries). */
const SALES = { id: 'sales', title: { en: 'Sales', et: 'Müük' }, order: 10 };
const FINANCE = { id: 'finance', title: { en: 'Finance', et: 'Finants' }, order: 30 };
const PURCHASES = { id: 'purchases', title: { en: 'Purchases', et: 'Ost' }, order: 20 };
const SETUP = { id: 'setup', title: { en: 'Setup', et: 'Seadistus' }, order: 90 };

/** The navigation section of the setup lists, shown to setup admins only (spec ui-polish U48). */
const SETUP_SECTION = { section: SETUP, scope: 'setup.admin' } as const;

/** A setup list view as the server registers it (Finance SetupReads.Views). */
function setupList(id: string, en: string, et: string, navOrder: number, columns: string[]): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { et, en }, query: id, ...SETUP_SECTION, navOrder, columns: columns.map((field) => ({ field })) };
}

/** GET /contracts: the server's metadata, plus what the mock adds until the server serves it. */
export const CONTRACTS_BODY = {
  ...SERVER_METADATA,
  // The server now has period.reopen too (ADR 0008 item 12); the mock keeps its own month-based stand-in.
  commands: [...SERVER_METADATA.commands.filter((c) => c.name !== periodReopen.name), ...NOT_GENERATED, periodReopen],
  // Currencies and schedules (Slice 2 currencies spec X60-X64) are passed through from the generated metadata.
  queries: [customerList, invoiceList, creditMemoList, ...(GENERATED.queries ?? []).filter((q) => GENERATED_QUERIES.includes(q.name))],
  records: [customerRecord, invoiceRecord, creditMemoRecord, ...(GENERATED.records ?? []).filter((r) => GENERATED_RECORDS.includes(r.entity))],
  // PR10's world (spec price-rules PR55, PR56): the toy provider toy.list-price is installed under sales.price. RDN10's and
  // RDN50's (spec reservation-due-date-numbering-rules RDN16, RDN58, #626): toy.priority under manufacturing.reserve-material
  // and toy.month-end under finance.due-date.
  rules: (GENERATED_RULES.rules ?? []).map((rule) => {
    const toy = TOY_RULE_PROVIDERS[rule.slot];
    return toy ? { ...rule, providers: [...(rule.providers ?? []), toy] } : rule;
  }),
};

export const VIEWS: ViewDefinition[] = [
  {
    id: 'customer.create',
    version: 1,
    kind: 'form',
    title: { et: 'Loo klient', en: 'Create customer' },
    command: 'customer.create',
    // As the server's view (spec vat-from-item T30): the contract requires the treatment, the form starts at domestic.
    defaults: { vatTreatment: 'domestic' },
  },
  {
    id: 'customer.update',
    version: 1,
    kind: 'form',
    title: { et: 'Muuda klienti', en: 'Change customer' },
    command: 'customer.update',
  },
  {
    id: 'sales.invoice',
    version: 1,
    kind: 'form',
    title: { et: 'Uus müügiarve', en: 'New sales invoice' },
    command: 'sales.post-invoice',
    preview: 'journal-lines',
    // Opens with today's posting date (#238, F18), like the shipped view.
    defaults: { postingDate: '$today' },
    // Lookups come from the generated `reference` (ADR 0009 item 9) and money from [Money] (#199): no field hints.
    totals: [
      { label: { et: 'Neto', en: 'Net' }, event: 'sales.invoice-posted', field: 'net' },
      { label: { et: 'Käibemaks', en: 'VAT' }, event: 'sales.invoice-posted', field: 'tax' },
      { label: { et: 'Kokku', en: 'Total' }, event: 'sales.invoice-posted', field: 'total' },
    ],
    sections: [
      {
        id: 'header',
        columns: 3,
        fields: [
          { field: 'customerId' },
          { field: 'postingDate' },
          { field: 'currency' },
          { field: 'documentDate' },
          { field: 'dueDate' },
          { field: 'supplyDate' },
          { field: 'reference' },
        ],
      },
      { id: 'lines', title: { et: 'Arve read', en: 'Invoice lines' }, columns: 1, fields: [{ field: 'lines' }] },
    ],
  },
  {
    id: 'sales.credit-memo',
    version: 1,
    kind: 'form',
    title: { et: 'Kreeditarve', en: 'Credit memo' },
    command: 'sales.post-credit-memo',
    preview: 'journal-lines',
    totals: [
      { label: { et: 'Neto', en: 'Net' }, event: 'sales.credit-memo-posted', field: 'net' },
      { label: { et: 'Käibemaks', en: 'VAT' }, event: 'sales.credit-memo-posted', field: 'tax' },
      { label: { et: 'Kokku', en: 'Total' }, event: 'sales.credit-memo-posted', field: 'total' },
    ],
    sections: [{ id: 'header', columns: 3, fields: [{ field: 'invoiceNo' }, { field: 'postingDate' }, { field: 'documentDate' }, { field: 'reason', wide: true }] }],
  },
  // The chart of accounts the server registers (AccountReads.AccountListView); finance registers first, so it leads.
  {
    id: 'account.list',
    version: 1,
    kind: 'grid',
    title: { et: 'Kontoplaan', en: 'Chart of accounts' },
    query: 'account.list',
    section: FINANCE,
    navOrder: 10,
    columns: [{ field: 'no' }, { field: 'name' }, { field: 'category' }, { field: 'blocked' }, { field: 'directPosting' }, { field: 'balance' }],
  },
  {
    id: 'customer.list',
    version: 1,
    kind: 'grid',
    title: { et: 'Kliendid', en: 'Customers' },
    query: 'customer.list',
    section: SALES,
    navOrder: 10,
    columns: [{ field: 'name' }, { field: 'registrationNumber' }, { field: 'vatNumber' }, { field: 'paymentTermsDays' }, { field: 'balance' }],
  },
  {
    id: 'sales.invoice-list',
    version: 2,
    kind: 'grid',
    title: { et: 'Müügiarved', en: 'Sales invoices' },
    query: 'sales.invoice-list',
    section: SALES,
    navOrder: 30,
    // #221: the list offers the designed form that creates its rows (New sales invoice).
    create: { view: 'sales.invoice' },
    // Spec issued-numbers-and-annex-warnings IN18: the issued number follows the number, as the server's view.
    columns: [
      { field: 'number' },
      { field: 'issuedNo' },
      { field: 'customerName' },
      { field: 'postingDate' },
      { field: 'dueDate' },
      { field: 'total' },
      { field: 'status' },
    ],
    // Spec list-usability LU62: the status and posting date filters, as the server's view.
    filters: [{ field: 'status' }, { field: 'postingDate' }],
  },
  // Spec ui-polish U10: the posted credit memos, after the invoices.
  {
    id: 'sales.credit-memo-list',
    version: 2,
    kind: 'grid',
    title: { et: 'Müügi kreeditarved', en: 'Sales credit memos' },
    query: 'sales.credit-memo-list',
    section: SALES,
    navOrder: 40,
    columns: [{ field: 'number' }, { field: 'issuedNo' }, { field: 'invoiceNo' }, { field: 'customerName' }, { field: 'postingDate' }, { field: 'total' }],
    filters: [{ field: 'postingDate' }],
  },
  // The purchase invoices and the open items as the server registers them (PurchaseViews.InvoiceList,
  // PaymentViews.OpenItemList), with the filter bars of spec filter-pickers section 4.
  {
    id: 'purchase.invoice-list',
    version: 1,
    kind: 'grid',
    title: { et: 'Ostuarved', en: 'Purchase invoices' },
    query: 'purchase.invoice-list',
    section: PURCHASES,
    navOrder: 20,
    columns: [{ field: 'number' }, { field: 'vendorName' }, { field: 'vendorInvoiceNo' }, { field: 'postingDate' }, { field: 'dueDate' }, { field: 'total' }, { field: 'status' }],
    filters: [{ field: 'vendorId' }, { field: 'status' }, { field: 'postingDate' }],
  },
  {
    id: 'open-item.list',
    version: 1,
    kind: 'grid',
    title: { et: 'Avatud kanded', en: 'Open items' },
    query: 'open-item.list',
    section: FINANCE,
    navOrder: 30,
    columns: [
      { field: 'number' },
      { field: 'kind' },
      { field: 'partyName' },
      { field: 'postingDate' },
      { field: 'dueDate' },
      { field: 'currency' },
      { field: 'amount' },
      { field: 'remaining' },
      { field: 'paymentReference' },
      { field: 'status' },
    ],
    filters: ['kind', 'partyKind', 'partyId', 'currency', 'status', 'postingDate', 'dueDate'].map((field) => ({ field })),
  },
  // The two list views the server registers (CurrencyReads.CurrencyListView, SchedulerModule.ScheduleListView).
  {
    id: 'currency.list',
    version: 1,
    kind: 'grid',
    title: { et: 'Valuutad', en: 'Currencies' },
    query: 'currency.list',
    // Spec reports-and-navigation-ui RN60: in Finance for everyone.
    section: FINANCE,
    navOrder: 50,
    columns: [{ field: 'code' }, { field: 'name' }, { field: 'decimals' }, { field: 'rate' }, { field: 'rateDate' }, { field: 'source' }],
  },
  {
    id: 'schedule.list',
    version: 1,
    kind: 'grid',
    title: { et: 'Ajakavad', en: 'Schedules' },
    query: 'schedule.list',
    ...SETUP_SECTION,
    navOrder: 100,
    columns: [
      { field: 'name' },
      { field: 'commands' },
      { field: 'cron' },
      { field: 'timeZone' },
      { field: 'enabled' },
      { field: 'runAs' },
      { field: 'lastRunAt' },
      { field: 'lastOutcome' },
    ],
  },
  setupList('customer-posting-group.list', 'Customer posting groups', 'Kliendi konteerimisgrupid', 10, ['code', 'description', 'receivablesAccount', 'receivablesAccountName']),
  setupList('vendor-posting-group.list', 'Vendor posting groups', 'Hankija konteerimisgrupid', 20, ['code', 'description', 'payablesAccount', 'payablesAccountName']),
  setupList('product-posting-group.list', 'Product posting groups', 'Toote konteerimisgrupid', 30, ['code', 'description']),
  setupList('general-posting-setup.list', 'General posting setup', 'Üldine konteerimisseadistus', 40, [
    'businessGroup',
    'productGroup',
    'salesAccount',
    'salesAccountName',
    'purchaseAccount',
    'purchaseAccountName',
  ]),
  setupList('tax-category.list', 'Tax categories', 'Maksukategooriad', 50, ['code', 'name', 'treatment', 'currentRate', 'currentRateValidFrom', 'payableAccount', 'deductibleAccount']),
  setupList('accounting-period.list', 'Accounting periods', 'Aruandeperioodid', 60, ['start', 'end', 'status', 'allowedCommands']),
  // The list offers Define number series, the generated form of number-series.define (SetupReads.cs; numbering-rules
  // decision 26, RDN105).
  // RDN106 (#626): the column family after code, as the server's view.
  { ...setupList('number-series.list', 'Number series', 'Numbriseeriad', 70, ['code', 'family', 'prefix', 'width', 'lastNumber', 'nextNumber']), create: { view: 'number-series.define' } },
  { id: 'number-series.define', version: 1, kind: 'form', title: { et: 'Määra numbriseeria', en: 'Define number series' }, command: 'number-series.define' },
];

// The ledger module's views (LedgerViews.cs: general-journal-ui GJU30, GJU60; recurring-journal-ui RJ40, RJ70).
const JOURNAL_LINES_SECTION: ViewSection = { id: 'lines', title: { en: 'Journal lines', et: 'Kanderead' }, columns: 1, fields: [{ field: 'lines' }] };
const TEMPLATE_HEADER: ViewSection = { id: 'header', columns: 3, fields: [{ field: 'code' }, { field: 'description', wide: true }, { field: 'reverseNextDay' }] };
VIEWS.push(
  {
    id: 'journal.general',
    version: 1,
    kind: 'form',
    title: { en: 'New general journal', et: 'Uus pearaamatu kanne' },
    command: 'journal.post',
    preview: 'journal-lines',
    defaults: { postingDate: '$today' },
    keywords: { en: ['general journal', 'manual entry'], et: ['žurnaal', 'pearaamatu kanne', 'käsitsi kanne'] },
    fieldHints: { 'lines[].amount': { debitCredit: true } },
    sections: [
      { id: 'header', columns: 3, fields: [{ field: 'postingDate' }, { field: 'reverseOn' }, { field: 'description', wide: true }] },
      JOURNAL_LINES_SECTION,
    ],
  },
  {
    id: 'journal.list',
    version: 1,
    kind: 'grid',
    title: { en: 'General journals', et: 'Pearaamatu kanded' },
    query: 'journal.list',
    section: FINANCE,
    navOrder: 20,
    create: { view: 'journal.general' },
    keywords: { en: ['general journal', 'manual journal'], et: ['žurnaal', 'pearaamat'] },
    columns: [
      { field: 'number' },
      { field: 'postingDate' },
      { field: 'description' },
      { field: 'total' },
      { field: 'status' },
      { field: 'reverseOn' },
      { field: 'reversedOn' },
    ],
    filters: [{ field: 'status' }, { field: 'postingDate' }],
  },
  {
    id: 'journal.recurring',
    version: 1,
    kind: 'form',
    title: { en: 'New recurring journal', et: 'Uus korduv kanne' },
    command: 'journal.create-recurring',
    keywords: { en: ['recurring journal', 'standard journal'], et: ['korduv kanne', 'püsikanne'] },
    fieldHints: { 'lines[].amount': { debitCredit: true } },
    sections: [TEMPLATE_HEADER, JOURNAL_LINES_SECTION],
  },
  {
    id: 'journal.update-recurring',
    version: 1,
    kind: 'form',
    title: { en: 'Change recurring journal', et: 'Muuda korduvat kannet' },
    command: 'journal.update-recurring',
    fieldHints: { 'lines[].amount': { debitCredit: true } },
    sections: [TEMPLATE_HEADER, JOURNAL_LINES_SECTION],
  },
  {
    id: 'journal.post-recurring',
    version: 1,
    kind: 'form',
    title: { en: 'Post recurring journal', et: 'Kirjenda korduv kanne' },
    command: 'journal.post-recurring',
    preview: 'journal-lines',
    defaults: { postingDate: '$today' },
    sections: [{ id: 'header', columns: 2, fields: [{ field: 'code' }, { field: 'postingDate' }] }],
  },
  {
    id: 'journal.recurring-list',
    version: 1,
    kind: 'grid',
    title: { en: 'Recurring journals', et: 'Korduvad kanded' },
    query: 'journal.recurring-list',
    section: FINANCE,
    navOrder: 25,
    create: { view: 'journal.recurring' },
    keywords: { en: ['recurring journal', 'standard journal'], et: ['korduv kanne', 'püsikanne'] },
    columns: [{ field: 'code' }, { field: 'description' }, { field: 'total' }, { field: 'reverseNextDay' }],
  },
);

VIEWS.push({
  // The reporting module's page view (ReportingModule.ReportsView, spec reports-and-navigation-ui RN62).
  id: 'reporting.reports',
  version: 1,
  kind: 'page',
  title: { et: 'Aruanded', en: 'Reports' },
  page: 'reports',
  section: FINANCE,
  navOrder: 40,
  scope: 'reporting.read',
  keywords: { en: ['report', 'trial balance', 'balance sheet', 'income statement', 'aged'], et: ['aruanne', 'proovibilanss', 'bilanss', 'kasumiaruanne', 'võlgnevused'] },
});

VIEWS.push({
  // The tax returns module's page view (TaxReturnsModule.VatReturnsView, spec vat-returns-web VR40).
  id: 'tax-returns.vat-returns',
  version: 1,
  kind: 'page',
  title: { et: 'Käibemaksudeklaratsioonid', en: 'VAT returns' },
  page: 'vat-returns',
  section: FINANCE,
  navOrder: 45,
  scope: 'reporting.read',
  keywords: { en: ['vat', 'vat return', 'kmd', 'vd', 'eu sales list'], et: ['käibemaks', 'käibedeklaratsioon', 'kmd', 'vd', 'ühendusesisene käive'] },
});

VIEWS.push({
  // The reporting module's annual report page view (spec annual-report AR60).
  id: 'reporting.annual-report',
  version: 1,
  kind: 'page',
  title: { et: 'Majandusaasta aruanne', en: 'Annual report' },
  page: 'annual-report',
  section: FINANCE,
  navOrder: 47,
  scope: 'reporting.read',
  keywords: { en: ['annual report', 'annual accounts', 'xbrl'], et: ['majandusaasta aruanne', 'aastaaruanne', 'xbrl'] },
});

VIEWS.push({
  // The system module's page view (SystemModule.ViewId, spec system-modules §5): every member sees it, so no scope.
  id: 'system.modules',
  version: 1,
  kind: 'page',
  title: { et: 'Süsteem ja moodulid', en: 'System and modules' },
  page: 'system-modules',
  section: SETUP,
  navOrder: 120,
});

// The production views (spec production-web): the Manufacturing section's five lists and the production forms.
VIEWS.push(...PRODUCTION_VIEWS);
// Planning (spec planning MRP87): Material requirements, Planned orders, Planning proposals and the setup lists.
VIEWS.push(...PLANNING_VIEWS);
// The sales order form as Orders registers it (OrderOperationsReads.Form): the order date starts at today.
VIEWS.push({ id: 'sales.create-order', version: 1, kind: 'form', title: { en: 'New sales order', et: 'Uus müügitellimus' }, command: 'sales.create-order', defaults: { orderDate: '$today' } });

export const COMPANIES: Company[] = [
  { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' },
  { id: 'naidis', name: 'Näidis Teenused OÜ', registrationNumber: '87654321', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' },
];

export interface MockCustomer {
  id: string;
  companyId: string;
  name: string;
  registrationNumber?: string;
  vatNumber?: string;
  address?: string;
  paymentTermsDays: number;
  postingGroup: string;
}

export function seedCustomers(): MockCustomer[] {
  return [
    { id: 'cust-1', companyId: 'demo', name: 'Põhja Puit OÜ', registrationNumber: '10293847', vatNumber: 'EE100293847', paymentTermsDays: 14, postingGroup: 'DOMESTIC' },
    { id: 'cust-2', companyId: 'demo', name: 'Aknad ja Uksed AS', registrationNumber: '11223344', vatNumber: 'EE101122334', paymentTermsDays: 21, postingGroup: 'DOMESTIC' },
    { id: 'cust-3', companyId: 'demo', name: 'Nordic Export Ltd', registrationNumber: 'GB998877', paymentTermsDays: 30, postingGroup: 'FOREIGN' },
    { id: 'cust-4', companyId: 'naidis', name: 'Lõuna Ehitus OÜ', registrationNumber: '12121212', paymentTermsDays: 14, postingGroup: 'DOMESTIC' },
  ];
}

export interface MockVendor {
  id: string;
  companyId: string;
  name: string;
  number: string;
  registrationNumber: string;
}

/** The vendors of spec filter-pickers section 6. */
export function seedVendors(): MockVendor[] {
  return [
    { id: 'vend-1', companyId: 'demo', name: 'Tarnija AS', number: 'V-0001', registrationNumber: '10000011' },
    { id: 'vend-2', companyId: 'demo', name: 'Kontoritarbed OÜ', number: 'V-0002', registrationNumber: '10000012' },
  ];
}

export interface MockPurchaseInvoice {
  id: string;
  companyId: string;
  no: string;
  vendorId: string;
  vendorInvoiceNo: string;
  postingDate: string;
  dueDate: string;
  currency: string;
  total: string;
  status: 'posted' | 'credited';
}

/** The purchase invoices of spec filter-pickers section 6: PI-1 and PI-3 of Tarnija AS, PI-2 of Kontoritarbed OÜ. */
export function seedPurchaseInvoices(): MockPurchaseInvoice[] {
  return [
    { id: 'PI-1', companyId: 'demo', no: 'PI-1', vendorId: 'vend-1', vendorInvoiceNo: 'T-101', postingDate: '2026-11-04', dueDate: '2026-11-18', currency: 'EUR', total: '62.00', status: 'posted' },
    { id: 'PI-2', companyId: 'demo', no: 'PI-2', vendorId: 'vend-2', vendorInvoiceNo: 'K-202', postingDate: '2026-11-06', dueDate: '2026-11-20', currency: 'EUR', total: '124.00', status: 'posted' },
    { id: 'PI-3', companyId: 'demo', no: 'PI-3', vendorId: 'vend-1', vendorInvoiceNo: 'T-103', postingDate: '2026-11-08', dueDate: '2026-11-22', currency: 'EUR', total: '31.00', status: 'posted' },
  ];
}

export function seedQueue(): Record<string, QueueItem[]> {
  return {
    demo: [
      {
        id: 'q-1',
        title: 'Proposal: create customer Saare Kala OÜ from the signed contract',
        command: 'customer.create',
        actor: { kind: 'agent', name: 'Intake' },
        createdAt: '2026-11-05T08:12:00Z',
        status: 'waiting',
      },
      {
        id: 'q-2',
        title: 'Check payment terms of Aknad ja Uksed AS (changed to 21 days)',
        actor: { kind: 'person', name: 'Mari Tamm' },
        createdAt: '2026-11-04T14:40:00Z',
        status: 'waiting',
      },
    ],
    naidis: [],
  };
}

/** Seeded development users (I1). The mock token is "dev:<email>". */
export { DEV_USERS } from '../src/auth/devUsers.ts';

/**
 * The command patterns of the dev users' seeded roles, as the server seeds them (IdentityStartup.SeededPermissionSets):
 * admin@dev is Admin (Everything), accountant@dev is Accountant (Bookkeeping). `*` is every command, `x.*` a module.
 */
export const SEEDED_ROLE_PATTERNS: Readonly<Record<string, readonly string[]>> = {
  'admin@dev': ['*'],
  'accountant@dev': [
    'customer.*', 'sales.*', 'vendor.*', 'purchase.*', 'contact.*', 'crm.*', 'payment.*', 'settlement.*',
    'resource.create', 'resource.update', 'resource.set-price',
    'project.create', 'project.update', 'project.complete-milestone',
    'project.invoice-time-and-expenses', 'project.invoice-billing-plan', 'project.post-wip',
    'project-entry.record-time', 'project-entry.record-expense', 'project-entry.approve', 'project-entry.reject', 'project-entry.reverse',
    'cost.adjust',
  ],
};

/**
 * GET /me/commands of the mock (spec ui-permissions U71): the catalogue commands a scope covers, the user's token
 * carries that scope, and a pattern of the user's seeded role allows them, in ordinal order. A command no scope covers
 * is never listed (the platform runs it).
 */
export function permittedCommands(user: { email: string; scopes: readonly string[] }): string[] {
  const patterns = SEEDED_ROLE_PATTERNS[user.email] ?? [];
  const allows = (name: string) =>
    patterns.some((p) => p === '*' || p === name || (p.endsWith('.*') && name.startsWith(p.slice(0, -1))));
  return (CONTRACTS_BODY.commands as { name: string; scopes?: string[] }[])
    .filter((c) => {
      const scopes = c.scopes ?? [];
      return scopes.length > 0 && scopes.every((scope) => user.scopes.includes(scope)) && allows(c.name);
    })
    .map((c) => c.name)
    .sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

/** A seeded exchange rate: base currency (EUR) per unit, as the server stores it. */
export interface MockRate {
  validFrom: string;
  rate: string;
  source: string | null;
}

export interface MockCurrency {
  companyId: string;
  code: string;
  name: string;
  decimals: number;
  /** Oldest first, as the server's rate table. */
  rates: MockRate[];
}

/** USD and GBP of the demo company with the ECB rates of 5 and 6 Nov 2026 (1 / 1.1590, 1 / 1.1600; 1 / 0.8750, 1 / 0.8760). */
export function seedCurrencies(): MockCurrency[] {
  return [
    {
      companyId: 'demo',
      code: 'GBP',
      name: 'Pound sterling',
      decimals: 2,
      rates: [
        { validFrom: '2026-11-05', rate: '1.1428571429', source: 'ECB' },
        { validFrom: '2026-11-06', rate: '1.1415525114', source: 'ECB' },
      ],
    },
    {
      companyId: 'demo',
      code: 'USD',
      name: 'US dollar',
      decimals: 2,
      rates: [
        { validFrom: '2026-11-05', rate: '0.8628127696', source: 'ECB' },
        { validFrom: '2026-11-06', rate: '0.8620689655', source: 'ECB' },
      ],
    },
  ];
}

export interface MockScheduleRun {
  occurrence: string;
  outcome: 'succeeded' | 'refused' | 'missed';
  errors: string | null;
}

export interface MockSchedule {
  companyId: string;
  code: string;
  name: string;
  steps: { command: string; arguments: string }[];
  cron: string;
  timeZone: string;
  enabled: boolean;
  runAs: string;
  /** Oldest first. */
  runs: MockScheduleRun[];
}

/** The EU pack's ECB import schedule of the demo company, run on 5 and 6 Nov 2026 at 17:00 Berlin (16:00Z). */
export function seedSchedules(): MockSchedule[] {
  return [
    {
      companyId: 'demo',
      code: 'ecb-rates',
      name: 'ECB exchange rates',
      steps: [{ command: 'currency.import-rates', arguments: '{"source":"ECB"}' }],
      cron: '0 17 * * 1-5',
      timeZone: 'Europe/Berlin',
      enabled: true,
      runAs: 'admin@dev',
      runs: [
        { occurrence: '2026-11-05T16:00:00+00:00', outcome: 'succeeded', errors: null },
        { occurrence: '2026-11-06T16:00:00+00:00', outcome: 'succeeded', errors: null },
      ],
    },
  ];
}

/** A G/L account of the chart (spec chart-of-accounts). */
export interface MockAccount {
  companyId: string;
  no: string;
  name: string;
  category: 'asset' | 'liability' | 'equity' | 'income' | 'expense';
  directPosting: boolean;
  blocked: boolean;
}

/** Part of the Estonian pack's chart, for every company: 1200 and 2100 are control accounts (no direct posting). */
export function seedAccounts(): MockAccount[] {
  const chart: Omit<MockAccount, 'companyId'>[] = [
    { no: '1000', name: 'Raha', category: 'asset', directPosting: true, blocked: false },
    { no: '1020', name: 'Arvelduskontod', category: 'asset', directPosting: true, blocked: false },
    { no: '1200', name: 'Nõuded ostjate vastu', category: 'asset', directPosting: false, blocked: false },
    { no: '1210', name: 'Ebatõenäoliselt laekuvad nõuded', category: 'asset', directPosting: true, blocked: false },
    // The inventory and production accounts of the production pages (spec production-web PW126, PW134).
    { no: '1500', name: 'Tooraine ja materjal', category: 'asset', directPosting: false, blocked: false },
    { no: '1520', name: 'Lõpetamata toodang', category: 'asset', directPosting: false, blocked: false },
    { no: '1530', name: 'Valmistoodang', category: 'asset', directPosting: false, blocked: false },
    { no: '2000', name: 'Lühiajalised laenud', category: 'liability', directPosting: true, blocked: false },
    { no: '2100', name: 'Võlad tarnijatele', category: 'liability', directPosting: false, blocked: false },
    { no: '2410', name: 'Käibemaks', category: 'liability', directPosting: true, blocked: false },
    { no: '2900', name: 'Ümberhindluse reserv', category: 'equity', directPosting: true, blocked: false },
    { no: '3000', name: 'Müügitulu', category: 'income', directPosting: true, blocked: false },
    { no: '4100', name: 'Kaubad ja teenused', category: 'expense', directPosting: true, blocked: false },
    { no: '4400', name: 'Kapitaliseeritud tootmiskulud', category: 'expense', directPosting: true, blocked: false },
  ];
  return COMPANIES.flatMap((c) => chart.map((a) => ({ ...a, companyId: c.id })));
}

/** The first open period in the mock: everything before it is closed (K8). */
export const FIRST_OPEN_DATE = '2026-11-01';
