import { adaptCatalog, adaptQuery } from './adapt';

// docs/specs/slice-4/list-usability.md LU1 (#245): the web app reads what a list can search, sort and filter from the
// generated metadata (design rule 5), never from a list of its own.

describe('adaptQuery: search, sort, filters and ranges (LU1)', () => {
  const raw = {
    name: 'sales.invoice-list',
    label: { en: 'Sales invoices', et: 'Müügiarved' },
    entity: 'sales-invoice',
    columns: [],
    filters: ['customerId', 'status'],
    ranges: ['postingDate'],
    search: ['number', 'customerName'],
    sortable: ['number', 'customerName', 'postingDate', 'dueDate'],
    defaultSort: '-postingDate',
  };

  it('keeps them as the server says', () => {
    const query = adaptQuery(raw);

    expect(query.search).toEqual(['number', 'customerName']);
    expect(query.sortable).toEqual(['number', 'customerName', 'postingDate', 'dueDate']);
    expect(query.defaultSort).toBe('-postingDate');
    expect(query.filters).toEqual(['customerId', 'status']);
    expect(query.ranges).toEqual(['postingDate']);
  });

  it('drops what is not a list of names, and reads an older server without them as nothing to search or sort', () => {
    const odd = adaptQuery({ ...raw, search: 'number', sortable: ['number', 7, null], defaultSort: 3 });
    expect(odd.search ?? []).toEqual([]);
    expect(odd.sortable).toEqual(['number']);
    expect(odd.defaultSort).toBeUndefined();

    const older = adaptQuery({ name: 'customer.list', label: { en: 'Customers', et: 'Kliendid' }, entity: 'customer', columns: [] });
    expect(older.search ?? []).toEqual([]);
    expect(older.sortable ?? []).toEqual([]);
    expect(older.ranges ?? []).toEqual([]);
    expect(older.defaultSort).toBeUndefined();
  });

  it('reaches the catalog the session uses', () => {
    const catalog = adaptCatalog({ version: '1', commands: [], queries: [raw] });

    expect(catalog.queries[0]?.sortable).toEqual(['number', 'customerName', 'postingDate', 'dueDate']);
  });
});
