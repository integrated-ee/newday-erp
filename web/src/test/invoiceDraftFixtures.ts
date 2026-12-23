// Fixtures of the invoice draft tests (docs/specs/sales-invoice-drafts.md, #350). The contracts are the REAL generated ones
// (contracts/ui-metadata.json); what they lack until the server module is written is added here from the spec's section
// Contract, in the shape the generator writes. Once the metadata has it, the generated one is used.
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { ContractCatalog, RecordData } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';

type Raw = Record<string, unknown>;

export const SAVE = 'sales.save-invoice-draft';
export const DISCARD = 'sales.discard-invoice-draft';
export const POST = 'sales.post-invoice';
export const ENTITY = 'sales-invoice-draft';

const metadata = () => parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Raw;

const commandField = (path: string, kind: string, en: string, et: string, extra: Raw = {}): Raw => ({
  path,
  kind,
  required: false,
  nullable: true,
  labels: { en, et },
  hints: {},
  scale: null,
  options: null,
  ...extra,
});

const draftFields = (idRequired = false): Raw[] => [
  commandField('draftId', 'uuid', 'Draft', 'Mustand', idRequired ? { required: true, nullable: false, reference: ENTITY } : { reference: ENTITY, ui: { hidden: true } }),
  commandField('draftVersion', 'integer', 'Draft version', 'Mustandi versioon', { ui: { hidden: true } }),
];

/** The company's custom fields on sales-invoice, as the server merges them into both commands (both optional). */
const customFields: Raw[] = [
  commandField('custom.region', 'text', 'Region', 'Piirkond', { custom: { type: 'text', group: 'main', order: 1 } }),
  commandField('custom.note', 'text', 'Note', 'Märkus', { custom: { type: 'text', group: 'main', order: 2 } }),
];

const recordField = (name: string, type: string, en: string, et: string, extra: Raw = {}): Raw => ({ name, type, required: false, label: { en, et }, ...extra });

const hidden = { hints: { hidden: true } };

const draftRecord: Raw = {
  entity: ENTITY,
  label: { en: 'Invoice draft', et: 'Arve mustand' },
  stream: 'sales.invoice-draft',
  titleField: 'customer',
  statusField: 'status',
  history: true,
  journal: false,
  related: [],
  fields: [
    recordField('id', 'text', 'Id', 'Id', hidden),
    recordField('status', 'enum', 'Status', 'Olek', {
      options: [
        { value: 'draft', label: { en: 'Draft', et: 'Mustand' } },
        { value: 'posted', label: { en: 'Posted', et: 'Kinnitatud' } },
        { value: 'discarded', label: { en: 'Discarded', et: 'Loobutud' } },
      ],
    }),
    recordField('customer', 'reference', 'Customer', 'Klient', { reference: { entity: 'customer' } }),
    recordField('savedOn', 'date', 'Saved on', 'Salvestatud'),
    recordField('postingDate', 'date', 'Posting date', 'Kande kuupäev'),
    recordField('documentDate', 'date', 'Document date', 'Dokumendi kuupäev'),
    recordField('supplyDate', 'date', 'Supply date', 'Tarne kuupäev'),
    recordField('dueDate', 'date', 'Due date', 'Maksetähtaeg'),
    recordField('currency', 'text', 'Currency', 'Valuuta'),
    recordField('netCurrency', 'text', 'Net currency', 'Netosumma valuuta', hidden),
    recordField('reference', 'text', 'Reference', 'Viide'),
    recordField('quoteId', 'text', 'Quote', 'Pakkumine'),
    recordField('issuedNo', 'text', 'Issued no.', 'Väljastatud nr'),
    recordField('custom', 'custom', 'Custom fields', 'Lisaväljad', hidden),
    recordField('lines', 'lines', 'Lines', 'Read', {
      fields: [
        recordField('description', 'text', 'Description', 'Kirjeldus'),
        recordField('quantity', 'decimal', 'Quantity', 'Kogus', { scale: 6 }),
        recordField('unitPrice', 'money', 'Unit price', 'Ühikuhind', { currencyField: 'netCurrency' }),
        recordField('productGroup', 'text', 'Product posting group', 'Toote konteerimisgrupp'),
        recordField('taxCategory', 'text', 'Tax category', 'Maksukategooria'),
        recordField('dimensions', 'lines', 'Dimensions', 'Dimensioonid', { fields: [recordField('dimension', 'text', 'Dimension', 'Dimensioon'), recordField('value', 'text', 'Value', 'Väärtus')] }),
        recordField('shipmentNo', 'text', 'Shipment no.', 'Lähetuse nr'),
        recordField('shipmentLineNo', 'integer', 'Shipment line no.', 'Lähetuse rea nr'),
        recordField('supplyDate', 'date', 'Supply date', 'Tarne kuupäev'),
        recordField('amount', 'money', 'Amount', 'Summa', { currencyField: 'netCurrency' }),
      ],
    }),
    recordField('net', 'money', 'Net', 'Netosumma', { currencyField: 'netCurrency' }),
    recordField('invoiceNo', 'reference', 'Invoice', 'Arve', { reference: { entity: 'sales-invoice' } }),
  ],
  actions: [
    {
      command: POST,
      label: { en: 'Open in the invoice form', et: 'Ava arve vormis' },
      prefill: {
        draftId: '$self',
        draftVersion: '$version',
        customerId: 'customer',
        postingDate: 'postingDate',
        documentDate: 'documentDate',
        supplyDate: 'supplyDate',
        dueDate: 'dueDate',
        currency: 'currency',
        reference: 'reference',
        quoteId: 'quoteId',
        issuedNo: 'issuedNo',
        custom: 'custom',
        lines: 'lines',
      },
      when: { field: 'status', equals: 'draft' },
    },
    { command: DISCARD, label: { en: 'Discard draft', et: 'Loobu mustandist' }, prefill: { draftId: '$self', draftVersion: '$version' }, when: { field: 'status', equals: 'draft' } },
  ],
};

