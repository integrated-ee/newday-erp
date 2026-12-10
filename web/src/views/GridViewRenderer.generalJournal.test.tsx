import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, QueryMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { generalJournalListView } from '../test/generalJournalFixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';

// Spec docs/specs/general-journal-ui.md GJU1-GJU5 and GJU60 (#363) on the list screen, with the REAL generated
// journal.list query (contracts/ui-metadata.json) and the shipped list view: a search box, sortable Number and Posting
// date (newest first by default), the Status and Posting date filters, rows that open the journal record. The rows and
// their order are always the server's (list-usability LU54).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function journalList(): QueryMeta {
  const q = catalog.queries.find((x) => x.name === 'journal.list');
  if (!q) throw new Error(`the real metadata has no query journal.list (spec general-journal-ui GJU1); it has ${catalog.queries.map((x) => x.name).join(', ')}`);
  return q;
}

const row = (n: number, postingDate: string, description: string, status = 'posted', reversedOn: string | null = null) => ({
  id: `GJ-${n}`,
  number: `GJ-${n}`,
  postingDate,
  description,
  total: `${n}00.00`,
  status,
  reverseOn: null,
  reversedOn,
  recurringCode: null,
});

const ROWS = [row(3, '2026-11-30', 'November rent accrual'), row(2, '2026-11-10', 'Bonus accrual', 'reversed', '2026-11-30'), row(1, '2026-10-25', 'October rent accrual')];

type Client = ReturnType<typeof fakeClient>;
const sent = (client: Client) => client.queryPage.mock.calls.map((c) => ({ ...(c[2] ?? {}) }));

function render(locale: Locale = 'en') {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (_name, _company, params) => ({
    rows: params?.status ? ROWS.filter((r) => r.status === params.status) : ROWS,
    nextAfter: null,
  }));
  const query = journalList();
  // As the list page does (LU56): a row's address is its query entity's record, by the row id.
  const rowHref = (r: Record<string, unknown>) => `/records/${encodeURIComponent(query.entity)}/${encodeURIComponent(String(r['id']))}`;
  const utils = renderIn(
    <GridViewRenderer query={query} view={generalJournalListView} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} rowHref={rowHref} />,
    locale,
  );
  return { client, ...utils };
}

describe('GJU60: the General journals list screen', () => {
  it('asks journal.list newest first and shows the view\'s columns; a row number opens /records/general-journal/GJ-3', async () => {
    const { client } = render();

    const link = await screen.findByRole('link', { name: 'GJ-3' });
    expect(link.getAttribute('href')).toBe('/records/general-journal/GJ-3');
    expect(client.queryPage.mock.calls[0]![0]).toBe('journal.list');
    expect(sent(client)[0]!['sort'], 'the default order is sent as no sort at all (LU52)').toBeUndefined();

    const headers = within(screen.getByRole('grid')).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Number', 'Posting date', 'Description', 'Total', 'Status', 'Reverses itself on', 'Reversed on']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
    expect(screen.getByRole('columnheader', { name: /Posting date/ })).toHaveAttribute('aria-sort', 'descending');
  });

  it('has a search box (number and description are searchable) and a Status filter with Posted and Reversed', async () => {
    const { user, client } = render();
    await screen.findByRole('link', { name: 'GJ-3' });

    expect(screen.getByRole('searchbox')).toBeInTheDocument();
    const status = screen.getByRole('combobox', { name: /Status/ });
    expect(within(status).getAllByRole('option').map((o) => o.textContent?.trim())).toEqual(['All', 'Posted', 'Reversed']);

    await user.selectOptions(status, 'Reversed');
    await waitFor(() => expect(sent(client).at(-1)).toMatchObject({ status: 'reversed' }));
    await waitFor(() => expect(screen.queryByRole('link', { name: 'GJ-3' })).not.toBeInTheDocument());
    expect(screen.getByRole('link', { name: 'GJ-2' })).toBeInTheDocument();
  });

  it('Estonian: Pearaamatu kanded columns and Storneeritud', async () => {
    render('et');
    await screen.findByRole('link', { name: 'GJ-3' });

    const headers = within(screen.getByRole('grid')).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const header of ['Kande kuupäev', 'Kirjeldus', 'Kokku', 'Olek', 'Tühistub kuupäeval', 'Storneeritud kuupäeval']) {
      expect(headers.some((h) => h.startsWith(header)), `${header} in ${headers.join(' | ')}`).toBe(true);
    }
    expect(screen.getAllByText('Storneeritud').length).toBeGreaterThan(0);
  });
});
