// Record-engine and explain fixtures (#118, #119, #120), built from the spec
// (docs/specs/slice-1.md U3-U6, E1, E2, V4 and the issue spec), not copied from the mock server.
// Amounts are the Slice 1 invoice: 3 x 100.00 at VAT 24% = 300.00 + 72.00 = 372.00.
// Shapes follow the real customer and sales contracts (#207): stream categories `sales.customer`,
// `sales.invoice` and `sales.credit-memo`; an invoice's id is its number (SI-1); document numbers are
// in `no` and VAT in `tax`; invoice lines carry `productGroup` and `taxCategory`; the credit memo takes
// `invoiceNo`; and the VAT line's facts are the ones the server's TaxLineExplainer states.
import type {
  CommandMeta,
  ExplainedEntry,
  ExplainedLine,
  ExplainFact,
  Explanation,
  QueryMeta,
  RecordData,
  RecordHistory,
  RecordMeta,
} from '../contracts/types';
import { commandIdField } from './fixtures';

export const customerMeta: RecordMeta = {
  entity: 'customer',
  label: { en: 'Customer', et: 'Klient' },
  stream: 'sales.customer',
  titleField: 'name',
  history: true,
  fields: [
    { name: 'name', type: 'text', required: true, label: { en: 'Name', et: 'Nimi' } },
    {
      name: 'registrationNumber',
      type: 'text',
      required: false,
      label: { en: 'Registration number', et: 'Registrikood' },
      hints: { importance: 'primary' },
    },
    { name: 'vatNumber', type: 'text', required: false, label: { en: 'VAT number', et: 'KMKR number' }, hints: { importance: 'primary' } },
    { name: 'address', type: 'text', required: false, label: { en: 'Address', et: 'Aadress' } },
    {
      name: 'paymentTermsDays',
      type: 'integer',
      required: false,
      label: { en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' },
      hints: { importance: 'primary' },
    },
    {
      name: 'postingGroup',
      type: 'reference',
      required: false,
      reference: { entity: 'customer-posting-group' },
      label: { en: 'Posting group', et: 'Konteerimisgrupp' },
    },
    {
      name: 'balance',
      type: 'money',
      required: false,
      label: { en: 'Balance', et: 'Saldo' },
      hints: { importance: 'primary', explain: { kind: 'balance', party: 'customer' } },
    },
    { name: 'internalNote', type: 'text', required: false, label: { en: 'Internal note', et: 'Sisemärkus' }, hints: { hidden: true } },
  ],
  related: [
    {
      id: 'invoices',
      label: { en: 'Sales invoices', et: 'Müügiarved' },
      query: 'sales.invoice-list',
      filter: 'customerId',
      columns: ['no', 'postingDate', 'dueDate', 'total', 'status'],
    },
  ],
  actions: [
    {
      command: 'customer.update',
      label: { en: 'Edit', et: 'Muuda' },
      prefill: {
        customerId: '$self',
        expectedVersion: '$version',
        name: 'name',
        registrationNumber: 'registrationNumber',
        vatNumber: 'vatNumber',
        address: 'address',
        paymentTermsDays: 'paymentTermsDays',
        postingGroup: 'postingGroup',
      },
    },
  ],
};

export const invoiceMeta: RecordMeta = {
  entity: 'sales-invoice',
  label: { en: 'Sales invoice', et: 'Müügiarve' },
  stream: 'sales.invoice',
  titleField: 'no',
  numberField: 'no',
  statusField: 'status',
  history: true,
  journal: true,
  fields: [
    { name: 'no', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'posted', label: { en: 'Posted', et: 'Kinnitatud' } },
        { value: 'credited', label: { en: 'Credited', et: 'Krediteeritud' } },
      ],
    },
    {
      name: 'customerId',
      type: 'reference',
      required: true,
      reference: { entity: 'customer' },
      label: { en: 'Customer', et: 'Klient' },
      hints: { importance: 'primary' },
    },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' }, hints: { importance: 'primary' } },
    { name: 'dueDate', type: 'date', required: true, label: { en: 'Due date', et: 'Maksetähtaeg' }, hints: { importance: 'primary' } },
    { name: 'currency', type: 'text', required: true, label: { en: 'Currency', et: 'Valuuta' } },
    { name: 'reference', type: 'text', required: false, label: { en: 'Reference', et: 'Viide' } },
    {
      name: 'lines',
      type: 'lines',
      required: true,
      label: { en: 'Lines', et: 'Read' },
      fields: [
        { name: 'description', type: 'text', required: true, label: { en: 'Description', et: 'Kirjeldus' } },
        { name: 'quantity', type: 'decimal', required: true, scale: 6, label: { en: 'Quantity', et: 'Kogus' } },
        { name: 'unitPrice', type: 'money', required: true, currencyField: 'currency', label: { en: 'Unit price', et: 'Ühikuhind' } },
        { name: 'productGroup', type: 'text', required: true, label: { en: 'Product posting group', et: 'Toote konteerimisgrupp' } },
        { name: 'taxCategory', type: 'text', required: true, label: { en: 'Tax category', et: 'Maksukategooria' } },
        { name: 'amount', type: 'money', required: true, currencyField: 'currency', label: { en: 'Amount', et: 'Summa' } },
      ],
    },
    { name: 'net', type: 'money', required: true, currencyField: 'currency', label: { en: 'Net', et: 'Netosumma' } },
    { name: 'tax', type: 'money', required: true, currencyField: 'currency', label: { en: 'VAT', et: 'KM' } },
    {
      name: 'total',
      type: 'money',
      required: true,
      currencyField: 'currency',
      label: { en: 'Total', et: 'Kokku' },
      hints: { importance: 'primary', explain: { kind: 'document', numberField: 'no' } },
    },
  ],
  related: [
    {
      id: 'creditMemos',
      label: { en: 'Credit memos', et: 'Kreeditarved' },
      query: 'sales.credit-memo-list',
      filter: 'invoiceId',
      columns: ['no', 'postingDate', 'total'],
    },
  ],
  actions: [
    {
      command: 'sales.post-credit-memo',
      label: { en: 'Credit', et: 'Krediteeri' },
      prefill: { invoiceNo: 'no', postingDate: '$today' },
      when: { field: 'status', equals: 'posted' },
    },
  ],
};

