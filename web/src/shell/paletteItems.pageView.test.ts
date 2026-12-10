import type { ViewDefinition } from '../views/viewDefinition';
import { paletteEntries } from './paletteItems';
import { searchPalette } from './paletteSearch';

// docs/specs/reports-and-navigation-ui.md RN72 (#365): the Reports page view is in Ctrl+K like any list, found by its
// title and keywords in both languages, opening /reports; a person without reporting.read is not offered it.

const reportsPage: ViewDefinition = {
  id: 'reporting.reports',
  version: 1,
  kind: 'page',
  title: { en: 'Reports', et: 'Aruanded' },
  page: 'reports',
  section: { id: 'finance', title: { en: 'Finance', et: 'Finants' }, order: 30 },
  navOrder: 40,
  scope: 'reporting.read',
  keywords: { en: ['report', 'trial balance', 'balance sheet', 'income statement', 'aged'], et: ['aruanne', 'proovibilanss', 'bilanss', 'kasumiaruanne', 'võlgnevused'] },
};

const entries = (scopes: string[]) => paletteEntries({ views: [reportsPage], commands: [], userScopes: scopes, developer: false });

describe('the Reports page in the palette (RN72)', () => {
  it('is an entry that opens /reports', () => {
    const entry = entries(['reporting.read']).find((e) => e.id === 'view:reporting.reports');

    expect(entry).toBeDefined();
    expect(entry!.to).toBe('/reports');
    expect(entry!.label).toEqual({ en: 'Reports', et: 'Aruanded' });
  });

  it.each([
    ['reports', 'en'],
    ['trial balance', 'en'],
    ['aruanded', 'et'],
    ['proovibilanss', 'et'],
  ] as const)('"%s" (%s) finds it', (text, locale) => {
    const found = searchPalette(entries(['reporting.read']), text, locale);

    expect(found.map((e) => e.id)).toContain('view:reporting.reports');
  });

  it('is not offered without reporting.read', () => {
    expect(entries(['customer.write']).map((e) => e.id)).not.toContain('view:reporting.reports');
  });
});
