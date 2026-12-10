import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// docs/specs/list-usability-2.md LV51, LV57 (#364) on the REAL generated metadata: the filters of the shipped views are
// valid for their queries; an equality filter on a yes/no column may show in the bar (amends LU61); one on a text column
// without options still may not.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

const grid = (query: string, fields: string[]): ViewDefinition => ({
  id: `${query}.test`,
  version: 1,
  kind: 'grid',
  title: { en: 'List', et: 'Loend' },
  query,
  filters: fields.map((field) => ({ field })),
});

const SHIPPED: Record<string, string[]> = {
  'open-item.list': ['kind', 'status', 'postingDate', 'dueDate'],
  'account.list': ['category', 'blocked', 'directPosting'],
  'tax-category.list': ['treatment'],
  'accounting-period.list': ['status', 'start'],
  'project.list': ['billingMethod'],
  'resource.list': ['blocked'],
  'project-entry.list': ['kind', 'billable', 'status', 'date'],
  'contract.list': ['interval', 'startDate'],
  'contact.list': ['kind'],
  'crm.opportunity-list': ['status', 'expectedCloseDate'],
  'sales.quote-list': ['status', 'quoteDate', 'validUntil'],
  'e-invoice.inbound-list': ['status'],
  'inbox.items': ['status'],
  'schedule.list': ['enabled', 'lastOutcome'],
  'identity.people': ['status'],
};

describe('validateView: the shipped filter bars of list-usability-2 (LV51)', () => {
  for (const [query, fields] of Object.entries(SHIPPED)) {
    it(`${query}: ${fields.join(', ')} are valid filters of the query`, () => {
      expect(codes(validateView(grid(query, fields), catalog))).toEqual([]);
    });
  }
});

describe('validateView: yes/no filters (LV57)', () => {
  it('an equality filter on a boolean column is valid', () => {
    expect(codes(validateView(grid('account.list', ['blocked']), catalog))).toEqual([]);
    expect(codes(validateView(grid('schedule.list', ['enabled']), catalog))).toEqual([]);
  });

  // Amended by docs/specs/filter-pickers.md FP42 (#367): open items' partyId and currency are pickers now; text filters
  // with neither options nor a lookup are still refused.
  it('an equality filter on a text column without options is still view.invalid-shape', () => {
    expect(codes(validateView(grid('crm.opportunity-list', ['ownerId']), catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
    expect(codes(validateView(grid('sales.credit-memo-list', ['invoiceNo']), catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
  });

  it('a column that is not a filter of the query is view.unknown-filter', () => {
    expect(codes(validateView(grid('account.list', ['balance']), catalog))).toEqual(['view.unknown-filter @ filters[0].field']);
    expect(codes(validateView(grid('open-item.list', ['amount']), catalog))).toEqual(['view.unknown-filter @ filters[0].field']);
  });
});
