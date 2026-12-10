import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, QueryMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { recurringJournalListView, recurringJournalView } from '../test/recurringJournalFixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import { listCreateAction } from './listCreate';

// Spec docs/specs/recurring-journal-ui.md RJ1-RJ4, RJ70 and RJ71 (#366) on the list screen, with the REAL generated
// journal.recurring-list query (contracts/ui-metadata.json) and the shipped list view: code order by default, a search
// box (code and description), rows that open the template record, and New recurring journal only for a person who may
// run journal.create-recurring. The rows and their order are always the server's (list-usability LU54).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function templateList(): QueryMeta {
  const q = catalog.queries.find((x) => x.name === 'journal.recurring-list');
  if (!q) throw new Error(`the real metadata has no query journal.recurring-list (spec recurring-journal-ui RJ1); it has ${catalog.queries.map((x) => x.name).join(', ')}`);
  return q;
}

const row = (code: string, description: string, total: string, reverseNextDay = false) => ({ id: code, code, description, total, reverseNextDay });

/** RJ2: the examples in code order. */
const ROWS = [
  row('DEPR', 'Depreciation of equipment', '120.00'),
  row('INS', 'Insurance', '80.00', true),
  row('LOAN-INT', 'Loan interest accrual', '25.50', true),
  row('PARENT', 'Parent company recharge', '500.00'),
  row('PARKING', 'Parking spaces', '60.00'),
  row('RENT', 'Office rent', '500.00'),
];

type Client = ReturnType<typeof fakeClient>;
const sent = (client: Client) => client.queryPage.mock.calls.map((c) => ({ ...(c[2] ?? {}) }));

function render(locale: Locale = 'en') {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (_name, _company, params) => ({
    rows: params?.q ? ROWS.filter((r) => `${r.code} ${r.description}`.toLowerCase().split(/[\s-]+/).some((w) => w.startsWith(String(params.q).toLowerCase()))) : ROWS,
    nextAfter: null,
  }));
  const query = templateList();
  const rowHref = (r: Record<string, unknown>) => `/records/${encodeURIComponent(query.entity)}/${encodeURIComponent(String(r['id']))}`;
  const utils = renderIn(
    <GridViewRenderer query={query} view={recurringJournalListView} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} rowHref={rowHref} />,
    locale,
  );
  return { client, ...utils };
}

describe('RJ70: the Recurring journals list screen', () => {
  it('asks journal.recurring-list in code order and shows code, description, total and reverse next day; RENT opens its record', async () => {
    // [SCENARIO] RJ2, RJ70
    const { client } = render();

    const link = await screen.findByRole('link', { name: 'RENT' });
    expect(link.getAttribute('href')).toBe('/records/recurring-journal/RENT');
    expect(client.queryPage.mock.calls[0]![0]).toBe('journal.recurring-list');
    expect(sent(client)[0]!['sort'], 'the default order is sent as no sort at all (LU52)').toBeUndefined();

    const grid = screen.getByRole('grid');
    const headers = within(grid).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Code', 'Description', 'Total', 'Reverse next day']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
    expect(screen.getByRole('columnheader', { name: /Code/ })).toHaveAttribute('aria-sort', 'ascending');
    const rentRow = link.closest('tr')!;
    expect(within(rentRow).getByText('Office rent')).toBeInTheDocument();
    expect(within(rentRow).getByText('500.00')).toBeInTheDocument();
  });

  it('has a search box that asks the server with q', async () => {
    // [SCENARIO] RJ3: the server searches code and description; the screen only sends q.
    const { user, client } = render();
    await screen.findByRole('link', { name: 'RENT' });

    await user.type(screen.getByRole('searchbox'), 'par');

    await waitFor(() => expect(sent(client).at(-1)).toMatchObject({ q: 'par' }));
    await waitFor(() => expect(screen.queryByRole('link', { name: 'RENT' })).not.toBeInTheDocument());
    expect(screen.getByRole('link', { name: 'PARENT' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'PARKING' })).toBeInTheDocument();
  });

  it('Estonian: Kood, Kirjeldus, Kokku, Tühista järgmisel päeval', async () => {
    // [SCENARIO] RJ73
    render('et');
    await screen.findByRole('link', { name: 'RENT' });

    const headers = within(screen.getByRole('grid')).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Kood', 'Kirjeldus', 'Kokku', 'Tühista järgmisel päeval']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
  });
});

describe('RJ71: New recurring journal follows what the person may run', () => {
  it('offers New recurring journal (/views/journal.recurring) when journal.create-recurring is permitted, nothing when it is not', () => {
    // [SCENARIO] RJ71 (ui-permissions U69)
    const views = [recurringJournalListView, recurringJournalView];

    const offered = listCreateAction(recurringJournalListView, views, catalog, [], (name) => name === 'journal.create-recurring');
    const refused = listCreateAction(recurringJournalListView, views, catalog, [], (name) => name !== 'journal.create-recurring');

    expect(offered).toMatchObject({ command: 'journal.create-recurring', to: '/views/journal.recurring', label: { en: 'New recurring journal', et: 'Uus korduv kanne' } });
    expect(refused).toBeUndefined();
  });
});
