import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog } from '../contracts/types';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, customerRecord, invoiceRecord, invoiceRow, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { RecordPage, ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/slice-4/list-usability.md LU56, LU67 (#245, final review): a list's row links and a record's related-list
// row links navigate within the app (client-side routing): a plain click and Enter change the route without the
// browser loading the page (the click's default is prevented); Ctrl+click and the middle button stay the browser's.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const views: ViewDefinition[] = [{ id: 'sales.invoice-list', version: 1, kind: 'grid', title: { en: 'Sales invoices', et: 'Müügiarved' }, query: 'sales.invoice-list' }];

function Probe() {
  const location = useLocation();
  return <output data-testid="location">{location.pathname}</output>;
}

function given(url: string) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity) => (entity === 'customer' ? customerRecord : entity === 'sales-invoice' ? invoiceRecord : null));
  client.queryPage.mockImplementation(async (name) => {
    if (name === 'sales.invoice-list') return { rows: [{ ...invoiceRow, id: 'SI-2', no: 'SI-2' }, { ...invoiceRow, id: 'SI-1', no: 'SI-1' }], nextAfter: null };
    if (name === 'sales.credit-memo-list') {
      const memo = (n: number) => ({ id: `SC-${n}`, no: `SC-${n}`, invoiceNo: 'SI-1', invoiceId: 'SI-1', postingDate: '2026-11-06', total: '372.00' });
      return { rows: [memo(2), memo(1)], nextAfter: null };
    }
    return { rows: [], nextAfter: null };
  });
  const catalog: ContractCatalog = { ...contractCatalog, commands: recordCommands, queries: recordQueries, records: allRecords };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views,
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel,
  };
  return renderIn(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/views/:id" element={<ViewPage />} />
        <Route path="/records/:entity/:id" element={<RecordPage />} />
      </Routes>
      <Probe />
    </MemoryRouter>,
  );
}

const location = () => screen.getByTestId('location').textContent;

/** The grid holding SI-2 (the list, or the record's related list). */
async function rowLink(name: string) {
  const link = await screen.findByRole('link', { name });
  const grid = link.closest('[role="grid"]');
  expect(grid, `${name} is in a grid`).not.toBeNull();
  return link;
}

afterEach(() => vi.restoreAllMocks());

describe.each([
  ['a list', '/views/sales.invoice-list', 'sales-invoice', 'SI-2', 'SI-1'],
  ['a customer\'s related invoices', '/records/customer/cust-1', 'sales-invoice', 'SI-2', 'SI-1'],
  ['an invoice\'s related credit memos', '/records/sales-invoice/SI-1', 'sales-credit-memo', 'SC-2', 'SC-1'],
])('%s: row links navigate within the app', (_name, url, entity, first, second) => {
  it('a plain click changes the route and prevents the browser from loading the page', async () => {
    given(url);
    const link = await rowLink(first);
    expect(link).toHaveAttribute('href', `/records/${entity}/${first}`);

    const notPrevented = fireEvent.click(link, { button: 0 });

    expect(notPrevented).toBe(false);
    await waitFor(() => expect(location()).toBe(`/records/${entity}/${first}`));
  });

  it('Enter on the focused row changes the route (no page load)', async () => {
    const { user } = given(url);
    const link = await rowLink(second);
    const row = link.closest('tr') as HTMLElement;
    const clicks: boolean[] = [];
    // Whatever the grid does on Enter, the browser must not be left to follow the href.
    const listening = new AbortController();
    document.addEventListener('click', (e) => clicks.push(e.defaultPrevented), { signal: listening.signal });

    row.focus();
    await user.keyboard('{Enter}');

    await waitFor(() => expect(location()).toBe(`/records/${entity}/${second}`));
    listening.abort();
    expect(clicks.every((prevented) => prevented)).toBe(true);
  });

  it('Ctrl+click and the middle button are left to the browser and do not change the route', async () => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    given(url);
    const link = await rowLink(first);
    const before = location();

    const ctrl = fireEvent.click(link, { button: 0, ctrlKey: true });
    const middle = fireEvent(link, new MouseEvent('auxclick', { bubbles: true, cancelable: true, button: 1 }));

    expect(ctrl).toBe(true);
    expect(middle).toBe(true);
    await new Promise((r) => setTimeout(r, 20));
    expect(location()).toBe(before);
  });
});

describe('the record page itself', () => {
  it('shows the customer with its related invoices as links', async () => {
    given('/records/customer/cust-1');
    const grid = (await rowLink('SI-2')).closest('[role="grid"]') as HTMLElement;
    expect(within(grid).getByRole('link', { name: 'SI-1' })).toHaveAttribute('href', '/records/sales-invoice/SI-1');
  });
});
