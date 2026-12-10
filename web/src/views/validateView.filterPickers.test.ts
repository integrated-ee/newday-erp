import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { catalogWith, invoiceList, invoiceView } from '../test/filterPickerFixtures';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// docs/specs/filter-pickers.md FP42 (#367): an equality filter whose query names its lookup may show in the bar (amends
// LU61 and LV57); a text filter with neither options nor a lookup still may not.

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

describe('validateView: reference filters (FP42)', () => {
  it('a filter with a lookup is a valid view filter', () => {
    expect(codes(validateView(invoiceView, catalogWith(invoiceList)))).toEqual([]);
  });

  it('a text filter with neither options nor a lookup is still view.invalid-shape', () => {
    const view: ViewDefinition = { ...invoiceView, filters: [{ field: 'customerId' }, { field: 'invoiceNo' }] };
    expect(codes(validateView(view, catalogWith(invoiceList)))).toEqual(['view.invalid-shape @ filters[1].field']);
  });

  it('without the lookup in the metadata the same filter is view.invalid-shape (an older server)', () => {
    const { filterLookups: _, ...older } = invoiceList;
    expect(codes(validateView(invoiceView, catalogWith(older)))).toEqual(['view.invalid-shape @ filters[0].field']);
  });
});

describe('validateView: the shipped bars of section 4 on the REAL generated metadata', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const grid = (query: string, fields: string[]): ViewDefinition => ({
    id: `${query}.test`,
    version: 1,
    kind: 'grid',
    title: { en: 'List', et: 'Loend' },
    query,
    filters: fields.map((field) => ({ field })),
  });

  const SHIPPED: Record<string, string[]> = {
    'open-item.list': ['kind', 'partyKind', 'partyId', 'currency', 'status', 'postingDate', 'dueDate'],
    'sales.invoice-list': ['customerId', 'status', 'postingDate'],
    'sales.credit-memo-list': ['customerId', 'postingDate'],
    'purchase.invoice-list': ['vendorId', 'status', 'postingDate'],
    'purchase.credit-memo-list': ['vendorId', 'postingDate'],
    'sales.quote-list': ['customerId', 'status', 'quoteDate', 'validUntil'],
    'contract.list': ['customerId', 'interval', 'startDate'],
    'crm.opportunity-list': ['contactId', 'status', 'expectedCloseDate'],
    'project-entry.list': ['projectCode', 'kind', 'billable', 'status', 'date'],
  };

  for (const [query, fields] of Object.entries(SHIPPED)) {
    it(`${query}: ${fields.join(', ')} are valid filters of the query`, () => {
      expect(codes(validateView(grid(query, fields), catalog))).toEqual([]);
    });
  }

  it('filters without a picker in this change stay invalid: invoiceNo, ownerId, companyContactId', () => {
    expect(codes(validateView(grid('sales.credit-memo-list', ['invoiceNo']), catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
    expect(codes(validateView(grid('crm.opportunity-list', ['ownerId']), catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
    expect(codes(validateView(grid('contact.list', ['companyContactId']), catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
  });
});
