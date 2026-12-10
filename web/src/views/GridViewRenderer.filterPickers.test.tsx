import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { useState } from 'react';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { QueryMeta } from '../contracts/types';
import { deferred, fakeClient } from '../test/fixtures';
import { AKNAD, MARI, PUIT, invoiceList, invoiceRow, invoiceView, searchCustomers } from '../test/filterPickerFixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { ListParams } from './listParams';
import type { ViewDefinition } from './viewDefinition';
import type { LookupOption } from '../widgets/types';

// docs/specs/filter-pickers.md section 4 and FP50 (#367): the list filter bar shows a reference filter as a picker over
// its lookup. Choosing a record filters the list and puts its id (never its name) in the parameters the page writes to
// the address; a reload shows the name again from the lookup; the picker combines with the other filters, the search and
// the sort. The renderer sends the list's parameters as the third argument of queryPage.

type Client = ReturnType<typeof fakeClient>;

const ROWS = [invoiceRow('SI-1', PUIT), invoiceRow('SI-2', AKNAD, 'credited'), invoiceRow('SI-3', PUIT), invoiceRow('SI-4', MARI)];

function listClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (_entity, text) => searchCustomers(text));
  // The server's answer: the rows that satisfy the customer and status filters.
  client.queryPage.mockImplementation(async (_name, _company, filter) => ({
    rows: ROWS.filter((r) => (!filter?.customerId || r.customerId === filter.customerId) && (!filter?.status || r.status === filter.status)),
    nextAfter: null,
  }));
  return client;
}

const lastSent = (c: Client) => ({ ...(c.queryPage.mock.calls.at(-1)?.[2] ?? {}) });
const lastAfter = (c: Client) => c.queryPage.mock.calls.at(-1)?.[3];
/** The numbers in the list, top to bottom: the first cell of each body row. */
const numbers = () => screen.queryAllByRole('row').slice(1).map((r) => r.querySelector('td')?.textContent?.trim() ?? '');
const picker = (name: RegExp | string = /^Customer$/) => screen.getByRole('combobox', { name });

/** The bar shows exactly these comboboxes (selects and pickers), in this order. */
function expectComboboxes(names: string[]) {
  const all = screen.getAllByRole('combobox');
  expect(all).toHaveLength(names.length);
  expect(names.map((name) => all.indexOf(screen.getByRole('combobox', { name })))).toEqual(names.map((_, i) => i));
}

/** The page holds the parameters (the address, in the app): a controlled renderer that writes what it is told. */
function Page({ client, initial = {}, onParams, query = invoiceList, view = invoiceView }: { client: Client; initial?: ListParams; onParams: (p: ListParams) => void; query?: QueryMeta; view?: ViewDefinition }) {
  const [params, setParams] = useState<ListParams>(initial);
  return (
    <GridViewRenderer
      query={query}
      view={view}
      client={client}
      companyId="co-1"
      currency="EUR"
      onOpen={vi.fn()}
      params={params}
      onParamsChange={(p) => {
        onParams(p);
        setParams(p);
      }}
    />
  );
}

function render(initial: ListParams = {}, client = listClient(), locale: 'en' | 'et' = 'en') {
  const onParams = vi.fn<(p: ListParams) => void>();
  const utils = renderIn(<Page client={client} initial={initial} onParams={onParams} />, locale);
  return { ...utils, client, onParams };
}

async function pick(user: ReturnType<typeof renderIn>['user'], text: string, option: RegExp, name: RegExp | string = /^Customer$/) {
  await user.type(picker(name), text);
  await user.click(await screen.findByRole('option', { name: option }));
}

describe('the bar shows the picker (FP30)', () => {
  it('a combobox Customer before Status, in the view\'s order, empty', async () => {
    render();
    await screen.findByText('SI-1');

    expectComboboxes(['Customer', 'Status']);
    expect(picker()).toHaveValue('');
  });

  it('Estonian: Klient', async () => {
    render({}, listClient(), 'et');
    await screen.findByText('SI-1');

    expect(picker(/^Klient$/)).toBeInTheDocument();
  });
});

