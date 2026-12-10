import type { QueryMeta } from '../contracts/types';
import { listParamsFromSearch, listParamsToSearch } from './listParams';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/slice-4/list-usability.md LU59, LU60 (#245): a list's search, sort and filters live in the address. Only
// what the list takes survives the trip from the address to the request; nothing the server would refuse is sent.

const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'number', type: 'text', required: true, label: { en: 'Number', et: 'Number' } },
    { name: 'customerId', type: 'text', required: true, label: { en: 'Customer id', et: 'Kliendi id' }, hints: { hidden: true } },
    { name: 'customerName', type: 'text', required: true, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'total', type: 'money', required: true, label: { en: 'Total', et: 'Kokku' } },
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
  filters: ['customerId', 'status'],
  ranges: ['postingDate'],
  search: ['number', 'customerName'],
  sortable: ['number', 'customerName', 'postingDate'],
  defaultSort: '-postingDate',
};

const view: ViewDefinition = {
  id: 'sales.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Sales invoices', et: 'Müügiarved' },
  query: 'sales.invoice-list',
  filters: [{ field: 'status' }, { field: 'postingDate' }],
};

describe('listParamsFromSearch (LU59, LU60)', () => {
  it('keeps the search, a sort the list can do and the view\'s filters with valid values', () => {
    const params = listParamsFromSearch('?q=puit&sort=customerName&status=credited&postingDateFrom=2026-11-01&postingDateTo=2026-11-30', invoiceList, view);

    expect(params).toEqual({ q: 'puit', sort: 'customerName', status: 'credited', postingDateFrom: '2026-11-01', postingDateTo: '2026-11-30' });
  });

  it('accepts URLSearchParams as well as text, and a descending sort', () => {
    expect(listParamsFromSearch(new URLSearchParams({ sort: '-customerName' }), invoiceList, view)).toEqual({ sort: '-customerName' });
  });

  it('drops parameters the list does not take, so the server never refuses the address', () => {
    const params = listParamsFromSearch(
      '?foo=1&sort=total&status=paid&postingDateFrom=1.11.2026&postingDateTo=2026-02-30&customerId=cust-1&dueDateFrom=2026-11-01&after=abc&limit=5',
      invoiceList,
      view,
    );

    expect(params).toEqual({});
  });

  it('drops the default order (it is never written) and a sort on a column that is not sortable', () => {
    expect(listParamsFromSearch('?sort=-postingDate', invoiceList, view)).toEqual({});
    expect(listParamsFromSearch('?sort=status', invoiceList, view)).toEqual({});
    expect(listParamsFromSearch('?sort=--number', invoiceList, view)).toEqual({});
    expect(listParamsFromSearch('?sort=postingDate', invoiceList, view)).toEqual({ sort: 'postingDate' });
  });

  it('trims the search and drops it when blank, and drops it on a list that does not search', () => {
    expect(listParamsFromSearch('?q=%20%20puit%20', invoiceList, view)).toEqual({ q: 'puit' });
    expect(listParamsFromSearch('?q=%20%20', invoiceList, view)).toEqual({});
    expect(listParamsFromSearch('?q=puit', { ...invoiceList, search: [] }, view)).toEqual({});
  });

  it('takes a filter only when the view shows it', () => {
    expect(listParamsFromSearch('?status=credited&postingDateFrom=2026-11-01', invoiceList, { ...view, filters: [] })).toEqual({});
    expect(listParamsFromSearch('?status=credited', invoiceList, undefined)).toEqual({});
  });
});

describe('listParamsToSearch (LU60)', () => {
  it('writes q, then sort, then the filters, leaving out empty values', () => {
    const text = listParamsToSearch({ q: 'puit', sort: '-customerName', status: 'credited', postingDateFrom: '2026-11-01', postingDateTo: '' });

    expect([...new URLSearchParams(text).entries()]).toEqual([
      ['q', 'puit'],
      ['sort', '-customerName'],
      ['status', 'credited'],
      ['postingDateFrom', '2026-11-01'],
    ]);
    expect(text.startsWith('?')).toBe(false);
  });

  it('is empty for no parameters and round-trips text that needs escaping', () => {
    expect(listParamsToSearch({})).toBe('');
    const text = listParamsToSearch({ q: 'Põhja & Puit' });
    expect(new URLSearchParams(text).get('q')).toBe('Põhja & Puit');
    expect(listParamsFromSearch(text, invoiceList, view)).toEqual({ q: 'Põhja & Puit' });
  });
});
