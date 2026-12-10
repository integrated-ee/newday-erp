import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import type { Company } from '../api/client';
import type { CommandMeta } from '../contracts/types';
import { formatDate } from '../format/date';
import { commandIdField, contractCatalog, fakeClient, refused, result, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { CommandPage, ViewPage } from './pages';
import { SessionProvider } from './session';

// Spec company-time-zone W8 (coordinator decision 3 after review): after company.set-time-zone commits, the app
// refetches the companies, so `t` and `$today` use the new zone at once, without a reload. The real SessionProvider
// runs with a fake API client (the HTTP client module is replaced) and a faked clock; the browser is in UTC.

const api: { client: ReturnType<typeof fakeClient> | null } = { client: null };

vi.mock('../api/http', () => ({
  HttpApiClient: vi.fn(function HttpApiClient() {
    return api.client;
  }),
}));

vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    service: { getUser: async () => null },
    signInAgain: async () => {},
    user: { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' },
  }),
}));

const setTimeZone: CommandMeta = {
  name: 'company.set-time-zone',
  module: 'finance',
  label: { en: 'Set company time zone', et: 'Määra ettevõtte ajavöönd' },
  simulate: false,
  fields: [commandIdField, { name: 'timeZone', type: 'text', required: true, label: { en: 'Time zone', et: 'Ajavöönd' } }],
};

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  defaults: { postingDate: '$today' },
};

const routes = [
  { path: '/commands/:name', element: <CommandPage /> },
  { path: '/views/:id', element: <ViewPage /> },
];

const browserZone = process.env.TZ;

afterEach(() => {
  vi.useRealTimers();
  if (browserZone === undefined) delete process.env.TZ;
  else process.env.TZ = browserZone;
});

describe('W8: a committed company.set-time-zone refreshes the session company (#225)', { timeout: 30_000 }, () => {
  it('$today and t give Tallinn 10 Nov before the change and New York 9 Nov right after it, without a reload', async () => {
    process.env.TZ = 'UTC';
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-09T23:30:00Z'));

    let zone = 'Europe/Tallinn';
    const client = fakeClient();
    client.getContracts.mockResolvedValue({ ...contractCatalog, commands: [setTimeZone, salesPostInvoice] });
    client.getViews.mockResolvedValue([invoiceView]);
    client.listCompanies.mockImplementation(async (): Promise<Company[]> => [{ id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: zone }]);
    client.execute.mockImplementation(async (command) => {
      if (command === 'company.set-time-zone') zone = 'America/New_York';
      return result({ status: 'committed' });
    });
    api.client = client;

    const router = createMemoryRouter(routes, { initialEntries: ['/views/sales.invoice'] });
    const { user } = renderIn(
      <SessionProvider apiBaseUrl="http://api.test">
        <RouterProvider router={router} />
      </SessionProvider>,
    );

    // Before: the company is in Tallinn, so the invoice form's $today is 10 Nov.
    expect(await screen.findByLabelText(/^Posting date/, {}, { timeout: 5000 })).toHaveValue(formatDate('2026-11-10', 'en'));
    const listedBefore = client.listCompanies.mock.calls.length;

    // The person moves the company to New York.
    await act(() => router.navigate('/commands/company.set-time-zone'));
    await user.type(await screen.findByLabelText(/^Time zone/, {}, { timeout: 5000 }), 'America/New_York');
    await user.click(screen.getByRole('button', { name: 'Set company time zone' }));
    await waitFor(() => expect(client.execute.mock.calls.some((call) => call[0] === 'company.set-time-zone')).toBe(true));

    // The companies were fetched again, and the next form's today is New York's 9 Nov (18:30 there).
    await waitFor(() => expect(client.listCompanies.mock.calls.length).toBeGreaterThan(listedBefore), { timeout: 5000 });
    await act(() => router.navigate('/views/sales.invoice'));
    const after = await screen.findByLabelText(/^Posting date/, {}, { timeout: 5000 });
    await waitFor(() => expect(after).toHaveValue(formatDate('2026-11-09', 'en')), { timeout: 5000 });
    await user.clear(after);
    await user.type(after, 't');
    await user.tab();
    expect(after).toHaveValue(formatDate('2026-11-09', 'en'));
  });

  it('a refused company.set-time-zone leaves today in the old zone', async () => {
    process.env.TZ = 'UTC';
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-09T23:30:00Z'));

    const client = fakeClient();
    client.getContracts.mockResolvedValue({ ...contractCatalog, commands: [setTimeZone, salesPostInvoice] });
    client.getViews.mockResolvedValue([invoiceView]);
    client.listCompanies.mockResolvedValue([{ id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' }]);
    client.execute.mockResolvedValue(refused({ code: 'company.time-zone-invalid', message: 'The time zone must be an IANA time zone.', field: 'timeZone' }));
    api.client = client;

    const router = createMemoryRouter(routes, { initialEntries: ['/commands/company.set-time-zone'] });
    const { user } = renderIn(
      <SessionProvider apiBaseUrl="http://api.test">
        <RouterProvider router={router} />
      </SessionProvider>,
    );

    await user.type(await screen.findByLabelText(/^Time zone/, {}, { timeout: 5000 }), 'Mars/Olympus');
    await user.click(screen.getByRole('button', { name: 'Set company time zone' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalled());

    // The refused form is dirty: leave it through the in-app dialog.
    await act(() => router.navigate('/views/sales.invoice'));
    const dialog = await screen.findByRole('alertdialog', {}, { timeout: 5000 });
    await user.click(within(dialog).getByRole('button', { name: 'Leave' }));

    expect(await screen.findByLabelText(/^Posting date/, {}, { timeout: 5000 })).toHaveValue(formatDate('2026-11-10', 'en'));
  });
});