const draftQuery: Raw = {
  name: 'sales.invoice-draft-list',
  label: { en: 'Invoice drafts', et: 'Arvete mustandid' },
  entity: ENTITY,
  columns: [
    recordField('id', 'text', 'Id', 'Id', hidden),
    recordField('customerName', 'text', 'Customer', 'Klient'),
    recordField('savedOn', 'date', 'Saved on', 'Salvestatud'),
    recordField('currency', 'text', 'Currency', 'Valuuta'),
    recordField('net', 'money', 'Net', 'Netosumma', { currencyField: 'currency' }),
  ],
};

/** The whole catalog with the invoice drafts; `custom`: the company has the custom fields region and note on invoices. */
export function draftCatalog({ custom = false } = {}): ContractCatalog {
  const raw = metadata();
  const commands = raw['commands'] as Raw[];
  const post = commands.find((c) => c['name'] === POST)!;
  const fields = () => post['fields'] as Raw[];
  if (!fields().some((f) => f['path'] === 'draftId')) post['fields'] = [...fields(), ...draftFields()];
  if (!commands.some((c) => c['name'] === SAVE)) {
    // The same members, optional but the customer, without the person text (spec Contract).
    const loose = structuredClone(fields())
      .filter((f) => !String(f['path']).startsWith('lines[].personText'))
      .map((f) => (f['path'] === 'customerId' ? f : { ...f, required: String(f['path']).startsWith('lines[].dimensions[].'), nullable: !String(f['path']).startsWith('lines[].dimensions[].') }));
    commands.push({ ...structuredClone(post), name: SAVE, tool: 'sales_save_invoice_draft', labels: { en: 'Save invoice draft', et: 'Salvesta arve mustand' }, keywords: undefined, fields: loose });
    commands.push({ ...structuredClone(post), name: DISCARD, tool: 'sales_discard_invoice_draft', labels: { en: 'Discard invoice draft', et: 'Loobu arve mustandist' }, keywords: undefined, fields: draftFields(true) });
  }
  if (custom) {
    for (const command of commands.filter((c) => c['name'] === POST || c['name'] === SAVE)) {
      // The draft command's slot is partial (CF48): a key left out keeps the stored value, null clears it.
      const extra = command['name'] === SAVE ? { nullClears: true } : {};
      command['fields'] = [...(command['fields'] as Raw[]), ...customFields.map((f) => ({ ...f, ...extra }))];
    }
  }
  const records = raw['records'] as Raw[];
  if (!records.some((r) => r['entity'] === ENTITY)) records.push(draftRecord);
  const queries = raw['queries'] as Raw[];
  if (!queries.some((q) => q['name'] === draftQuery['name'])) queries.push(draftQuery);
  return adaptCatalog(raw);
}

/** The shipped invoice form (SalesViews.Invoice) with its draft command. */
export const draftInvoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: POST,
  draft: SAVE,
  preview: 'journal-lines',
  defaults: { postingDate: '$today' },
  sections: [
    {
      id: 'header',
      columns: 3,
      fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }, { field: 'documentDate' }, { field: 'dueDate' }, { field: 'supplyDate' }, { field: 'reference' }],
    },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
};

export const draftListView: ViewDefinition = {
  id: 'sales.invoice-draft-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Invoice drafts', et: 'Arvete mustandid' },
  query: 'sales.invoice-draft-list',
  create: { view: 'sales.invoice' },
};

export const DRAFT_ID = '00000000-0000-4000-8000-0000003500d0';

const line = (description: string, quantity: string | null, unitPrice: string | null, more: Raw = {}): Raw => ({
  description,
  quantity,
  unitPrice,
  productGroup: 'SERVICES',
  taxCategory: 'STANDARD',
  dimensions: null,
  shipmentNo: null,
  shipmentLineNo: null,
  supplyDate: null,
  amount: null,
  ...more,
});

export const draftLine = line;

/** The spec's D as GET /records/sales-invoice-draft/{id} returns it: content X, no posting date, no currency, version 1. */
export function draftRecordData(values: Raw = {}, version = 1): RecordData {
  return {
    id: DRAFT_ID,
    entity: ENTITY,
    stream: `sales.invoice-draft/c1:${DRAFT_ID}`,
    version,
    values: {
      id: DRAFT_ID,
      status: 'draft',
      customer: { id: 'cust-1', label: 'Test Customer One' },
      savedOn: '2026-12-21',
      postingDate: null,
      documentDate: null,
      supplyDate: null,
      dueDate: null,
      currency: null,
      netCurrency: 'EUR',
      reference: null,
      quoteId: null,
      issuedNo: null,
      custom: null,
      lines: [line('Consulting', '3', '100.00', { amount: '300.00' }), line('Travel', '1', '50.00', { amount: '50.00' })],
      net: '350.00',
      invoiceNo: null,
      ...values,
    },
  };
}
