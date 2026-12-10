import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// docs/specs/slice-4/list-usability.md LU61 (#245): a grid view's `filters` are untrusted data like the rest of a view.
// Each must name an equality filter with options (a select) or a range (two dates) of the view's query. Runs on the
// REAL generated metadata (contracts/ui-metadata.json), so the shipped query's filters and ranges are the ones checked.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

const invoices = (filters: Json): ViewDefinition =>
  ({
    id: 'sales.invoice-list.test',
    version: 1,
    kind: 'grid',
    title: { en: 'Sales invoices', et: 'Müügiarved' },
    query: 'sales.invoice-list',
    filters,
  }) as ViewDefinition;

describe('validateView: grid filters (LU61)', () => {
  it('status (an option filter) and postingDate (a range) of sales.invoice-list are valid', () => {
    expect(codes(validateView(invoices([{ field: 'status' }, { field: 'postingDate' }]), catalog))).toEqual([]);
  });

  it('a field that is neither a filter nor a range of the query is view.unknown-filter at its path', () => {
    expect(codes(validateView(invoices([{ field: 'status' }, { field: 'total' }]), catalog))).toEqual(['view.unknown-filter @ filters[1].field']);
    expect(codes(validateView(invoices([{ field: 'dueDate' }]), catalog))).toEqual(['view.unknown-filter @ filters[0].field']);
  });

  // Amended by docs/specs/filter-pickers.md FP42 (#367): sales.invoice-list's customerId now has a lookup (a picker), so
  // the example of a filter the bar cannot show is the credit memo list's invoiceNo (neither options nor a lookup).
  it('an equality filter on a column without options cannot be shown and is view.invalid-shape', () => {
    const creditMemos = { ...invoices([{ field: 'invoiceNo' }]), query: 'sales.credit-memo-list' } as ViewDefinition;
    expect(codes(validateView(creditMemos, catalog))).toEqual(['view.invalid-shape @ filters[0].field']);
  });

  it('the same field twice is view.duplicate-field', () => {
    expect(codes(validateView(invoices([{ field: 'status' }, { field: 'status' }]), catalog))).toEqual(['view.duplicate-field @ filters[1].field']);
  });

  it('filters that are not a list of { field } are view.invalid-shape at filters', () => {
    expect(codes(validateView(invoices('status'), catalog))).toEqual(['view.invalid-shape @ filters']);
    expect(codes(validateView(invoices([{ name: 'status' }]), catalog))).toEqual(['view.invalid-shape @ filters']);
    expect(codes(validateView(invoices(['status']), catalog))).toEqual(['view.invalid-shape @ filters']);
  });

  it('a form view has no filters', () => {
    const form = { id: 'customer.create.test', version: 1, kind: 'form', title: { en: 'Create customer', et: 'Loo klient' }, command: 'customer.create', filters: [{ field: 'status' }] };
    expect(codes(validateView(form, catalog))).toEqual(['view.invalid-shape @ filters']);
  });

  it('the shipped document list views are valid with their filters (LU62)', () => {
    const shipped: Record<string, string[]> = {
      'sales.invoice-list': ['status', 'postingDate'],
      'sales.credit-memo-list': ['postingDate'],
      'purchase.invoice-list': ['status', 'postingDate'],
      'purchase.credit-memo-list': ['postingDate'],
    };
    for (const [query, fields] of Object.entries(shipped)) {
      const view = { ...invoices(fields.map((field) => ({ field }))), id: `${query}.test`, query };
      expect(codes(validateView(view, catalog)), query).toEqual([]);
    }
  });
});
