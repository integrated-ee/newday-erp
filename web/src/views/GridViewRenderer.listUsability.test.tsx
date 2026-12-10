import { useState } from 'react';
import { screen, waitFor, within } from '@testing-library/react';
import type { QueryMeta } from '../contracts/types';
import { deferred, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { ListParams } from './listParams';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/slice-4/list-usability.md LU50-LU60, LU63 (#245) in the list renderer: a search box, sortable headers and
// the view's filters, all answered by the server (the rows are never filtered or sorted in the browser), in both
// languages. The renderer sends the list's parameters as the third argument of queryPage: q, sort and the filters.

const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'number', type: 'text', required: true, label: { en: 'Number', et: 'Number' } },
    { name: 'customerId', type: 'text', required: true, label: { en: 'Customer id', et: 'Kliendi id' }, hints: { hidden: true } },
    { name: 'customerName', type: 'text', required: true, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
    { name: 'total', type: 'money', required: true, label: { en: 'Total', et: 'Kokku' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'posted', label: { en: 'Posted', et: 'Kinnitatud' } },
        { value: 'credited', label: { en: 'Credited', et: 'Krediteeritud' } },
      ],
    },
  ],
  filters: ['customerId', 'status'],
  ranges: ['postingDate'],
  search: ['number', 'customerName'],
  sortable: ['number', 'customerName', 'postingDate'],
  defaultSort: '-postingDate',
};

const view: ViewDefinition = {
  id: 'sales.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Sales invoices', et: 'Müügiarved' },
  query: 'sales.invoice-list',
  columns: [{ field: 'number' }, { field: 'customerName' }, { field: 'postingDate' }, { field: 'total' }, { field: 'status' }],
  filters: [{ field: 'status' }, { field: 'postingDate' }],
};

const row = (n: number, customer: string, status = 'posted') => ({
  id: `SI-${n}`,
  number: `SI-${n}`,
  customerId: customer === 'Põhja Puit OÜ' ? 'cust-1' : 'cust-2',
  customerName: customer,
  postingDate: `2026-11-0${n}`,
  total: `${n}0.00`,
  currency: 'EUR',
  status,
});

const ALL = [row(3, 'Põhja Puit OÜ'), row(2, 'Aknad ja Uksed AS', 'credited'), row(1, 'Põhja Puit OÜ')];

/** The server: answers by the parameters it is given (only what the tests need), never from the browser's rows. */
function serverClient() {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (_name, _company, params) => {
    const p = params ?? {};
    let rows = ALL;
    if (p.q) rows = rows.filter((r) => r.customerName.toLowerCase().split(' ').some((w) => w.startsWith(p.q!.toLowerCase())) || r.number.toLowerCase().startsWith(p.q!.toLowerCase()));
    if (p.status) rows = rows.filter((r) => r.status === p.status);
    if (p.sort === 'customerName') rows = [...rows].sort((a, b) => a.customerName.localeCompare(b.customerName));
    return { rows, nextAfter: null };
  });
  return client;
}

type Client = ReturnType<typeof fakeClient>;

/** The parameters (third argument) of every list request, `{}` for none. */
const sent = (client: Client) => client.queryPage.mock.calls.map((c) => ({ ...(c[2] ?? {}) }));
const lastSent = (client: Client) => sent(client).at(-1)!;

const dataRows = () => within(screen.getByRole('grid')).getAllByRole('row').slice(1).filter((r) => within(r).queryAllByRole('gridcell').length > 1);
const shownNumbers = () => dataRows().map((r) => within(r).getAllByRole('gridcell')[0]!.textContent?.trim());

function render(options: { locale?: 'en' | 'et'; client?: Client; query?: QueryMeta; viewDef?: ViewDefinition; params?: ListParams; onParamsChange?: (p: ListParams) => void } = {}) {
  const client = options.client ?? serverClient();
  const utils = renderIn(
    <GridViewRenderer
      query={options.query ?? invoiceList}
      view={options.viewDef ?? view}
      client={client}
      companyId="co-1"
      currency="EUR"
      onOpen={vi.fn()}
      {...(options.params ? { params: options.params } : {})}
      {...(options.onParamsChange ? { onParamsChange: options.onParamsChange } : {})}
    />,
    options.locale ?? 'en',
  );
  return { ...utils, client };
}

