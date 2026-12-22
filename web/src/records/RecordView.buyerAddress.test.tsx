import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, RecordData } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/invoice-logo-and-address.md BA31 (#503) on the REAL generated metadata: the invoice and credit memo
// records show the customer's second address line and region, as posted, with the other address fields.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];

/** SI-1 of BA8: every address value of the buyer, as the record reads them from the posted snapshot. */
const posted = {
  customerAddress: 'Main street 5',
  customerStreet2: 'Unit B',
  customerPostalCode: '10117',
  customerCity: 'Riverside, Hill Parish',
  customerRegion: 'North County',
  customerCountryCode: 'XX',
};

const LABELS: Record<Locale, Record<keyof typeof posted, string>> = {
  en: {
    customerAddress: 'Customer address',
    customerStreet2: 'Customer address line 2',
    customerPostalCode: 'Customer postal code',
    customerCity: 'Customer city',
    customerRegion: 'Customer region',
    customerCountryCode: 'Customer country',
  },
  et: {
    customerAddress: 'Kliendi aadress',
    customerStreet2: 'Kliendi aadressi 2. rida',
    customerPostalCode: 'Kliendi postiindeks',
    customerCity: 'Kliendi linn',
    customerRegion: 'Kliendi maakond',
    customerCountryCode: 'Kliendi riik',
  },
};

async function show(entity: string, locale: Locale, address: Record<string, string | null>) {
  const meta = records.find((r) => r.entity === entity);
  if (!meta) throw new Error(`the real metadata has no record ${entity}`);
  const data: RecordData = {
    id: 'DOC-1',
    entity,
    stream: `${entity}/DOC-1`,
    version: 1,
    values: { number: 'DOC-1', customer: { id: 'party-1', label: 'Acme Ltd' }, currency: 'EUR', lines: [], ...address },
  };
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <RecordView
      meta={meta}
      id="DOC-1"
      client={client}
      companyId="co-1"
      records={records}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-11-10"
    />,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: 'DOC-1' });
}

/** The term with this text; the test fails when the record does not show it exactly once. */
function term(text: string): HTMLElement {
  const terms = screen.getAllByRole('term').filter((t) => t.textContent?.trim() === text);
  expect(terms, `the record must show "${text}" once`).toHaveLength(1);
  return terms[0]!;
}

const documents = [
  ['sales-invoice', 'en'],
  ['sales-invoice', 'et'],
  ['sales-credit-memo', 'en'],
  ['sales-credit-memo', 'et'],
] as const;

describe('BA31 the buyer’s address on the invoice and credit memo records', () => {
  it.each(documents)('%s (%s) shows the second address line and the region with the other address fields', async (entity, locale) => {
    await show(entity, locale, posted);

    const list = term(LABELS[locale].customerAddress).closest('dl');
    for (const [name, value] of Object.entries(posted)) {
      const shown = term(LABELS[locale][name as keyof typeof posted]);
      expect(shown.nextElementSibling?.textContent?.trim(), name).toBe(value);
      expect(shown.closest('dl'), `${name} stands in the same list as the address`).toBe(list);
    }
  });

  it.each(['sales-invoice', 'sales-credit-memo'])('%s posted before this change shows "—" for both', async (entity) => {
    // BA16's SI-0: the stored snapshot has neither value; the customer's current ones are never shown instead.
    await show(entity, 'en', { ...posted, customerStreet2: null, customerRegion: null });

    expect(term('Customer address line 2').nextElementSibling?.textContent?.trim()).toBe('—');
    expect(term('Customer region').nextElementSibling?.textContent?.trim()).toBe('—');
  });
});