describe('choosing a record filters the list (FP31, FP32)', () => {
  it('typing asks the customer lookup, never the list; picking asks the list once with the id, from page 1', async () => {
    const { user, client, onParams } = render();
    await screen.findByText('SI-1');
    const listCalls = client.queryPage.mock.calls.length;

    await user.type(picker(), 'akn');
    await screen.findByRole('option', { name: /Aknad ja Uksed AS/ });
    expect(client.queryPage.mock.calls.length).toBe(listCalls);
    expect(client.lookup.mock.calls.every((c) => c[0] === 'customer')).toBe(true);

    await user.click(screen.getByRole('option', { name: /Aknad ja Uksed AS/ }));

    await waitFor(() => expect(lastSent(client)).toEqual({ customerId: 'cust-2' }));
    expect(client.queryPage.mock.calls.length).toBe(listCalls + 1);
    expect(lastAfter(client)).toBeUndefined();
    expect(onParams).toHaveBeenLastCalledWith({ customerId: 'cust-2' });
    await waitFor(() => expect(numbers()).toEqual(['SI-2']));
    expect(picker()).toHaveValue('Aknad ja Uksed AS');
  });
});

describe('after a reload (FP33, FP34)', () => {
  it('asks the list with the id at once, without waiting for the name, then shows the name of the option whose id equals it', async () => {
    const client = listClient();
    const name = deferred<LookupOption[]>();
    client.lookup.mockImplementation(async (_e, text) => (text === 'cust-2' ? name.promise : searchCustomers(text)));

    render({ customerId: 'cust-2' }, client);

    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());
    expect(client.queryPage.mock.calls[0]?.[2]).toEqual({ customerId: 'cust-2' });
    await waitFor(() => expect(numbers()).toEqual(['SI-2']));

    name.resolve(searchCustomers('cust-2'));
    await waitFor(() => expect(picker()).toHaveValue('Aknad ja Uksed AS'));
    expect(client.lookup.mock.calls.filter((c) => c[1] === 'cust-2')).toHaveLength(1);
  });

  it('an id the lookup does not offer still filters the list and shows the id; the list says nothing matches', async () => {
    const { client } = render({ customerId: 'cust-404' });

    await waitFor(() => expect(client.queryPage.mock.calls[0]?.[2]).toEqual({ customerId: 'cust-404' }));
    expect(await screen.findByText('No rows match the search or filters.')).toBeInTheDocument();
    await waitFor(() => expect(picker()).toHaveValue('cust-404'));
    expect(screen.getByRole('button', { name: 'Clear filters' })).toBeInTheDocument();
  });

  it('follows parameters that change from outside (Back): the new record\'s name, then an empty box', async () => {
    const client = listClient();
    const { rerender } = renderIn(<GridViewRenderer query={invoiceList} view={invoiceView} client={client} companyId="co-1" params={{ customerId: 'cust-2' }} onParamsChange={vi.fn()} />);
    await waitFor(() => expect(picker()).toHaveValue('Aknad ja Uksed AS'));

    rerender(<GridViewRenderer query={invoiceList} view={invoiceView} client={client} companyId="co-1" params={{ customerId: 'cust-1' }} onParamsChange={vi.fn()} />);
    await waitFor(() => expect(picker()).toHaveValue('Põhja Puit OÜ'));
    await waitFor(() => expect(lastSent(client)).toEqual({ customerId: 'cust-1' }));

    rerender(<GridViewRenderer query={invoiceList} view={invoiceView} client={client} companyId="co-1" params={{}} onParamsChange={vi.fn()} />);
    await waitFor(() => expect(picker()).toHaveValue(''));
    await waitFor(() => expect(lastSent(client)).toEqual({}));
  });
});

