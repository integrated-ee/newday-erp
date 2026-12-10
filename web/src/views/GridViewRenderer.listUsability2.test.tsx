import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { QueryMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/list-usability-2.md LV52-LV55 (#364) on the REAL generated metadata (contracts/ui-metadata.json, generated
// from the C# row records): the filter bar of open items (kind, status, posting and due date), yes/no filters as a select,
// option labels instead of raw codes in the cells, and money on one line, right-aligned, with the app's stylesheet.
// The views are the shipped views of LV51 (GET /views is served by the C# host, so they are restated here).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const appCss = readFileSync(resolve(process.cwd(), 'src/styles/app.css'), 'utf-8');

function query(name: string): QueryMeta {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}

const openItemsView: ViewDefinition = {
  id: 'open-item.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Open items', et: 'Avatud kanded' },
  query: 'open-item.list',
  columns: [
    { field: 'number' },
    { field: 'kind' },
    { field: 'partyName' },
    { field: 'dueDate' },
    { field: 'amount' },
    { field: 'remaining' },
    { field: 'status' },
  ],
  filters: [{ field: 'kind' }, { field: 'status' }, { field: 'postingDate' }, { field: 'dueDate' }],
};

const accountsView: ViewDefinition = {
  id: 'account.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Chart of accounts', et: 'Kontoplaan' },
  query: 'account.list',
  filters: [{ field: 'category' }, { field: 'blocked' }, { field: 'directPosting' }],
};

const resourcesView: ViewDefinition = {
  id: 'resource.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Resources', et: 'Ressursid' },
  query: 'resource.list',
  filters: [{ field: 'blocked' }],
};

const item = (number: string, kind: string, status = 'open', amount = '-11.86', currency = 'EUR') => ({
  id: number,
  number,
  kind,
  partyId: 'party-1',
  partyName: 'Tarnija AS',
  postingDate: '2026-11-04',
  dueDate: '2026-11-18',
  currency,
  amount,
  remaining: amount,
  paymentReference: null,
  status,
});

// PI-1 is in USD, so its amounts show their currency whatever the grid does for the company currency.
const ITEMS = [item('PI-1', 'purchase-invoice', 'open', '-11.86', 'USD'), item('SC-1', 'sales-credit-memo'), item('PR-1', 'payment', 'open', '-50.00'), item('TB-1', 'test-bill')];

const account = (no: string, name: string, blocked: boolean) => ({ id: no, no, name, category: 'asset', blocked, directPosting: true, balance: '0.00' });

type Client = ReturnType<typeof fakeClient>;

function client(rows: Record<string, unknown>[]): Client {
  const c = fakeClient();
  c.queryPage.mockResolvedValue({ rows, nextAfter: null });
  return c;
}

const lastSent = (c: Client) => ({ ...(c.queryPage.mock.calls.at(-1)?.[2] ?? {}) });

function render(view: ViewDefinition, rows: Record<string, unknown>[], locale: 'en' | 'et' = 'en') {
  const c = client(rows);
  const utils = renderIn(
    <GridViewRenderer query={query(view.query!)} view={view} client={c} companyId="co-1" currency="EUR" onOpen={vi.fn()} />,
    locale,
  );
  return { ...utils, client: c };
}

const options = (select: HTMLElement) => within(select).getAllByRole('option').map((o) => o.textContent);

describe('open items: the filter bar (LV52)', () => {
  it('offers Kind with the five kinds and Status with open, closed and reversed, by label', async () => {
    render(openItemsView, ITEMS);
    await screen.findByText('PI-1');

    expect(options(screen.getByRole('combobox', { name: 'Kind' }))).toEqual(['All', 'Sales invoice', 'Sales credit memo', 'Payment', 'Purchase invoice', 'Purchase credit memo', 'Refund from vendor', 'Refund to customer']); // + refunds RF51 (#401)
    expect(options(screen.getByRole('combobox', { name: 'Status' }))).toEqual(['All', 'Open', 'Closed', 'Reversed']);
    for (const group of ['Posting date', 'Due date']) {
      const range = screen.getByRole('group', { name: group });
      expect(within(range).getByLabelText('From')).toBeInTheDocument();
      expect(within(range).getByLabelText('To')).toBeInTheDocument();
    }
  });

  it('sends kind=purchase-invoice and a due date To as ISO; All removes the kind', async () => {
    const { user, client: c } = render(openItemsView, ITEMS);
    await screen.findByText('PI-1');

    await user.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'Purchase invoice');
    await waitFor(() => expect(lastSent(c)).toEqual({ kind: 'purchase-invoice' }));
    await user.type(within(screen.getByRole('group', { name: 'Due date' })).getByLabelText('To'), '2026-11-15');
    await user.tab();
    await waitFor(() => expect(lastSent(c)).toEqual({ kind: 'purchase-invoice', dueDateTo: '2026-11-15' }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Kind' }), 'All');

    await waitFor(() => expect(lastSent(c)).toEqual({ dueDateTo: '2026-11-15' }));
  });

  it('Estonian: Liik with Kõik and the kinds, Olek, Maksetähtaeg with Alates and Kuni', async () => {
    render(openItemsView, ITEMS, 'et');
    await screen.findByText('PI-1');

    expect(options(screen.getByRole('combobox', { name: 'Liik' }))).toEqual(['Kõik', 'Müügiarve', 'Müügi kreeditarve', 'Makse', 'Ostuarve', 'Ostu kreeditarve', 'Hankija tagasimakse', 'Tagasimakse kliendile']); // + refunds RF51 (#401)
    expect(options(screen.getByRole('combobox', { name: 'Olek' }))).toEqual(['Kõik', 'Avatud', 'Suletud', 'Storneeritud']);
    const due = screen.getByRole('group', { name: 'Maksetähtaeg' });
    expect(within(due).getByLabelText('Alates')).toBeInTheDocument();
    expect(within(due).getByLabelText('Kuni')).toBeInTheDocument();
  });

  it('has a search box: open items search number, party and payment reference', async () => {
    const { user, client: c } = render(openItemsView, ITEMS);
    await screen.findByText('PI-1');

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'tarnija');

    await waitFor(() => expect(lastSent(c)).toEqual({ q: 'tarnija' }));
  });
});

