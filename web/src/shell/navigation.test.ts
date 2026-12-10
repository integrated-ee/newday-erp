import type { QueryMeta } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import { listViewForEntity, navigationSections } from './navigation';

// Spec ui-polish U48 (#249): setup lists live under a Setup section that only users with setup.admin see; U54, U55
// (#250 item 3): a record knows its list, for the breadcrumb, the sidebar highlight and the way back from "This record
// does not exist.".

const setup = { id: 'setup', title: { en: 'Setup', et: 'Seadistus' } };

function grid(id: string, query: string, extra: Partial<ViewDefinition> = {}): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { en: id, et: id }, query, ...extra };
}

const customers = grid('customer.list', 'customer.list');
const invoices = grid('sales.invoice-list', 'sales.invoice-list');
const creditMemos = grid('sales.credit-memo-list', 'sales.credit-memo-list');
const groups = grid('customer-posting-group.list', 'customer-posting-group.list', { section: setup, scope: 'setup.admin' });
const series = grid('number-series.list', 'number-series.list', { section: setup, scope: 'setup.admin' });
const reports = grid('report.list', 'report.list', { section: { id: 'reports', title: { en: 'Reports', et: 'Aruanded' } } });
const invoiceForm: ViewDefinition = { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' };

describe('navigationSections (U48)', () => {
  it('main views first, then each section in the order of its first view; forms are never links', () => {
    const sections = navigationSections([groups, customers, invoiceForm, reports, invoices, series, creditMemos], ['setup.admin']);

    expect(sections.map((s) => s.id)).toEqual(['main', 'setup', 'reports']);
    expect(sections[0]!.title).toBeNull();
    expect(sections[0]!.views.map((v) => v.id)).toEqual(['customer.list', 'sales.invoice-list', 'sales.credit-memo-list']);
    expect(sections[1]!.title).toEqual({ en: 'Setup', et: 'Seadistus' });
    expect(sections[1]!.views.map((v) => v.id)).toEqual(['customer-posting-group.list', 'number-series.list']);
    expect(sections[2]!.views.map((v) => v.id)).toEqual(['report.list']);
  });

  it('a user without setup.admin gets no Setup section at all', () => {
    const sections = navigationSections([customers, groups, series, invoices], ['customer.write', 'sales.post']);

    expect(sections.map((s) => s.id)).toEqual(['main']);
    expect(sections[0]!.views.map((v) => v.id)).toEqual(['customer.list', 'sales.invoice-list']);
  });

  it('a scope hides a main view too, and an empty main section is left out', () => {
    const scopedMain = grid('people.list', 'identity.people', { scope: 'identity.admin' });

    expect(navigationSections([scopedMain, groups], ['setup.admin']).map((s) => s.id)).toEqual(['setup']);
    expect(navigationSections([scopedMain, customers], ['identity.admin'])[0]!.views.map((v) => v.id)).toEqual(['people.list', 'customer.list']);
  });

  it('no views: no sections', () => {
    expect(navigationSections([], [])).toEqual([]);
  });
});

const queries: QueryMeta[] = [
  { name: 'customer.list', label: { en: 'Customers', et: 'Kliendid' }, entity: 'customer', columns: [] },
  { name: 'sales.invoice-list', label: { en: 'Sales invoices', et: 'Müügiarved' }, entity: 'sales-invoice', columns: [] },
  { name: 'sales.credit-memo-list', label: { en: 'Credit memos', et: 'Kreeditarved' }, entity: 'sales-credit-memo', columns: [] },
  { name: 'customer-posting-group.list', label: { en: 'Customer posting groups', et: 'Kliendi konteerimisgrupid' }, entity: 'customer-posting-group', columns: [] },
];

describe('listViewForEntity (U54, U55)', () => {
  it('the grid view whose query lists the entity', () => {
    expect(listViewForEntity('sales-invoice', [customers, invoices, creditMemos], queries)?.id).toBe('sales.invoice-list');
    expect(listViewForEntity('sales-credit-memo', [customers, invoices, creditMemos], queries)?.id).toBe('sales.credit-memo-list');
    expect(listViewForEntity('customer-posting-group', [groups, customers], queries)?.id).toBe('customer-posting-group.list');
  });

  it('a main list wins over a section list of the same entity; then the first in order', () => {
    const setupInvoices = grid('setup.invoices', 'sales.invoice-list', { section: setup });

    expect(listViewForEntity('sales-invoice', [setupInvoices, invoices], queries)?.id).toBe('sales.invoice-list');
  });

  it('null when no list shows the entity, or the view names an unknown query', () => {
    expect(listViewForEntity('open-item', [customers, invoices], queries)).toBeNull();
    expect(listViewForEntity('customer', [grid('broken', 'no.such-query')], queries)).toBeNull();
  });

  it('a form view never counts as the list', () => {
    expect(listViewForEntity('sales-invoice', [invoiceForm], queries)).toBeNull();
  });
});
