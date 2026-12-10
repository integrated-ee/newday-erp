// Shared test fixtures: realistic contract metadata for the Slice 1 commands, in both languages.
// Built here from the spec (issues #54/#114/#115), not copied from the mock server, so the tests
// do not inherit whatever the mock happens to contain.
import { vi } from 'vitest';
import type { ApiClient } from '../api/client';
import type {
  CommandMeta,
  CommandResult,
  ContractCatalog,
  FieldMeta,
  JournalLine,
  NumberDrawn,
  QueryMeta,
  TypedError,
} from '../contracts/types';

export const commandIdField: FieldMeta = {
  name: 'commandId',
  type: 'id',
  required: true,
  label: { en: 'Command id', et: 'Käsu id' },
  hints: { hidden: true },
};

export const customerCreate: CommandMeta = {
  name: 'customer.create',
  module: 'customers',
  label: { en: 'Create customer', et: 'Loo klient' },
  keywords: { en: ['new customer'], et: ['uus klient'] },
  simulate: false,
  groups: [{ id: 'tax', label: { en: 'Tax', et: 'Maks' } }],
  fields: [
    commandIdField,
    {
      name: 'name',
      type: 'text',
      required: true,
      maxLength: 100,
      label: { en: 'Name', et: 'Nimi' },
      hints: { importance: 'primary' },
    },
    {
      name: 'registrationNumber',
      type: 'text',
      required: false,
      label: { en: 'Registration number', et: 'Registrikood' },
    },
    {
      name: 'vatNumber',
      type: 'text',
      required: false,
      label: { en: 'VAT number', et: 'KMKR number' },
      hints: { group: 'tax' },
    },
    {
      name: 'address',
      type: 'text',
      required: false,
      label: { en: 'Address', et: 'Aadress' },
      hints: { wide: true },
    },
    {
      name: 'paymentTermsDays',
      type: 'integer',
      required: false,
      label: { en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' },
    },
    {
      name: 'postingGroup',
      type: 'enum',
      required: true,
      label: { en: 'Posting group', et: 'Konteerimisrühm' },
      options: [
        { value: 'DOMESTIC', label: { en: 'Domestic', et: 'Kodumaine' } },
        { value: 'FOREIGN', label: { en: 'Foreign', et: 'Välismaine' } },
      ],
    },
    {
      name: 'notes',
      type: 'text',
      required: false,
      label: { en: 'Notes', et: 'Märkused' },
      hints: { importance: 'tertiary' },
    },
  ],
};

export const invoiceLineFields: FieldMeta[] = [
  { name: 'description', type: 'text', required: true, label: { en: 'Description', et: 'Kirjeldus' } },
  { name: 'quantity', type: 'decimal', required: true, scale: 3, label: { en: 'Quantity', et: 'Kogus' } },
  {
    name: 'unitPrice',
    type: 'money',
    required: true,
    currencyField: 'currency',
    label: { en: 'Unit price', et: 'Ühikuhind' },
  },
  {
    name: 'vatCode',
    type: 'enum',
    required: false,
    label: { en: 'VAT code', et: 'KM kood' },
    options: [
      { value: 'STD', label: { en: 'Standard 22%', et: 'Tavamäär 22%' } },
      { value: 'ZERO', label: { en: 'Zero rate', et: 'Nullmäär' } },
    ],
  },
];

export const salesPostInvoice: CommandMeta = {
  name: 'sales.post-invoice',
  module: 'sales',
  label: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
  keywords: { en: ['new invoice'], et: ['uus arve'] },
  simulate: true,
  reversal: 'sales.reverse-invoice',
  fields: [
    commandIdField,
    {
      name: 'customerId',
      type: 'reference',
      required: true,
      reference: { entity: 'customer' },
      label: { en: 'Customer', et: 'Klient' },
      hints: { importance: 'primary' },
    },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
    {
      name: 'lines',
      type: 'lines',
      required: true,
      label: { en: 'Lines', et: 'Read' },
      fields: invoiceLineFields,
    },
  ],
};

export const customerList: QueryMeta = {
  name: 'customer.list',
  label: { en: 'Customers', et: 'Kliendid' },
  entity: 'customer',
  columns: [
    { name: 'id', type: 'id', required: true, label: { en: 'Id', et: 'Id' } },
    { name: 'name', type: 'text', required: true, label: { en: 'Name', et: 'Nimi' } },
    {
      name: 'registrationNumber',
      type: 'text',
      required: false,
      label: { en: 'Registration number', et: 'Registrikood' },
    },
    {
      name: 'paymentTermsDays',
      type: 'integer',
      required: false,
      label: { en: 'Payment terms (days)', et: 'Maksetähtaeg (päeva)' },
    },
    { name: 'balance', type: 'money', required: false, label: { en: 'Balance', et: 'Saldo' } },
    { name: 'creditLimit', type: 'decimal', required: false, label: { en: 'Credit limit', et: 'Krediidilimiit' } },
    {
      name: 'internalRef',
      type: 'text',
      required: false,
      label: { en: 'Internal reference', et: 'Sisene viide' },
      hints: { hidden: true },
    },
  ],
};

export const contractCatalog: ContractCatalog = {
  version: '1',
  commands: [customerCreate, salesPostInvoice],
  queries: [customerList],
};

/** Field by name on a command (throws in the test when the fixture is wrong). */
export function fieldOf(command: CommandMeta, name: string): FieldMeta {
  const field = command.fields.find((f) => f.name === name);
  if (!field) throw new Error(`fixture has no field ${name}`);
  return field;
}

/** The balanced sales invoice journal: 350.00 net + 84.00 VAT (22 %) = 434.00. */
export const invoiceJournal: JournalLine[] = [
  { account: '1200', accountName: 'Receivables', description: 'Invoice SI-1', debit: '434.00', credit: '0.00', currency: 'EUR' },
  { account: '3000', accountName: 'Sales', description: 'Consulting', debit: '0.00', credit: '350.00', currency: 'EUR' },
  { account: '2410', accountName: 'VAT payable', description: 'VAT 22%', debit: '0.00', credit: '84.00', currency: 'EUR' },
];

export function result(partial: Partial<CommandResult> & Pick<CommandResult, 'status'>): CommandResult {
  return {
    commandId: '00000000-0000-4000-8000-000000000000',
    events: [],
    journalLines: [],
    numbers: [],
    errors: [],
    warnings: [],
    ...partial,
  };
}

export function refused(...errors: TypedError[]): CommandResult {
  return result({ status: 'refused', errors });
}

export function simulated(journalLines: JournalLine[], numbers: NumberDrawn[] = []): CommandResult {
  return result({ status: 'simulated', journalLines, numbers });
}

/**
 * A fake ApiClient; every method is a vi.fn so tests can assert calls and script results. `queryPage`
 * answers with `query`'s rows as one last page unless a test scripts it, so tests that script `query`
 * keep working whichever of the two a component calls.
 */
export function fakeClient() {
  const query = vi.fn<ApiClient['query']>(async () => []);
  const client = {
    getContracts: vi.fn<ApiClient['getContracts']>(async () => contractCatalog),
    getViews: vi.fn<ApiClient['getViews']>(async () => []),
    listCompanies: vi.fn<ApiClient['listCompanies']>(async () => []),
    listQueue: vi.fn<ApiClient['listQueue']>(async () => []),
    execute: vi.fn<ApiClient['execute']>(async () => result({ status: 'committed' })),
    simulate: vi.fn<ApiClient['simulate']>(async () => simulated([])),
    query,
    queryPage: vi.fn<ApiClient['queryPage']>(async (name, companyId, filter) => ({ rows: await query(name, companyId, filter), nextAfter: null })),
    lookup: vi.fn<ApiClient['lookup']>(async () => []),
    getRecord: vi.fn<ApiClient['getRecord']>(async () => null),
    history: vi.fn<ApiClient['history']>(async (stream) => ({ record: stream, version: 0, changes: [] })),
    explain: vi.fn<ApiClient['explain']>(async () => null),
    getPrincipal: vi.fn<ApiClient['getPrincipal']>(async () => null),
  } satisfies ApiClient;
  return client;
}

export interface Deferred<T> {
  promise: Promise<T>;
  resolve: (value: T) => void;
}

export function deferred<T>(): Deferred<T> {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

export const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Text of every element an input's aria-describedby points at. */
export function describedByText(element: Element): string {
  const ids = (element.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => element.ownerDocument.getElementById(id)?.textContent ?? '').join(' ');
}