describe('clearing (FP35)', () => {
  it('emptying the box and leaving it drops the filter and keeps the others', async () => {
    const { user, client, onParams } = render({ customerId: 'cust-2', status: 'credited' });
    await waitFor(() => expect(picker()).toHaveValue('Aknad ja Uksed AS'));

    await user.clear(picker());
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ status: 'credited' }));
    expect(onParams).toHaveBeenLastCalledWith({ status: 'credited' });
    expect(picker()).toHaveValue('');
  });

  it('Clear filters empties the picker with the other filters and the search, and keeps the sort', async () => {
    const { user, client } = render({ sort: 'customerName', q: 'si', customerId: 'cust-2', status: 'credited' });
    await waitFor(() => expect(picker()).toHaveValue('Aknad ja Uksed AS'));

    await user.click(screen.getByRole('button', { name: 'Clear filters' }));

    await waitFor(() => expect(lastSent(client)).toEqual({ sort: 'customerName' }));
    expect(picker()).toHaveValue('');
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('');
  });
});

describe('combining with the other filters, the search and the sort (FP36)', () => {
  it('each request carries the customer with the others; changing one never drops another', async () => {
    const { user, client, onParams } = render();
    await screen.findByText('SI-1');

    await pick(user, 'akn', /Aknad ja Uksed AS/);
    await waitFor(() => expect(lastSent(client)).toEqual({ customerId: 'cust-2' }));

    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Credited');
    await waitFor(() => expect(lastSent(client)).toEqual({ customerId: 'cust-2', status: 'credited' }));

    const range = screen.getByRole('group', { name: 'Posting date' });
    await user.type(within(range).getByLabelText('From'), '2026-11-01');
    await user.tab();
    await waitFor(() => expect(lastSent(client)).toEqual({ customerId: 'cust-2', status: 'credited', postingDateFrom: '2026-11-01' }));

    await user.click(within(screen.getByRole('columnheader', { name: /^Customer name/ })).getByRole('button'));
    await waitFor(() => expect(lastSent(client)).toEqual({ sort: 'customerName', customerId: 'cust-2', status: 'credited', postingDateFrom: '2026-11-01' }));
    expect(onParams).toHaveBeenLastCalledWith({ sort: 'customerName', customerId: 'cust-2', status: 'credited', postingDateFrom: '2026-11-01' });
    expect(picker()).toHaveValue('Aknad ja Uksed AS');
  });

  it('a text that matches nothing never reaches the list; the previous filter stays (FP38)', async () => {
    const { user, client } = render({ customerId: 'cust-1' });
    await waitFor(() => expect(picker()).toHaveValue('Põhja Puit OÜ'));
    const listCalls = client.queryPage.mock.calls.length;

    await user.clear(picker());
    await user.type(picker(), 'zzz');
    await user.tab();

    expect(await screen.findByText('No match for “zzz”.')).toBeInTheDocument();
    expect(client.queryPage.mock.calls.length).toBe(listCalls);
    expect(JSON.stringify(client.queryPage.mock.calls)).not.toContain('zzz');
  });
});

describe('personal data (FP50)', () => {
  it('the parameters the page writes to the address and every list request hold her id, never her name or the typed text', async () => {
    const spies = (['log', 'info', 'warn', 'error', 'debug'] as const).map((level) => vi.spyOn(console, level).mockImplementation(() => {}));
    window.localStorage.clear();
    window.sessionStorage.clear();
    try {
      const { user, client, onParams } = render();
      await screen.findByText('SI-1');

      await pick(user, 'maas', /Mari Maasikas/);

      await waitFor(() => expect(lastSent(client)).toEqual({ customerId: MARI.id }));
      expect(onParams).toHaveBeenLastCalledWith({ customerId: MARI.id });
      expect(JSON.stringify(onParams.mock.calls)).not.toMatch(/maas|mari/i);
      expect(JSON.stringify(client.queryPage.mock.calls.map((c) => [c[0], c[2], c[3]]))).not.toMatch(/maas|mari/i);
      expect(JSON.stringify(spies.flatMap((s) => s.mock.calls))).not.toMatch(/maas/i);
      expect(JSON.stringify({ ...window.localStorage }) + JSON.stringify({ ...window.sessionStorage })).not.toMatch(/maas/i);
    } finally {
      spies.forEach((s) => s.mockRestore());
    }
  });
});

