import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';
import { validateView } from './validateView';

// Spec ui-polish U39a, U39d (#267) on the REAL settlement.apply-credit-memo contract: the Applies to picker asks the
// open-item lookup with partyOf = the picked credit memo's number, so applying customer C's credit memo never offers
// customer D's invoices; with no credit memo yet it asks nothing and says which field to fill in first. The view is the
// one U39a ships (the server's GET /views); its presence there is proved by the server tests.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function applyCreditMemo(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'settlement.apply-credit-memo');
  if (!c) throw new Error('the real metadata has no command settlement.apply-credit-memo');
  return c;
}

const applyCreditMemoView: ViewDefinition = {
  id: 'settlement.apply-credit-memo',
  version: 1,
  kind: 'form',
  title: { en: 'Apply credit memo', et: 'Seo kreeditarve' },
  command: 'settlement.apply-credit-memo',
  preview: 'journal-lines',
  fieldHints: {
    'applications[].documentNo': { lookupFilter: { partyOf: '$creditMemoNo' } },
  },
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'creditMemoNo' }, { field: 'postingDate' }] },
    { id: 'applications', title: { en: 'Applies to', et: 'Seotud dokumendid' }, columns: 1, fields: [{ field: 'applications' }] },
  ],
};

/** The open items of each credit memo's party except the credit memo, as the server's partyOf lookup answers (U39b). */
const otherItemsOf: Record<string, LookupOption[]> = {
  'SC-2': [
    { id: 'SI-1', label: 'SI-1', detail: 'Acme OÜ 434.00 EUR' },
    { id: 'SI-2', label: 'SI-2', detail: 'Acme OÜ 124.00 EUR' },
  ],
  'SC-9': [{ id: 'SI-3', label: 'SI-3', detail: 'Beta AS 124.00 EUR' }],
};

const everything: LookupOption[] = [
  { id: 'SC-2', label: 'SC-2', detail: 'Acme OÜ -124.00 EUR' },
  { id: 'SC-9', label: 'SC-9', detail: 'Beta AS -124.00 EUR' },
  ...Object.values(otherItemsOf).flat(),
];

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> = {}, locale: Locale = 'en') {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text, _company, filters) => {
    if (entity !== 'open-item') return [];
    const of = filters?.['partyOf'];
    const all = of === undefined ? everything : (otherItemsOf[of] ?? []);
    return all.filter((o) => o.id.toLowerCase().startsWith(text.toLowerCase()));
  });
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={applyCreditMemo()}
      view={applyCreditMemoView}
      initialValues={{ creditMemoNo: { id: 'SC-2', label: 'SC-2' }, postingDate: '2026-11-22' }}
      {...props}
      client={client}
    />,
    locale,
  );
  return { client, ...utils };
}

/** The Applies to picker's calls: open-item lookups that carry a filter (the credit memo picker carries none). */
const appliesToCalls = (client: ReturnType<typeof fakeClient>) =>
  client.lookup.mock.calls.filter(([entity, , , filters]) => entity === 'open-item' && filters !== undefined && Object.keys(filters).length > 0);

describe('U39a: the shipped Apply credit memo form is valid against the real metadata', () => {
  it('validateView accepts it (partyOf names the top-level field creditMemoNo; documentNo has a lookup)', () => {
    expect(validateView(applyCreditMemoView, catalog)).toEqual([]);
  });
});

describe('U39d: the Applies to picker is scoped to the credit memo\'s party', () => {
  it('asks the open-item lookup with partyOf = the picked credit memo\'s number and offers only its party\'s items', async () => {
    const { user, client } = renderForm();
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByRole('option', { name: /SI-1/ })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: /SI-2/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-3/ })).not.toBeInTheDocument();
    await waitFor(() => expect(appliesToCalls(client).length).toBeGreaterThan(0));
    expect(appliesToCalls(client).every(([, , company, filters]) => company === 'co-1' && filters?.['partyOf'] === 'SC-2')).toBe(true);
  });

  it('after another credit memo is picked, the next search asks with its number', async () => {
    const { user, client } = renderForm();
    const memo = screen.getByRole('combobox', { name: /^Credit memo no\./ });
    await user.clear(memo);
    await user.type(memo, 'SC-9');
    await user.click(await screen.findByRole('option', { name: /SC-9/ }));

    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByRole('option', { name: /SI-3/ })).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-1/ })).not.toBeInTheDocument();
    expect(appliesToCalls(client).at(-1)?.[3]).toEqual({ partyOf: 'SC-9' });
  });
});

describe('U39d: no credit memo yet', () => {
  it('asks nothing and says to fill in Credit memo no. first', async () => {
    const { user, client } = renderForm({ initialValues: { postingDate: '2026-11-22' } });
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Document no\./ })[0]!, 'SI');

    expect(await screen.findByText('Fill in Credit memo no. first.')).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /SI-/ })).not.toBeInTheDocument();
    expect(appliesToCalls(client)).toHaveLength(0);
    expect(client.lookup.mock.calls.filter(([entity, text]) => entity === 'open-item' && text === 'SI')).toHaveLength(0);
  });

  it('in Estonian', async () => {
    const { user } = renderForm({ initialValues: { postingDate: '2026-11-22' } }, 'et');
    await user.click(screen.getByRole('button', { name: 'Lisa rida' }));
    await user.type(screen.getAllByRole('combobox', { name: /^Dokumendi nr/ })[0]!, 'SI');

    expect(await screen.findByText('Täida kõigepealt väli Kreeditarve nr.')).toBeInTheDocument();
  });
});