describe('GridViewRenderer: search (LU50)', () => {
  it('asks the server once with q after a pause, not once per key, and shows its answer', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'puit');

    await waitFor(() => expect(lastSent(client)).toEqual({ q: 'puit' }));
    expect(sent(client).filter((p) => p.q !== undefined).map((p) => p.q)).toEqual(['puit']);
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-3', 'SI-1']));
  });

  it('clearing the box asks again without q', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');
    const box = screen.getByRole('searchbox', { name: 'Search' });
    await user.type(box, 'aknad');
    await waitFor(() => expect(lastSent(client)).toEqual({ q: 'aknad' }));

    await user.clear(box);

    await waitFor(() => expect(lastSent(client)).toEqual({}));
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-3', 'SI-2', 'SI-1']));
  });

  it('a list whose query searches nothing has no search box', async () => {
    render({ query: { ...invoiceList, search: [] } });
    await screen.findByText('SI-3');

    expect(screen.queryByRole('searchbox')).not.toBeInTheDocument();
  });

  it('Estonian: the search box is "Otsi"', async () => {
    render({ locale: 'et' });
    await screen.findByText('SI-3');

    expect(screen.getByRole('searchbox', { name: 'Otsi' })).toBeInTheDocument();
  });
});

describe('GridViewRenderer: sortable headers (LU51, LU52)', () => {
  const header = (name: RegExp) => screen.getByRole('columnheader', { name });

  it('shows the default order on Posting date and makes only the sortable headers buttons', async () => {
    render();
    await screen.findByText('SI-3');

    expect(header(/^Posting date/)).toHaveAttribute('aria-sort', 'descending');
    expect(within(header(/^Posting date/)).getByRole('button', { name: /^Posting date/ })).toBeInTheDocument();
    expect(within(header(/^Customer/)).getByRole('button', { name: /^Customer/ })).toBeInTheDocument();
    expect(within(header(/^Number/)).getByRole('button', { name: /^Number/ })).toBeInTheDocument();
    for (const plain of [/^Total/, /^Status/]) {
      expect(within(header(plain)).queryByRole('button')).not.toBeInTheDocument();
      expect(header(plain)).not.toHaveAttribute('aria-sort');
    }
    expect(header(/^Customer/)).not.toHaveAttribute('aria-sort', 'ascending');
    expect(header(/^Customer/)).not.toHaveAttribute('aria-sort', 'descending');
  });

  it('clicking a header sorts ascending, again descending; the default order is sent as no sort at all', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');
    const button = (name: RegExp) => within(header(name)).getByRole('button', { name });

    await user.click(button(/^Customer/));
    await waitFor(() => expect(lastSent(client)).toEqual({ sort: 'customerName' }));
    expect(header(/^Customer/)).toHaveAttribute('aria-sort', 'ascending');
    expect(['none', null]).toContain(header(/^Posting date/).getAttribute('aria-sort'));
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-2', 'SI-3', 'SI-1']));

    await user.click(button(/^Customer/));
    await waitFor(() => expect(lastSent(client)).toEqual({ sort: '-customerName' }));
    expect(header(/^Customer/)).toHaveAttribute('aria-sort', 'descending');

    await user.click(button(/^Posting date/));
    await waitFor(() => expect(lastSent(client)).toEqual({ sort: 'postingDate' }));
    expect(header(/^Posting date/)).toHaveAttribute('aria-sort', 'ascending');

    await user.click(button(/^Posting date/));
    await waitFor(() => expect(header(/^Posting date/)).toHaveAttribute('aria-sort', 'descending'));
    expect(lastSent(client)).toEqual({});
  });
});