export const creditMemoMeta: RecordMeta = {
  entity: 'sales-credit-memo',
  label: { en: 'Credit memo', et: 'Kreeditarve' },
  stream: 'sales.credit-memo',
  titleField: 'no',
  numberField: 'no',
  history: true,
  journal: true,
  fields: [
    { name: 'no', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
    {
      name: 'invoiceNo',
      type: 'reference',
      required: true,
      reference: { entity: 'sales-invoice' },
      label: { en: 'Invoice', et: 'Arve' },
      hints: { importance: 'primary' },
    },
    { name: 'customerId', type: 'reference', required: true, reference: { entity: 'customer' }, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    {
      name: 'total',
      type: 'money',
      required: true,
      label: { en: 'Total', et: 'Kokku' },
      hints: { importance: 'primary', explain: { kind: 'document', numberField: 'no' } },
    },
  ],
};

export const allRecords: RecordMeta[] = [customerMeta, invoiceMeta, creditMemoMeta];

/**
 * customer.update as the Edit view shows it: the real contract (labels from the generated metadata,
 * `expectedVersion` for optimistic concurrency) with the view's `fieldHints.postingGroup.lookup`
 * applied, so the posting group is a reference to `customer-posting-group`.
 */
export const customerUpdate: CommandMeta = {
  name: 'customer.update',
  module: 'customer',
  label: { en: 'Change customer', et: 'Muuda klienti' },
  simulate: false,
  fields: [
    commandIdField,
    { name: 'customerId', type: 'reference', required: true, reference: { entity: 'customer' }, label: { en: 'Customer', et: 'Klient' } },
    { name: 'name', type: 'text', required: false, label: { en: 'Name', et: 'Nimi' } },
    {
      name: 'postingGroup',
      type: 'reference',
      required: false,
      reference: { entity: 'customer-posting-group' },
      label: { en: 'Posting group', et: 'Konteerimisgrupp' },
    },
    { name: 'paymentTermsDays', type: 'integer', required: false, label: { en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' } },
    { name: 'registrationNumber', type: 'text', required: false, label: { en: 'Registration number', et: 'Registrikood' } },
    { name: 'vatNumber', type: 'text', required: false, label: { en: 'VAT number', et: 'KMKR number' } },
    { name: 'address', type: 'text', required: false, label: { en: 'Address', et: 'Aadress' } },
    { name: 'expectedVersion', type: 'integer', required: false, label: { en: 'Expected version', et: 'Oodatav versioon' } },
  ],
};

/** sales.post-credit-memo as the generated metadata has it: the invoice is named by its number (text). */
export const salesPostCreditMemo: CommandMeta = {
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

export const recordCommands: CommandMeta[] = [customerUpdate, salesPostCreditMemo];

export const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'id', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'no', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
    { name: 'customerId', type: 'text', required: true, label: { en: 'Customer id', et: 'Kliendi id' }, hints: { hidden: true } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Date', et: 'Kuupäev' } },
    { name: 'dueDate', type: 'date', required: true, label: { en: 'Due date', et: 'Maksetähtaeg' } },
    {
      name: 'total',
      type: 'money',
      required: true,
      label: { en: 'Total', et: 'Kokku' },
      hints: { explain: { kind: 'document', numberField: 'no' } },
    },
    { name: 'status', type: 'text', required: true, label: { en: 'Status', et: 'Olek' } },
  ],
};

export const creditMemoList: QueryMeta = {
  name: 'sales.credit-memo-list',
  label: { en: 'Credit memos', et: 'Kreeditarved' },
  entity: 'sales-credit-memo',
  columns: [
    { name: 'id', type: 'id', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'no', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Date', et: 'Kuupäev' } },
    { name: 'total', type: 'money', required: true, label: { en: 'Total', et: 'Kokku' } },
  ],
};

export const recordQueries: QueryMeta[] = [invoiceList, creditMemoList];

export const customerRecord: RecordData = {
  id: 'cust-1',
  entity: 'customer',
  stream: 'sales.customer/cust-1',
  version: 3,
  values: {
    name: 'Põhja Puit OÜ',
    registrationNumber: '12345678',
    vatNumber: 'EE100000001',
    address: 'Puidu 1, Tallinn',
    paymentTermsDays: '14',
    postingGroup: 'DOMESTIC',
    balance: '372.00',
    internalNote: 'do not show',
  },
};

export const invoiceRecord: RecordData = {
  id: 'SI-1',
  entity: 'sales-invoice',
  stream: 'sales.invoice/SI-1',
  version: 1,
  values: {
    no: 'SI-1',
    status: 'posted',
    customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
    postingDate: '2026-11-05',
    dueDate: '2026-11-19',
    currency: 'EUR',
    lines: [{ description: 'Consulting', quantity: '3.000', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: 'STANDARD', amount: '300.00' }],
    net: '300.00',
    tax: '72.00',
    total: '372.00',
  },
};

export const invoiceRow = {
  id: 'SI-1',
  no: 'SI-1',
  customerId: 'cust-1',
  postingDate: '2026-11-05',
  dueDate: '2026-11-19',
  total: '372.00',
  status: 'posted',
};

/** The facts the server's TaxLineExplainer states about the 2410 line of SI-1 (E2). */
export const vatFacts: ExplainFact[] = [
  { code: 'tax.category', label: 'Tax category', value: 'STANDARD', source: 'finance.tax-category/demo:STANDARD' },
  { code: 'tax.treatment', label: 'Tax treatment', value: 'normal', source: null },
  { code: 'tax.rate', label: 'Tax rate (%)', value: '24', source: 'finance.tax-category/demo:STANDARD' },
  { code: 'tax.valid-from', label: 'Rate valid from', value: '2025-07-01', source: 'finance.tax-category/demo:STANDARD' },
  { code: 'tax.date', label: 'Tax date', value: '2026-11-05', source: null },
  { code: 'tax.base', label: 'Tax base', value: '300.00', source: 'sales.invoice/SI-1' },
];

export const receivableLine: ExplainedLine = {
  index: 0,
  account: '1200',
  amount: '372.00',
  debit: '372.00',
  credit: '0',
  currency: 'EUR',
  description: null,
  party: { kind: 'customer', id: 'cust-1' },
  facts: [],
};

export const revenueLine: ExplainedLine = {
  index: 1,
  account: '3000',
  amount: '-300.00',
  debit: '0',
  credit: '300.00',
  currency: 'EUR',
  description: null,
  party: null,
  facts: [],
};

export const vatLine: ExplainedLine = {
  index: 2,
  account: '2410',
  amount: '-72.00',
  debit: '0',
  credit: '72.00',
  currency: 'EUR',
  description: 'SI-1 Standardmäär 24%',
  party: null,
  facts: vatFacts,
};

/** SI-1 as posted by admin@dev (a person), sequence 17. */
export const invoiceEntry: ExplainedEntry = {
  sequence: '17',
  postingDate: '2026-11-05',
  documentNo: 'SI-1',
  description: 'Sales invoice SI-1',
  amount: '0.00',
  lines: [receivableLine, revenueLine, vatLine],
  command: {
    commandId: '11111111-1111-4111-8111-111111111111',
    command: 'sales.post-invoice',
    actor: { id: 'admin@dev', kind: 'person' },
    onBehalfOf: null,
    committedAt: '2026-11-05T09:00:00Z',
    reason: null,
    sources: [],
    streams: ['sales.invoice/SI-1'],
    warnings: [],
  },
};

/** An entry an agent posted for a person, with a reason and evidence. */
export const agentEntry: ExplainedEntry = {
  sequence: '18',
  postingDate: '2026-11-06',
  documentNo: 'SI-2',
  description: 'Sales invoice SI-2',
  amount: '0.00',
  lines: [{ ...receivableLine, amount: '124.00', debit: '124.00' }],
  command: {
    commandId: '22222222-2222-4222-8222-222222222222',
    command: 'sales.post-invoice',
    actor: { id: 'intake', kind: 'agent' },
    onBehalfOf: { id: 'accountant@dev', kind: 'person' },
    committedAt: '2026-11-06T10:15:00Z',
    reason: 'Matched to the signed order.',
    sources: [{ kind: 'email', id: 'msg-1', contentHash: 'sha256:ab12', label: 'Order from Põhja Puit' }],
    streams: ['sales.invoice/SI-2'],
    warnings: [],
  },
};

export const balanceTarget = { kind: 'balance' as const, party: { kind: 'customer', id: 'cust-1' } };
export const documentTarget = { kind: 'document' as const, documentNo: 'SI-1' };
export const vatLineTarget = { kind: 'line' as const, sequence: '17', line: 2 };

/** E1: the receivables balance of cust-1 after SI-1. */
export const balanceExplanation: Explanation = {
  target: balanceTarget,
  amount: '372.00',
  currency: 'EUR',
  entryCount: 1,
  truncated: false,
  entries: [{ ...invoiceEntry, amount: '372.00', lines: [receivableLine] }],
};

/** The journal of SI-1 (a balanced document sums to zero). */
export const documentExplanation: Explanation = {
  target: documentTarget,
  amount: '0.00',
  currency: 'EUR',
  entryCount: 1,
  truncated: false,
  entries: [invoiceEntry],
};

/** E2: the VAT line of SI-1. */
export const vatLineExplanation: Explanation = {
  target: vatLineTarget,
  amount: '-72.00',
  currency: 'EUR',
  entryCount: 1,
  truncated: false,
  entries: [{ ...invoiceEntry, amount: '-72.00', lines: [vatLine] }],
};

/** C2: cust-2 created by a person, then payment terms changed by an agent for that person. */
export const customerHistory: RecordHistory = {
  record: 'sales.customer/cust-2',
  version: 2,
  changes: [
    {
      fromVersion: 0,
      toVersion: 1,
      commandId: '33333333-3333-4333-8333-333333333333',
      command: 'customer.create',
      actor: { id: 'accountant@dev', kind: 'person' },
      onBehalfOf: null,
      reason: null,
      at: '2026-11-02T09:05:00Z',
      events: [],
      warnings: [],
      fields: [
        { field: 'name', before: null, after: 'Aknad ja Uksed AS' },
        { field: 'paymentTermsDays', before: null, after: '14' },
      ],
    },
    {
      fromVersion: 1,
      toVersion: 2,
      commandId: '44444444-4444-4444-8444-444444444444',
      command: 'customer.update',
      actor: { id: 'intake', kind: 'agent' },
      onBehalfOf: { id: 'accountant@dev', kind: 'person' },
      reason: 'The signed contract says 21 days.',
      at: '2026-11-04T14:40:00Z',
      events: [],
      warnings: [],
      fields: [{ field: 'paymentTermsDays', before: '14', after: '21' }],
    },
  ],
};

/** Labels a shell would show for contract names. */
export const commandLabel = (command: string): string =>
  ({
    'customer.create': 'Create customer',
    'customer.update': 'Change customer',
    'sales.post-invoice': 'Post sales invoice',
    'sales.post-credit-memo': 'Post credit memo',
  })[command] ?? command;

const escapeRe = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** Accessible name of an explainable amount: "Explain {label}: {amount}" with an optional currency after it. */
export const explainName = (label: string, amount: string) => new RegExp(`^Explain ${escapeRe(label)}: ${escapeRe(amount)}( [A-Z]{3})?$`);
