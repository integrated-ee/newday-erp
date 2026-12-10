import type { ViewDefinition, ViewNavSection } from '../views/viewDefinition';
import { navigationSections, navPath } from './navigation';

// docs/specs/reports-and-navigation-ui.md RN64 (#365): the sidebar's order is data. Sections by their `order`, entries
// by `navOrder`, never by which module registered first; page views are entries that link to their page; a view the
// person may not see is left out, and so is a section left empty. Amends ui-polish open question 9.

const section = (id: string, en: string, order?: number): ViewNavSection => ({ id, title: { en, et: en }, ...(order !== undefined ? { order } : {}) });
const SALES = section('sales', 'Sales', 10);
const PURCHASES = section('purchases', 'Purchases', 20);
const FINANCE = section('finance', 'Finance', 30);
const SETUP = section('setup', 'Setup', 90);

function grid(id: string, extra: Partial<ViewDefinition> = {}): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { en: id, et: id }, query: id, ...extra };
}

const reportsPage: ViewDefinition = {
  id: 'reporting.reports',
  version: 1,
  kind: 'page',
  title: { en: 'Reports', et: 'Aruanded' },
  page: 'reports',
  section: FINANCE,
  navOrder: 40,
  scope: 'reporting.read',
};

const ids = (sections: ReturnType<typeof navigationSections>) => sections.map((s) => [s.id, s.views.map((v) => v.id)]);

describe('navigationSections orders by data (RN64)', () => {
  it('sections by order and entries by navOrder, whatever the registration order', () => {
    const views = [
      grid('number-series.list', { section: SETUP, navOrder: 70, scope: 'setup.admin' }),
      grid('currency.list', { section: FINANCE, navOrder: 50 }),
      grid('sales.invoice-list', { section: SALES, navOrder: 30 }),
      grid('account.list', { section: FINANCE, navOrder: 10 }),
      reportsPage,
      grid('vendor.list', { section: PURCHASES, navOrder: 10 }),
      grid('customer.list', { section: SALES, navOrder: 10 }),
      grid('open-item.list', { section: FINANCE, navOrder: 30 }),
      grid('customer-posting-group.list', { section: SETUP, navOrder: 10, scope: 'setup.admin' }),
    ];

    expect(ids(navigationSections(views, ['setup.admin', 'reporting.read']))).toEqual([
      ['sales', ['customer.list', 'sales.invoice-list']],
      ['purchases', ['vendor.list']],
      ['finance', ['account.list', 'open-item.list', 'reporting.reports', 'currency.list']],
      ['setup', ['customer-posting-group.list', 'number-series.list']],
    ]);
  });

  it('any permutation of the same views gives the same sidebar (property)', () => {
    const views = [
      grid('a', { section: SALES, navOrder: 20 }),
      grid('b', { section: SALES, navOrder: 10 }),
      grid('c', { section: FINANCE, navOrder: 10 }),
      reportsPage,
      grid('d', { section: SETUP, navOrder: 5 }),
      grid('e', { section: PURCHASES, navOrder: 1 }),
    ];
    const expected = ids(navigationSections(views, ['reporting.read']));
    expect(expected.map(([id]) => id)).toEqual(['sales', 'purchases', 'finance', 'setup']);

    // Deterministic pseudo-random permutations (a fixed seed, so a failure reproduces).
    let seed = 365;
    const random = () => ((seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648);
    for (let round = 0; round < 50; round++) {
      const shuffled = [...views];
      for (let i = shuffled.length - 1; i > 0; i--) {
        const j = Math.floor(random() * (i + 1));
        [shuffled[i], shuffled[j]] = [shuffled[j]!, shuffled[i]!];
      }
      expect(ids(navigationSections(shuffled, ['reporting.read']))).toEqual(expected);
    }
  });

  it('views without a section first (untitled); a section without order after those with one; ties by first view', () => {
    const partner = section('partner', 'Partner');
    const other = section('other', 'Other');
    const views = [
      grid('p1', { section: partner }),
      grid('x1', { section: other }),
      grid('s1', { section: SALES, navOrder: 10 }),
      grid('loose'),
      grid('f1', { section: { ...FINANCE, order: 10 }, navOrder: 10 }),
    ];

    const sections = navigationSections(views, []);

    expect(ids(sections)).toEqual([
      ['main', ['loose']],
      ['sales', ['s1']],
      ['finance', ['f1']],
      ['partner', ['p1']],
      ['other', ['x1']],
    ]);
    expect(sections[0]!.title).toBeNull();
  });

  it('inside a section, views without navOrder come last in their order', () => {
    const views = [grid('late-1', { section: SALES }), grid('second', { section: SALES, navOrder: 20 }), grid('late-2', { section: SALES }), grid('first', { section: SALES, navOrder: 10 })];

    expect(ids(navigationSections(views, []))).toEqual([['sales', ['first', 'second', 'late-1', 'late-2']]]);
  });

  it('a page view is an entry; a form view never is; a page the person may not open is left out', () => {
    const form: ViewDefinition = { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' };
    const views = [grid('account.list', { section: FINANCE, navOrder: 10 }), reportsPage, form];

    expect(ids(navigationSections(views, ['reporting.read']))).toEqual([['finance', ['account.list', 'reporting.reports']]]);
    expect(ids(navigationSections(views, []))).toEqual([['finance', ['account.list']]]);
    expect(navigationSections([reportsPage], [])).toEqual([]);
  });
});

describe('navPath (RN64)', () => {
  it('a grid view links to its list, a page view to its page', () => {
    expect(navPath(grid('sales.invoice-list'))).toBe('/views/sales.invoice-list');
    expect(navPath(grid('odd id/x'))).toBe('/views/odd%20id%2Fx');
    expect(navPath(reportsPage)).toBe('/reports');
  });
});
