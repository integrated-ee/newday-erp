import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation, useNavigate } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog, QueryMeta, RecordMeta } from '../contracts/types';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/slice-4/list-usability.md LU56, LU59, LU60 (#245) on the page: the list's search, sort and filters live in
// the address, so a link, a new tab or a reload shows the same list; changes replace the history entry (Back leaves the
// list); rows link to their records with the id encoded.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const invoiceList: QueryMeta = {
  name: 'sales.invoice-list',
  label: { en: 'Sales invoices', et: 'Müügiarved' },
  entity: 'sales-invoice',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'number', type: 'text', required: true, label: { en: 'Number', et: 'Number' } },
    { name: 'customerName', type: 'text', required: true, label: { en: 'Customer', et: 'Klient' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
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

const invoiceRecord = {
  entity: 'sales-invoice',
  label: { en: 'Sales invoice', et: 'Müügiarve' },
  stream: 'sales.invoice',
  titleField: 'number',
  fields: [],
} as RecordMeta;

const views: ViewDefinition[] = [
  {
    id: 'sales.invoice-list',
    version: 1,
    kind: 'grid',
    title: { en: 'Sales invoices', et: 'Müügiarved' },
    query: 'sales.invoice-list',
    filters: [{ field: 'status' }, { field: 'postingDate' }],
  },
];

function Probe() {
  const location = useLocation();
  const navigate = useNavigate();
  return (
    <>
      <output data-testid="location">{location.pathname + location.search}</output>
      <button type="button" onClick={() => navigate(-1)}>
        Go back
      </button>
    </>
  );
}

function given(url: string) {
  const client = fakeClient();
  client.queryPage.mockResolvedValue({
    rows: [
      { id: 'SI-1', number: 'SI-1', customerName: 'Põhja Puit OÜ', postingDate: '2026-11-05', status: 'credited' },
      { id: 'A/7', number: 'A/7', customerName: 'Aknad ja Uksed AS', postingDate: '2026-11-04', status: 'credited' },
    ],
    nextAfter: null,
  });
  const catalog: ContractCatalog = { ...contractCatalog, queries: [...contractCatalog.queries, invoiceList], records: [invoiceRecord] };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views,
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
  };
  const utils = renderIn(
    <MemoryRouter initialEntries={['/', url]} initialIndex={1}>
      <Routes>
        <Route path="/" element={<p>Home page</p>} />
        <Route path="/views/:id" element={<ViewPage />} />
        <Route path="/records/:entity/:id" element={<p>Record page</p>} />
      </Routes>
      <Probe />
    </MemoryRouter>,
  );
  return { ...utils, client };
}

const location = () => screen.getByTestId('location').textContent ?? '';
const params = () => new URLSearchParams(location().split('?')[1] ?? '');

describe('ViewPage: the list state lives in the address (LU59, LU60)', () => {
  it('opens with the address\'s search, sort and filters, sends exactly those, and ignores what the list does not take', async () => {
    const { client } = given('/views/sales.invoice-list?q=puit&sort=customerName&status=credited&postingDateFrom=2026-11-01&foo=1&postingDateTo=1.12.2026');

    await screen.findByText('SI-1');
    expect(client.queryPage.mock.calls[0]![2]).toEqual({ q: 'puit', sort: 'customerName', status: 'credited', postingDateFrom: '2026-11-01' });
    expect(screen.getByRole('searchbox', { name: 'Search' })).toHaveValue('puit');
    expect(screen.getByRole('combobox', { name: 'Status' })).toHaveValue('credited');
    expect(screen.getByRole('columnheader', { name: /^Customer/ })).toHaveAttribute('aria-sort', 'ascending');
    expect(client.queryPage.mock.calls.every((c) => !('foo' in (c[2] ?? {})) && !('postingDateTo' in (c[2] ?? {})))).toBe(true);
  });

  it('writes changes into the address, never the default order or empty values', async () => {
    const { user } = given('/views/sales.invoice-list');
    await screen.findByText('SI-1');

    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'puit');
    await waitFor(() => expect(params().get('q')).toBe('puit'));
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Credited');
    await waitFor(() => expect(params().get('status')).toBe('credited'));
    const customer = within(screen.getByRole('columnheader', { name: /^Customer/ })).getByRole('button');
    await user.click(customer);
    await user.click(customer);
    await waitFor(() => expect(params().get('sort')).toBe('-customerName'));

    const postingDate = within(screen.getByRole('columnheader', { name: /^Posting date/ })).getByRole('button');
    await user.click(postingDate);
    await waitFor(() => expect(params().get('sort')).toBe('postingDate'));
    await user.click(postingDate);
    await waitFor(() => expect(params().has('sort')).toBe(false));

    await user.clear(screen.getByRole('searchbox', { name: 'Search' }));
    await waitFor(() => expect(params().has('q')).toBe(false));
    expect(location().startsWith('/views/sales.invoice-list')).toBe(true);
    expect(params().get('status')).toBe('credited');
  });

  it('replaces the history entry, so Back leaves the list instead of undoing a filter', async () => {
    const { user } = given('/views/sales.invoice-list');
    await screen.findByText('SI-1');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Status' }), 'Credited');
    await waitFor(() => expect(params().get('status')).toBe('credited'));
    await user.type(screen.getByRole('searchbox', { name: 'Search' }), 'puit');
    await waitFor(() => expect(params().get('q')).toBe('puit'));

    await user.click(screen.getByRole('button', { name: 'Go back' }));

    await waitFor(() => expect(location()).toBe('/'));
    expect(screen.getByText('Home page')).toBeInTheDocument();
  });
});

describe('ViewPage: rows link to their records (LU56)', () => {
  it('the number is a link to /records/{entity}/{id}, with the id encoded', async () => {
    given('/views/sales.invoice-list');

    expect(await screen.findByRole('link', { name: 'SI-1' })).toHaveAttribute('href', '/records/sales-invoice/SI-1');
    expect(screen.getByRole('link', { name: 'A/7' })).toHaveAttribute('href', '/records/sales-invoice/A%2F7');
  });

  it('a plain click on the link opens the record in the app', async () => {
    const { user } = given('/views/sales.invoice-list');

    await user.click(await screen.findByRole('link', { name: 'SI-1' }));

    await waitFor(() => expect(location()).toBe('/records/sales-invoice/SI-1'));
  });
});
