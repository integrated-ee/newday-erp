import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptQuery, parseJsonExact } from './adapt';

// docs/specs/filter-pickers.md FP3, FP43 (#367): which filters of a list are pickers, and over which lookup, comes from
// the generated metadata (`filterLookups`, design rule 5), never from a list in the web app.

const raw = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [],
  filters: ['customerId', 'status'],
  ranges: ['postingDate'],
  search: ['number', 'customerName'],
  sortable: ['number', 'customerName', 'postingDate'],
  defaultSort: '-postingDate',
  filterLookups: { customerId: 'customer' },
};

describe('adaptQuery: filterLookups (FP43)', () => {
  it('keeps the pickers as the server says', () => {
    expect(adaptQuery(raw).filterLookups).toEqual({ customerId: 'customer' });
  });

  it('reads an older server without filterLookups as no pickers', () => {
    const { filterLookups: _, ...older } = raw;
    expect(adaptQuery(older).filterLookups ?? {}).toEqual({});
  });

  it('drops an entry that is not text, is empty, or names no filter of the query', () => {
    const odd = adaptQuery({ ...raw, filterLookups: { customerId: 'customer', status: 7, ghost: 'vendor', postingDate: 'calendar', number: '' } });
    expect(odd.filterLookups).toEqual({ customerId: 'customer' });

    expect(adaptQuery({ ...raw, filterLookups: ['customerId'] }).filterLookups ?? {}).toEqual({});
    expect(adaptQuery({ ...raw, filterLookups: 'customer' }).filterLookups ?? {}).toEqual({});
  });

  it('reaches the catalog the session uses', () => {
    const catalog = adaptCatalog({ version: '1', commands: [], queries: [raw] });
    expect(catalog.queries[0]?.filterLookups).toEqual({ customerId: 'customer' });
  });
});

describe('the REAL generated metadata (FP3)', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const lookupsOf = (name: string) => catalog.queries.find((q) => q.name === name)?.filterLookups ?? {};

  it('has the pickers of section 1 on the shipped lists', () => {
    expect(lookupsOf('open-item.list')).toEqual({ partyId: 'party', currency: 'currency' });
    expect(lookupsOf('sales.invoice-list')).toEqual({ customerId: 'customer' });
    expect(lookupsOf('sales.credit-memo-list')).toEqual({ customerId: 'customer' });
    expect(lookupsOf('sales.quote-list')).toEqual({ customerId: 'customer' });
    expect(lookupsOf('contract.list')).toEqual({ customerId: 'customer' });
    expect(lookupsOf('purchase.invoice-list')).toEqual({ vendorId: 'vendor' });
    expect(lookupsOf('purchase.credit-memo-list')).toEqual({ vendorId: 'vendor' });
    expect(lookupsOf('crm.opportunity-list')).toEqual({ contactId: 'contact' });
    expect(lookupsOf('project-entry.list')).toEqual({ projectCode: 'project' });
    expect(lookupsOf('account.list')).toEqual({});
  });

  it('every picker names a lookup the metadata lists (FP5)', () => {
    const lookups = (catalog.lookups ?? []).map((l) => l.entity);
    const named = catalog.queries.flatMap((q) => Object.values(q.filterLookups ?? {}));
    expect(named.length).toBeGreaterThanOrEqual(10);
    for (const entity of named) expect(lookups, `lookup ${entity}`).toContain(entity);
  });
});