describe('yes/no filters (LV53)', () => {
  it('Blocked on the chart of accounts is All / Yes / No and sends true or false', async () => {
    const { user, client: c } = render(accountsView, [account('1000', 'Cash', false), account('2411', 'Reverse charge VAT', true)]);
    await screen.findByText('1000');
    const blocked = screen.getByRole('combobox', { name: 'Blocked' });

    expect(options(blocked)).toEqual(['All', 'Yes', 'No']);
    await user.selectOptions(blocked, 'Yes');
    await waitFor(() => expect(lastSent(c)).toEqual({ blocked: 'true' }));
    await user.selectOptions(blocked, 'No');
    await waitFor(() => expect(lastSent(c)).toEqual({ blocked: 'false' }));
    await user.selectOptions(blocked, 'All');
    await waitFor(() => expect(lastSent(c)).toEqual({}));
  });

  it('the chart of accounts also offers Category and Direct posting', async () => {
    render(accountsView, [account('1000', 'Cash', false)]);
    await screen.findByText('1000');

    expect(options(screen.getByRole('combobox', { name: 'Category' }))).toEqual(['All', 'Asset', 'Liability', 'Equity', 'Income', 'Expense']);
    expect(options(screen.getByRole('combobox', { name: 'Direct posting' }))).toEqual(['All', 'Yes', 'No']);
  });

  it('Estonian: Blokeeritud is Kõik / Jah / Ei on resources', async () => {
    render(resourcesView, [{ id: 'r1', name: 'Mari Maasikas', calendarCode: 'STANDARD', unitPrice: '80.000000', blocked: false }], 'et');
    await screen.findByText('Mari Maasikas');

    expect(options(screen.getByRole('combobox', { name: 'Blokeeritud' }))).toEqual(['Kõik', 'Jah', 'Ei']);
  });
});

describe('option labels in the cells (LV54)', () => {
  const row = (number: string) => screen.getAllByRole('row').find((r) => within(r).queryByText(number) !== null)!;

  it('shows the kind and the status by label, never the code', async () => {
    render(openItemsView, ITEMS);
    await screen.findByText('PI-1');

    expect(within(row('PI-1')).getByText('Purchase invoice')).toBeInTheDocument();
    expect(within(row('SC-1')).getByText('Sales credit memo')).toBeInTheDocument();
    expect(within(row('PR-1')).getByText('Payment')).toBeInTheDocument();
    expect(within(row('PI-1')).getByText('Open')).toBeInTheDocument();
    expect(screen.queryByText('purchase-invoice')).not.toBeInTheDocument();
    expect(screen.queryByText('sales-credit-memo')).not.toBeInTheDocument();
  });

  it('Estonian labels', async () => {
    render(openItemsView, ITEMS, 'et');
    await screen.findByText('PI-1');

    expect(within(row('PI-1')).getByText('Ostuarve')).toBeInTheDocument();
    expect(within(row('SC-1')).getByText('Müügi kreeditarve')).toBeInTheDocument();
    expect(within(row('PR-1')).getByText('Makse')).toBeInTheDocument();
    expect(within(row('PI-1')).getByText('Avatud')).toBeInTheDocument();
  });

  it('a kind outside the options (another module opened the item) shows its code', async () => {
    render(openItemsView, ITEMS);
    await screen.findByText('PI-1');

    expect(within(row('TB-1')).getByText('test-bill')).toBeInTheDocument();
  });
});

describe('money on one line, right-aligned (LV55)', () => {
  afterEach(() => {
    document.head.querySelectorAll('style[data-test-app-css]').forEach((s) => s.remove());
  });

  function withAppCss() {
    const style = document.createElement('style');
    style.setAttribute('data-test-app-css', '');
    style.textContent = appCss;
    document.head.appendChild(style);
  }

  it('an amount cell and its header are right-aligned, the cell never wraps and nothing inside it is a block', async () => {
    render(openItemsView, ITEMS);
    await screen.findByText('PI-1');
    withAppCss();

    const headers = screen.getAllByRole('columnheader');
    const amountIndex = headers.findIndex((h) => /^Amount/.test(h.textContent ?? ''));
    expect(amountIndex).toBeGreaterThanOrEqual(0);
    const piRow = screen.getAllByRole('row').find((r) => within(r).queryByText('PI-1') !== null)!;
    const cell = within(piRow).getAllByRole('gridcell')[amountIndex]!;

    expect(cell.textContent?.replace(/\s+/g, ' ').trim()).toMatch(/^-11\.86\s?USD$/);
    expect(getComputedStyle(cell).textAlign).toBe('right');
    expect(getComputedStyle(cell).whiteSpace).toBe('nowrap');
    expect(getComputedStyle(headers[amountIndex]!).textAlign).toBe('right');
    for (const inner of Array.from(cell.querySelectorAll('*'))) {
      expect(['block', 'flex', 'grid', 'table'], `${inner.tagName}.${inner.className} inside the amount cell`).not.toContain(getComputedStyle(inner).display);
    }
  });
});
