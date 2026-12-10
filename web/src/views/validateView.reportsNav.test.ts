import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView, type ViewIssue } from './viewDefinition';

// docs/specs/reports-and-navigation-ui.md RN63 (#365): a page view puts an app page in the navigation. Views are
// untrusted data, so its shape, its page and the new order members are checked before it reaches the sidebar or the
// palette. Runs on the real generated metadata.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

const finance = { id: 'finance', title: { en: 'Finance', et: 'Finants' }, order: 30 };

const reportsPage: Json = {
  id: 'reporting.reports',
  version: 1,
  kind: 'page',
  title: { en: 'Reports', et: 'Aruanded' },
  page: 'reports',
  section: finance,
  navOrder: 40,
  scope: 'reporting.read',
  keywords: { en: ['report', 'trial balance'], et: ['aruanne', 'proovibilanss'] },
};

const accounts: Json = { id: 'account.list', version: 1, kind: 'grid', title: { en: 'Chart of accounts', et: 'Kontoplaan' }, query: 'account.list', section: finance, navOrder: 10 };

describe('validateView: page views (RN63)', () => {
  it('the shipped Reports page view is valid', () => {
    expect(validateView(reportsPage, catalog)).toEqual([]);
  });

  it('a page view without a section is valid too (it sits in the untitled group)', () => {
    const { section: _section, navOrder: _navOrder, ...loose } = reportsPage;

    expect(validateView(loose, catalog)).toEqual([]);
  });

  it('a page the web app does not have is view.unknown-page at page', () => {
    expect(codes(validateView({ ...reportsPage, page: 'ledger' }, catalog))).toEqual(['view.unknown-page @ page']);
  });

  it('a page view must name its page', () => {
    const { page: _page, ...nameless } = reportsPage;

    expect(codes(validateView(nameless, catalog))).toContain('view.invalid-shape @ page');
    expect(codes(validateView({ ...reportsPage, page: '' }, catalog))).toContain('view.invalid-shape @ page');
  });

  it('a page view shows no query, runs no command and has no columns or sections', () => {
    expect(codes(validateView({ ...reportsPage, query: 'account.list' }, catalog))).toContain('view.invalid-shape @ query');
    expect(codes(validateView({ ...reportsPage, command: 'customer.create' }, catalog))).toContain('view.invalid-shape @ command');
    expect(codes(validateView({ ...reportsPage, columns: [{ field: 'no' }] }, catalog))).toContain('view.invalid-shape @ columns');
    expect(codes(validateView({ ...reportsPage, sections: [] }, catalog))).toContain('view.invalid-shape @ sections');
  });

  it('only a page view has a page', () => {
    expect(codes(validateView({ ...accounts, page: 'reports' }, catalog))).toContain('view.invalid-shape @ page');
  });

  it('an unknown kind is still refused', () => {
    expect(codes(validateView({ ...reportsPage, kind: 'dashboard' }, catalog))).toContain('view.invalid-shape @ kind');
  });
});

describe('validateView: section order and navOrder (RN63, RN64)', () => {
  it('a grid view with a section order and a navOrder is valid', () => {
    expect(validateView(accounts, catalog)).toEqual([]);
  });

  it('section.order must be a whole number', () => {
    expect(codes(validateView({ ...accounts, section: { ...finance, order: '30' } }, catalog))).toContain('view.invalid-shape @ section.order');
    expect(codes(validateView({ ...accounts, section: { ...finance, order: 1.5 } }, catalog))).toContain('view.invalid-shape @ section.order');
    expect(codes(validateView({ ...accounts, section: { ...finance, order: Number.NaN } }, catalog))).toContain('view.invalid-shape @ section.order');
  });

  it('navOrder must be a whole number', () => {
    expect(codes(validateView({ ...accounts, navOrder: '10' }, catalog))).toContain('view.invalid-shape @ navOrder');
    expect(codes(validateView({ ...accounts, navOrder: 2.5 }, catalog))).toContain('view.invalid-shape @ navOrder');
    expect(codes(validateView({ ...reportsPage, navOrder: null }, catalog))).toContain('view.invalid-shape @ navOrder');
  });

  it('a form view is not in the navigation: navOrder on a form is refused', () => {
    const form: Json = { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice', navOrder: 10 };

    expect(codes(validateView(form, catalog))).toContain('view.invalid-shape @ navOrder');
  });
});
