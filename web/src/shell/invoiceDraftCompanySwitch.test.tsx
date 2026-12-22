// Review of #876 (docs/specs/sales-invoice-drafts.md, Web, DR74): when the draft command comes after the form (the
// person's commands of a company just switched to), Save draft still has ids of its own, so a retry after a lost answer
// reuses the command id and never makes a second draft. Seeded from the reviewer's probe.
import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import type { ApiClient, Company } from '../api/client';
import { deferred, fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import { AppFrame } from './AppFrame';
import { ViewPage } from './pages';
import { SessionProvider, useSession } from './session';

const catalog = draftCatalog();
const companies: Company[] = [
  { id: 'c1', name: 'Alpha OÜ', baseCurrency: 'EUR' },
  { id: 'c2', name: 'Beta OÜ', baseCurrency: 'EUR' },
];
const state: { client: unknown } = { client: undefined };
vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return state.client;
  }),
}));
vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    service: { getUser: async () => null },
    signInAgain: async () => {},
    user: { id: 'p-1', name: 'Dev', email: 'accountant@dev', tenant: 'dev', scopes: ['sales.post'], accessToken: 'dev:x' },
  }),
}));

function Switch() {
  const { switchCompany } = useSession();
  return (
    <button type="button" onClick={() => switchCompany('c2')}>
      To Beta
    </button>
  );
}

it.each([
  ['after a switch to a company whose commands come later', true],
  ['without a switch', false],
])('a retried Save draft reuses its command id %s', async (_, switches) => {
  window.localStorage.clear();
  const commands = ['sales.post-invoice', 'sales.save-invoice-draft'];
  const later = deferred<string[]>();
  const client = fakeClient();
  client.getContracts.mockResolvedValue(catalog);
  client.getViews.mockResolvedValue([draftInvoiceView, draftListView]);
  client.listCompanies.mockResolvedValue(companies);
  client.lookup.mockImplementation(async (entity) => (entity === 'customer' ? [{ id: 'cust-1', label: 'Test Customer One' }] : []));
  // Every save loses its answer; the draft is never found, so only the command id keeps it from being made twice.
  client.execute.mockImplementation(async (command) => {
    if (command === SAVE) throw new TypeError('Failed to fetch');
    return result({ status: 'committed', events: [] });
  });
  state.client = Object.assign(client, {
    getMyCommands: vi.fn<NonNullable<ApiClient['getMyCommands']>>(async (id) => (id === 'c1' ? commands : later.promise)),
  });
  const router = createMemoryRouter(
    [
      {
        element: (
          <>
            <Switch />
            <AppFrame />
          </>
        ),
        children: [{ path: '/views/:id', element: <ViewPage /> }],
      },
    ],
    { initialEntries: ['/views/sales.invoice'] },
  );
  const { user } = renderIn(
    <SessionProvider apiBaseUrl="/api">
      <RouterProvider router={router} />
    </SessionProvider>,
  );
  await screen.findByRole('button', { name: 'Save draft' });
  if (switches) {
    await user.click(screen.getByRole('button', { name: 'To Beta' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument());
    await act(async () => later.resolve(commands));
    await screen.findByRole('button', { name: 'Save draft' });
  }
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));

  for (let i = 0; i < 2; i++) {
    await user.click(await screen.findByRole('button', { name: 'Save draft' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(i + 1));
    await act(() => new Promise<void>((r) => setTimeout(r, 60)));
  }

  const calls = client.execute.mock.calls;
  expect(calls.map(([, , companyId]) => companyId)).toEqual(switches ? ['c2', 'c2'] : ['c1', 'c1']);
  const [first, second] = calls.map(([, payload]) => (payload as Record<string, unknown>).commandId);
  expect(typeof first).toBe('string');
  expect(second).toBe(first);
});
