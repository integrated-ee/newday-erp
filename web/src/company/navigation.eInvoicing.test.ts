import { navPath } from '../shell/navigation';
import { paletteEntries, type PaletteEntry } from '../shell/paletteItems';
import { searchPalette } from '../shell/paletteSearch';
import type { ViewDefinition } from '../views/viewDefinition';

// Spec docs/specs/e-invoice-channel-seams.md ES94 (#84): Ctrl+K "operator" opens /setup/e-invoicing. That the server ships
// this page view is EInvoicingConnectionContractTests in tests/NewDay.Contracts.Tests.

const VIEW: ViewDefinition = {
  id: 'e-invoice.channel',
  version: 1,
  kind: 'page',
  title: { en: 'E-invoicing', et: 'Elektroonilised arved' },
  page: 'e-invoicing',
  section: { id: 'setup', title: { en: 'Setup', et: 'Seadistus' }, order: 90 },
  scope: 'setup.admin',
  keywords: { en: ['operator'], et: ['operaator'] },
};

const entries = (scopes: string[]) => paletteEntries({ views: [VIEW], commands: [], userScopes: scopes, developer: false });

describe('ES94 the e-invoicing setup page', () => {
  it('is at /setup/e-invoicing', () => {
    expect(navPath(VIEW)).toBe('/setup/e-invoicing');
  });

  it.each([
    ['en', 'operator'],
    ['et', 'operaator'],
  ] as const)('is found in the palette (%s)', (locale, text) => {
    expect(searchPalette(entries(['setup.admin']), text, locale).map((e) => (e as PaletteEntry).to)).toEqual(['/setup/e-invoicing']);
  });

  it('is not offered without setup.admin', () => {
    expect(searchPalette(entries(['documents.admin']), 'operator', 'en')).toEqual([]);
  });
});