describe('GridViewRenderer: the view\'s filters (LU53, LU55)', () => {
  it('offers Status as All / Posted / Credited and sends status=credited; All removes it', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');
    const status = screen.getByRole('combobox', { name: 'Status' });

    expect(within(status).getAllByRole('option').map((o) => o.textContent)).toEqual(['All', 'Posted', 'Credited']);
    await user.selectOptions(status, 'Credited');
    await waitFor(() => expect(lastSent(client)).toEqual({ status: 'credited' }));
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-2']));

    await user.selectOptions(status, 'All');
    await waitFor(() => expect(lastSent(client)).toEqual({}));
  });

  it('sends a posting date range as ISO From and To', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');
    const range = screen.getByRole('group', { name: 'Posting date' });

    await user.type(within(range).getByLabelText('From'), '2026-11-01');
    await user.tab();
    await waitFor(() => expect(lastSent(client)).toEqual({ postingDateFrom: '2026-11-01' }));
    await user.type(within(range).getByLabelText('To'), '2026-11-30');
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ postingDateFrom: '2026-11-01', postingDateTo: '2026-11-30' }));
  });

  it('says "No rows match" when a search or filter finds nothing, and Clear filters empties them but keeps the sort', async () => {
    const { user, client } = render();
    await screen.findByText('SI-3');
    expect(screen.queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument();
    await user.click(within(screen.getByRole('columnheader', { name: /^Customer/ })).getByRole('button'));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Credited');
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'zzz');

    expect(await screen.findByText('No rows match the search or filters.')).toBeInTheDocument();
    expect(screen.queryByText('No rows.')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Clear filters' }));

    await waitFor(() => expect(lastSent(client)).toEqual({ sort: 'customerName' }));
    expect(screen.getByRole('searchbox', { name: 'Search' })).toHaveValue('');
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('');
    expect(screen.queryByRole('button', { name: 'Clear filters' })).not.toBeInTheDocument();
  });

  it('an empty list without search or filters still says "No rows."', async () => {
    const client = fakeClient();
    client.queryPage.mockResolvedValue({ rows: [], nextAfter: null });
    render({ client });

    expect(await screen.findByText('No rows.')).toBeInTheDocument();
    expect(screen.queryByText('No rows match the search or filters.')).not.toBeInTheDocument();
  });

  it('Estonian: Olek with Kõik, Kande kuupäev with Alates and Kuni, Tühjenda filtrid and the no-match text', async () => {
    const { user } = render({ locale: 'et' });
    await screen.findByText('SI-3');
    const status = screen.getByRole('combobox', { name: 'Olek' });
    expect(within(status).getAllByRole('option').map((o) => o.textContent)).toEqual(['Kõik', 'Kinnitatud', 'Krediteeritud']);
    const range = screen.getByRole('group', { name: 'Kande kuupäev' });
    expect(within(range).getByLabelText('Alates')).toBeInTheDocument();
    expect(within(range).getByLabelText('Kuni')).toBeInTheDocument();

    await user.type(screen.getByRole('searchbox', { name: 'Otsi' }), 'zzz');

    expect(await screen.findByText('Otsingule või filtritele vastavaid ridu pole.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Tühjenda filtrid' })).toBeInTheDocument();
  });
});

describe('GridViewRenderer: a change starts at page 1 and late answers never win (LU54)', () => {
  it('after "Show more", a new search asks without after and shows only its own rows', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_n, _c, params, after) => {
      if (params?.q === 'aknad') return { rows: [row(2, 'Aknad ja Uksed AS')], nextAfter: null };
      return after === undefined ? { rows: [row(3, 'Põhja Puit OÜ')], nextAfter: 'c1' } : { rows: [row(1, 'Põhja Puit OÜ')], nextAfter: null };
    });
    const { user } = render({ client });
    await screen.findByText('SI-3');
    await user.click(screen.getByRole('button', { name: 'Show more' }));
    await screen.findByText('SI-1');

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'aknad');

    await waitFor(() => expect(shownNumbers()).toEqual(['SI-2']));
    const searchCall = client.queryPage.mock.calls.find((c) => c[2]?.q === 'aknad')!;
    expect(searchCall[3]).toBeUndefined();
  });

  it('an answer to an earlier request that arrives late never replaces the later one', async () => {
    const client = fakeClient();
    const first = deferred<{ rows: Record<string, unknown>[]; nextAfter: string | null }>();
    client.queryPage.mockImplementation(async (_n, _c, params) => (params?.q === 'aknad' ? { rows: [row(2, 'Aknad ja Uksed AS')], nextAfter: null } : first.promise));
    const { user } = render({ client });

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'aknad');
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-2']));
    first.resolve({ rows: ALL, nextAfter: null });
    await new Promise((r) => setTimeout(r, 50));

    expect(shownNumbers()).toEqual(['SI-2']);
  });
});

describe('GridViewRenderer: the title once (LU58)', () => {
  it('shows the title only as the heading, and the table is named by it', async () => {
    render();
    await screen.findByText('SI-3');

    const heading = screen.getByRole('heading', { level: 1, name: 'Sales invoices' });
    expect(screen.getAllByText('Sales invoices')).toHaveLength(1);
    expect(screen.getByRole('grid', { name: 'Sales invoices' })).toHaveAttribute('aria-labelledby', heading.id);
    expect(heading.id).not.toBe('');
  });
});