// ---- FP40 on the REAL generated metadata (contracts/ui-metadata.json, generated from the C# row records) ----------------

describe('open items: the bar of section 4 on the real metadata (FP40)', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const openItems = catalog.queries.find((q) => q.name === 'open-item.list')!;
  const view: ViewDefinition = {
    id: 'open-item.list',
    version: 1,
    kind: 'grid',
    title: { en: 'Open items', et: 'Avatud kanded' },
    query: 'open-item.list',
    columns: [{ field: 'number' }, { field: 'kind' }, { field: 'partyName' }, { field: 'dueDate' }, { field: 'amount' }, { field: 'status' }],
    filters: ['kind', 'partyKind', 'partyId', 'currency', 'status', 'postingDate', 'dueDate'].map((field) => ({ field })),
  };
  const TARNIJA: LookupOption = { id: 'vend-1', label: 'Tarnija AS', detail: 'V-0001' };
  const USD: LookupOption = { id: 'USD', label: 'USD', detail: 'US dollar' };

  function openItemsClient(): Client {
    const client = fakeClient();
    client.lookup.mockImplementation(async (entity, text) => {
      const all = entity === 'party' ? [TARNIJA] : entity === 'currency' ? [USD] : [];
      return all.filter((o) => o.id.toLowerCase().startsWith(text.toLowerCase()) || o.label.toLowerCase().startsWith(text.toLowerCase()));
    });
    client.queryPage.mockResolvedValue({ rows: [], nextAfter: null });
    return client;
  }

  it('shows the selects and pickers in the query\'s order and sends partyKind, partyId and currency', async () => {
    const client = openItemsClient();
    const onParams = vi.fn<(p: ListParams) => void>();
    const { user } = renderIn(<Page client={client} onParams={onParams} query={openItems} view={view} />);
    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());

    expectComboboxes(['Kind', 'Receivables / payables', 'Party', 'Currency', 'Status']);
    expect(within(screen.getByRole('combobox', { name: 'Receivables / payables' })).getAllByRole('option').map((o) => o.textContent)).toEqual(['All', 'Receivables', 'Payables']);

    await user.selectOptions(screen.getByRole('combobox', { name: 'Receivables / payables' }), 'Payables');
    await waitFor(() => expect(lastSent(client)).toEqual({ partyKind: 'vendor' }));

    await pick(user, 'tarn', /Tarnija AS/, /^Party$/);
    await waitFor(() => expect(lastSent(client)).toEqual({ partyKind: 'vendor', partyId: 'vend-1' }));
    expect(client.lookup.mock.calls.some((c) => c[0] === 'party' && c[1] === 'tarn')).toBe(true);

    await pick(user, 'us', /USD/, /^Currency$/);
    await waitFor(() => expect(lastSent(client)).toEqual({ partyKind: 'vendor', partyId: 'vend-1', currency: 'USD' }));
    expect(client.lookup.mock.calls.some((c) => c[0] === 'currency' && c[1] === 'us')).toBe(true);
  });

  it('Estonian: Liik, Nõuded / võlad (Kõik, Nõuded, Võlad), Osapool, Valuuta, Olek', async () => {
    const client = openItemsClient();
    renderIn(<Page client={client} onParams={vi.fn()} query={openItems} view={view} />, 'et');
    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());

    expectComboboxes(['Liik', 'Nõuded / võlad', 'Osapool', 'Valuuta', 'Olek']);
    expect(within(screen.getByRole('combobox', { name: 'Nõuded / võlad' })).getAllByRole('option').map((o) => o.textContent)).toEqual(['Kõik', 'Nõuded', 'Võlad']);
  });
});
