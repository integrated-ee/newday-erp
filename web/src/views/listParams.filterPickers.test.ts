import { invoiceList, invoiceView } from '../test/filterPickerFixtures';
import { clearSearchAndFilters, hasSearchOrFilter, listParamsFromSearch, listParamsToSearch, viewFilters } from './listParams';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/filter-pickers.md section 4, FP35, FP41 (#367): a reference filter the view shows is a picker over the
// lookup the query names for it; its value (an id) lives in the address like any other filter.

describe('viewFilters: reference filters (section 4)', () => {
  it('a view filter whose query names a lookup for it is a picker over that lookup, in the view\'s order', () => {
    expect(viewFilters(invoiceList, invoiceView)).toEqual([
      { field: 'customerId', kind: 'reference', lookup: 'customer' },
      { field: 'status', kind: 'options' },
      { field: 'postingDate', kind: 'range' },
    ]);
  });

  it('an equality filter on a text column without a lookup is still not shown (invoiceNo)', () => {
    const view: ViewDefinition = { ...invoiceView, filters: [{ field: 'invoiceNo' }, { field: 'customerId' }] };
    expect(viewFilters(invoiceList, view)).toEqual([{ field: 'customerId', kind: 'reference', lookup: 'customer' }]);
  });

  it('a lookup for a name that is not a filter of the query makes no picker', () => {
    const query = { ...invoiceList, filterLookups: { customerName: 'customer' } };
    const view: ViewDefinition = { ...invoiceView, filters: [{ field: 'customerName' }, { field: 'customerId' }] };
    expect(viewFilters(query, view)).toEqual([]);
  });

  it('a query without filterLookups (an older server) shows no picker', () => {
    const { filterLookups: _, ...older } = invoiceList;
    expect(viewFilters(older, invoiceView).map((f) => f.field)).toEqual(['status', 'postingDate']);
  });
});

describe('listParamsFromSearch: reference filters (FP41)', () => {
  it('keeps a shown reference filter\'s id with the other parameters', () => {
    expect(listParamsFromSearch('?customerId=cust-2&status=credited&postingDateFrom=2026-11-01', invoiceList, invoiceView)).toEqual({
      customerId: 'cust-2',
      status: 'credited',
      postingDateFrom: '2026-11-01',
    });
  });

  it('keeps any non-blank value, trimmed: the server decides whether it is an id', () => {
    expect(listParamsFromSearch('?customerId=%20cust-2%20', invoiceList, invoiceView)).toEqual({ customerId: 'cust-2' });
    expect(listParamsFromSearch('?customerId=00000000-0000-4000-8000-0000003640a2', invoiceList, invoiceView)).toEqual({ customerId: '00000000-0000-4000-8000-0000003640a2' });
  });

  it('drops a blank value and a reference filter the view does not show', () => {
    expect(listParamsFromSearch('?customerId=%20%20', invoiceList, invoiceView)).toEqual({});
    expect(listParamsFromSearch('?customerId=', invoiceList, invoiceView)).toEqual({});
    const withoutPicker: ViewDefinition = { ...invoiceView, filters: [{ field: 'status' }] };
    expect(listParamsFromSearch('?customerId=cust-2&vendorId=v-1', invoiceList, withoutPicker)).toEqual({});
  });

  it('a chosen record counts as a filter and Clear filters removes it, keeping the sort (FP35, LU55)', () => {
    const params = { sort: 'customerName', customerId: 'cust-2', status: 'credited' };
    expect(hasSearchOrFilter({ customerId: 'cust-2' })).toBe(true);
    expect(clearSearchAndFilters(params)).toEqual({ sort: 'customerName' });
  });

  it('writes the id to the address after the search and sort, as every filter', () => {
    expect(listParamsToSearch({ customerId: 'cust-2', q: 'si', sort: 'number' })).toBe('q=si&sort=number&customerId=cust-2');
  });
});
