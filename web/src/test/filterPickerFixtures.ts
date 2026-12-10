import type { ContractCatalog, QueryMeta } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import type { LookupOption } from '../widgets/types';

// The data of docs/specs/filter-pickers.md section 4 (#367) for the web unit tests: Sales invoices whose customer filter
// is a picker over the `customer` lookup (the metadata's `filterLookups`), with Status and Posting date beside it.

export const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'number', type: 'text', required: true, label: { en: 'Number', et: 'Number' } },
    { name: 'customerId', type: 'text', required: true, label: { en: 'Customer', et: 'Klient' }, hints: { hidden: true } },
    { name: 'customerName', type: 'text', required: true, label: { en: 'Customer name', et: 'Kliendi nimi' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'invoiceNo', type: 'text', required: false, label: { en: 'Invoice', et: 'Arve' } },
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
  ],
  filters: ['customerId', 'invoiceNo', 'status'],
  ranges: ['postingDate'],
  search: ['number', 'customerName'],
  sortable: ['number', 'customerName', 'postingDate'],
  defaultSort: '-postingDate',
  filterLookups: { customerId: 'customer' },
};

/** The shipped view of section 4: the customer picker, then Status, then Posting date. */
export const invoiceView: ViewDefinition = {
  id: 'sales.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Sales invoices', et: 'Müügiarved' },
  query: 'sales.invoice-list',
  filters: [{ field: 'customerId' }, { field: 'status' }, { field: 'postingDate' }],
};

export const catalogWith = (...queries: QueryMeta[]): ContractCatalog => ({
  version: '1',
  commands: [],
  queries,
  lookups: [{ entity: 'customer', filters: [] }],
});

export const PUIT: LookupOption = { id: 'cust-1', label: 'Põhja Puit OÜ', detail: 'C-0001 · 10293847' };
export const AKNAD: LookupOption = { id: 'cust-2', label: 'Aknad ja Uksed AS', detail: 'C-0002 · 11223344' };
/**
 * An id that starts with cust-2's id and a label that sorts before Aknad's: the name after a reload must be the option
 * whose id EQUALS the value, not the first option the lookup gives for it (FP33).
 */
export const AKNAD_20: LookupOption = { id: 'cust-20', label: 'Akna Aed OÜ', detail: 'C-0020' };
/** A person: her name is personal data (FP50). */
export const MARI: LookupOption = { id: 'cust-7', label: 'Mari Maasikas', detail: 'C-0007' };

export const CUSTOMERS: LookupOption[] = [AKNAD, AKNAD_20, MARI, PUIT];

/** True for a letter or digit: words are split at everything else (ListKeys.IsWordStart). */
const isWordChar = (c: string | undefined) => c !== undefined && /[\p{L}\p{N}]/u.test(c);

/**
 * The customer lookup as the server answers (paged-read-models L24, `ListKeys.Matches`): the option's id starts with the
 * text, or the text from a word start of its label or detail does (so a text of several words, "aknad ja uksed as",
 * matches across words), upper-cased invariant; in label order.
 */
export function searchCustomers(text: string): LookupOption[] {
  const q = text.trim().toUpperCase();
  const fromWordStart = (value: string) => {
    const upper = value.toUpperCase();
    for (let i = 0; i + q.length <= upper.length; i++) {
      if (isWordChar(upper[i]) && !isWordChar(upper[i - 1]) && upper.startsWith(q, i)) return true;
    }
    return false;
  };
  return CUSTOMERS.filter((o) => q === '' || o.id.toUpperCase().startsWith(q) || fromWordStart(o.label) || fromWordStart(o.detail ?? '')).sort((a, b) =>
    a.label.toUpperCase() < b.label.toUpperCase() ? -1 : 1,
  );
}

export const invoiceRow = (number: string, customer: LookupOption, status = 'posted') => ({
  id: number,
  number,
  customerId: customer.id,
  customerName: customer.label,
  postingDate: '2026-11-05',
  invoiceNo: null,
  status,
});