describe('GridViewRenderer: parameters given by the page (LU59, LU60)', () => {
  it('opens with the given search, sort and filters set and asks for exactly those', async () => {
    const { client } = render({ params: { q: 'puit', sort: 'customerName', status: 'credited', postingDateFrom: '2026-11-01' }, onParamsChange: vi.fn() });

    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());
    expect(sent(client)[0]).toEqual({ q: 'puit', sort: 'customerName', status: 'credited', postingDateFrom: '2026-11-01' });
    expect(screen.getByRole('searchbox', { name: 'Search' })).toHaveValue('puit');
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('credited');
    expect(within(screen.getByRole('group', { name: 'Posting date' })).getByLabelText('From')).toHaveValue('2026-11-01');
    expect(screen.getByRole('columnheader', { name: /^Customer/ })).toHaveAttribute('aria-sort', 'ascending');
  });

  it('reports each change to the page with the whole new state', async () => {
    const changes: ListParams[] = [];
    function Page() {
      const [params, setParams] = useState<ListParams>({ status: 'posted' });
      return (
        <GridViewRenderer
          query={invoiceList}
          view={view}
          client={serverClient()}
          companyId="co-1"
          currency="EUR"
          params={params}
          onParamsChange={(p) => {
            changes.push(p);
            setParams(p);
          }}
        />
      );
    }
    const { user } = renderIn(<Page />, 'en');
    await screen.findByText('SI-3');

    await user.click(within(screen.getByRole('columnheader', { name: /^Number/ })).getByRole('button'));
    await waitFor(() => expect(changes.at(-1)).toEqual({ status: 'posted', sort: 'number' }));
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'si');

    await waitFor(() => expect(changes.at(-1)).toEqual({ status: 'posted', sort: 'number', q: 'si' }));
  });
});

describe('GridViewRenderer: superseded requests, failures and partial pages (LU65, LU68, LU69)', () => {
  it('aborts a request that a newer search supersedes, and not the newer one', async () => {
    const client = fakeClient();
    const never = deferred<{ rows: Record<string, unknown>[]; nextAfter: string | null }>();
    client.queryPage.mockImplementation(async (_n, _c, params) => (params?.q === 'aknad' ? { rows: [row(2, 'Aknad ja Uksed AS')], nextAfter: null } : never.promise));
    const { user } = render({ client });

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'aknad');
    await waitFor(() => expect(shownNumbers()).toEqual(['SI-2']));

    const first = client.queryPage.mock.calls[0]![4];
    const last = client.queryPage.mock.calls.at(-1)![4];
    expect(first).toBeInstanceOf(AbortSignal);
    expect(first!.aborted).toBe(true);
    expect(last).toBeInstanceOf(AbortSignal);
    expect(last!.aborted).toBe(false);
  });

  it('a failed request for new filters clears the old rows instead of showing them under the new filters', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_n, _c, params) => {
      if (params?.status === 'credited') throw new Error('network');
      return { rows: ALL, nextAfter: null };
    });
    const { user } = render({ client });
    await screen.findByText('SI-3');

    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Credited');

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the rows.');
    expect(screen.queryByText('SI-3')).not.toBeInTheDocument();
    expect(screen.queryByText('SI-1')).not.toBeInTheDocument();
  });

  it('a page that ended at the scan budget offers "Search further", and only the end of the list says "No rows match"', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_n, _c, params, after) => {
      if (params?.q !== 'zz') return { rows: ALL, nextAfter: null };
      return after === undefined ? { rows: [], nextAfter: 'scan-1' } : { rows: [], nextAfter: null };
    });
    const { user } = render({ client });
    await screen.findByText('SI-3');

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'zz');

    const further = await screen.findByRole('button', { name: 'Search further' });
    expect(screen.queryByText('No rows match the search or filters.')).not.toBeInTheDocument();
    await user.click(further);

    await waitFor(() => expect(client.queryPage.mock.calls.some((c) => c[2]?.q === 'zz' && c[3] === 'scan-1')).toBe(true));
    expect(await screen.findByText('No rows match the search or filters.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Search further' })).not.toBeInTheDocument();
  });

  it('Estonian: "Otsi edasi"', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_n, _c, params) => (params?.q === 'zz' ? { rows: [], nextAfter: 'scan-1' } : { rows: ALL, nextAfter: null }));
    const { user } = render({ client, locale: 'et' });
    await screen.findByText('SI-3');

    await user.type(screen.getByRole('searchbox', { name: 'Otsi' }), 'zz');

    expect(await screen.findByRole('button', { name: 'Otsi edasi' })).toBeInTheDocument();
  });
});
