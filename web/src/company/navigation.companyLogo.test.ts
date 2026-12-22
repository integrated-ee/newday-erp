import { paletteEntries, type PaletteEntry } from '../shell/paletteItems';
import { searchPalette } from '../shell/paletteSearch';
import { navPath } from '../shell/navigation';
import type { ViewDefinition } from '../views/viewDefinition';

// Spec docs/specs/invoice-logo-and-address.md CL34 (#503): Ctrl+K "logo" opens /setup/company-logo. That the server ships
// this page view is CompanyLogoContractTests in tests/NewDay.Contracts.Tests.

const LOGO_VIEW: ViewDefinition = {
  id: 'documents.company-logo',
  version: 1,
  kind: 'page',
  title: { en: 'Company logo', et: 'Ettevõtte logo' },
  page: 'company-logo',
  section: { id: 'setup', title: { en: 'Setup', et: 'Seadistus' }, order: 90 },
  scope: 'documents.admin',
};

const entries = (scopes: string[]) => paletteEntries({ views: [LOGO_VIEW], commands: [], userScopes: scopes, developer: false });

describe('CL34 the company logo page', () => {
  it('is at /setup/company-logo', () => {
    expect(navPath(LOGO_VIEW)).toBe('/setup/company-logo');
  });

  it.each(['en', 'et'] as const)('"logo" finds it in the palette (%s)', (locale) => {
    const found = searchPalette(entries(['documents.admin']), 'logo', locale);

    expect(found.map((e) => [e.label.en, e.label.et, (e as PaletteEntry).to])).toEqual([['Company logo', 'Ettevõtte logo', '/setup/company-logo']]);
  });

  it('is not offered without documents.admin', () => {
    expect(searchPalette(entries(['documents.write', 'setup.admin']), 'logo', 'en')).toEqual([]);
  });
});
