import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import type { ApiClient, Company } from '../api/client';
import type { CommandResult } from '../contracts/types';
import { deferred, fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import { AppFrame } from './AppFrame';
import { ViewPage } from './pages';
import { SessionProvider } from './session';

// Spec form-usability F15a, F16 (#1009): another company takes the page down, so a form with unposted input asks first.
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
const auth = { service: { getUser: async () => null }, signInAgain: async () => {}, user: { id: 'p-1', name: 'Dev', email: 'accountant@dev', tenant: 'dev', scopes: ['sales.post'], accessToken: 'dev:x' } };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => auth }));

async function open() {
  window.localStorage.clear();
  const client = fakeClient();
  client.getContracts.mockResolvedValue(draftCatalog());
  client.getViews.mockResolvedValue([draftInvoiceView, draftListView]);
  client.listCompanies.mockResolvedValue(companies);
  client.lookup.mockImplementation(async (entity) => (entity === 'customer' ? [{ id: 'cust-1', label: 'Test Customer One' }] : []));
  state.client = Object.assign(client, { getMyCommands: vi.fn<NonNullable<ApiClient['getMyCommands']>>(async () => ['sales.post-invoice', 'sales.save-invoice-draft']) });
  const router = createMemoryRouter([{ element: <AppFrame />, children: [{ path: '/views/:id', element: <ViewPage /> }, { path: '/records/:entity/:id', element: <p>Record page</p> }] }], {
    initialEntries: ['/views/sales.invoice'],
  });
  const page = renderIn(
    <SessionProvider apiBaseUrl="/api">
      <RouterProvider router={router} />
    </SessionProvider>,
  );
  await screen.findByRole('combobox', { name: /^Customer/ });
  return { ...page, client, router };
}
type Page = Awaited<ReturnType<typeof open>>;

const customer = () => screen.getByRole('combobox', { name: /^Customer/ });
const inCompany = (name: string) => screen.findByRole('button', { name: new RegExp(`^Company: ${name}`) });

async function fill({ user }: Page) {
  await user.type(customer(), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
  expect(customer()).toHaveValue('Test Customer One');
}

const WAYS = {
  'the header': async ({ user }: Page, name: string) => {
    await user.click(await screen.findByRole('button', { name: /^Company:/ }));
    await user.click(await screen.findByRole('menuitemradio', { name: new RegExp(name) }));
  },
  'the palette': async ({ user }: Page, name: string) => {
    await user.keyboard('{Control>}k{/Control}');
    await user.type(within(await screen.findByRole('dialog')).getByRole('combobox'), name);
    await user.click(await screen.findByRole('option', { name: new RegExp(name) }));
  },
};

describe.each(Object.entries(WAYS))('another company chosen in %s', (_, choose) => {
  it('asks; Stay keeps the company, the work and the cursor', async () => {
    const page = await open();
    await fill(page);

    await choose(page, 'Beta');

    const dialog = await screen.findByRole('alertdialog', { name: 'Leave without posting?' });
    const stay = within(dialog).getByRole('button', { name: 'Stay' });
    await waitFor(() => expect(stay).toHaveFocus());
    await page.user.click(stay);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(await inCompany('Alpha')).toBeInTheDocument();
    expect(window.localStorage.length === 0 || !JSON.stringify({ ...window.localStorage }).includes('c2')).toBe(true);
    expect(customer()).toHaveValue('Test Customer One');
    await waitFor(() => expect(customer()).toHaveFocus());
  });

  it('Leave opens the other company, with a form of its own that is clean', async () => {
    const page = await open();
    await fill(page);

    await choose(page, 'Beta');
    await page.user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));

    expect(await inCompany('Beta')).toBeInTheDocument();
    await waitFor(() => expect(customer()).toHaveValue(''));
    // The cursor is in the page that came (its first field), or on the page itself; not lost with the old one.
    await waitFor(() => expect(document.getElementById('main')).toContainElement(document.activeElement as HTMLElement));
    await choose(page, 'Alpha');
    expect(await inCompany('Alpha')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('a form with nothing typed asks nothing', async () => {
    const page = await open();
    await choose(page, 'Beta');
    expect(await inCompany('Beta')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });
});

it('the company the app is in, chosen again, asks nothing', async () => {
  const page = await open();
  await fill(page);
  await WAYS['the header'](page, 'Alpha');
  await waitFor(() => expect(screen.queryByRole('menu')).not.toBeInTheDocument());
  expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  expect(customer()).toHaveValue('Test Customer One');
});

it('the company the app is in, chosen again after its command list failed, reads the list again and keeps the work (U81)', async () => {
  const page = await open();
  const lists = page.client as unknown as { getMyCommands: ReturnType<typeof vi.fn> };
  lists.getMyCommands.mockRejectedValueOnce(new Error('network'));
  await WAYS['the header'](page, 'Beta');
  await inCompany('Beta');
  await waitFor(() => expect(lists.getMyCommands).toHaveBeenCalledTimes(2));
  await fill(page);

  await WAYS['the header'](page, 'Beta');

  await waitFor(() => expect(lists.getMyCommands).toHaveBeenCalledTimes(3));
  expect(lists.getMyCommands).toHaveBeenLastCalledWith('c2');
  expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  expect(customer()).toHaveValue('Test Customer One');
});

it('a save refused while the question is open: the question stays, and Stay shows the refusal with the work', async () => {
  const page = await open();
  await fill(page);
  const answer = deferred<CommandResult>();
  page.client.execute.mockReturnValue(answer.promise);
  await page.user.click(screen.getByRole('button', { name: 'Save draft' }));
  await waitFor(() => expect(page.client.execute).toHaveBeenCalled());

  await WAYS['the header'](page, 'Beta');
  await screen.findByRole('alertdialog');
  await act(async () => answer.resolve(result({ status: 'refused', events: [], errors: [{ code: 'x.refused', message: 'Not this one.' }] })));

  await page.user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Stay' }));
  expect(await inCompany('Alpha')).toBeInTheDocument();
  expect(await screen.findByText('Not this one.')).toBeInTheDocument();
  expect(customer()).toHaveValue('Test Customer One');
});

describe('a link and another company, both waiting for the answer: the last choice counts', () => {
  const onRecord = () => screen.queryByText('Record page');
  const leave = async ({ user }: Page) => user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));

  it('the company after the link: Leave switches the company and the page stays', async () => {
    const page = await open();
    await fill(page);
    await act(async () => page.router.navigate('/records/customer/1'));
    await screen.findByRole('alertdialog');
    await WAYS['the palette'](page, 'Beta');

    await leave(page);

    expect(await inCompany('Beta')).toBeInTheDocument();
    expect(onRecord()).not.toBeInTheDocument();
    expect(page.router.state.location.pathname).toBe('/views/sales.invoice');
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('the link after the company: Leave follows the link and the company stays', async () => {
    const page = await open();
    await fill(page);
    await WAYS['the header'](page, 'Beta');
    await screen.findByRole('alertdialog');
    await act(async () => page.router.navigate('/records/customer/1'));

    await leave(page);

    expect(await screen.findByText('Record page')).toBeInTheDocument();
    expect(await inCompany('Alpha')).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('main')).toHaveFocus());
  });

  it('Stay answers both', async () => {
    const page = await open();
    await fill(page);
    await WAYS['the header'](page, 'Beta');
    await screen.findByRole('alertdialog');
    await act(async () => page.router.navigate('/records/customer/1'));

    await page.user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Stay' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(onRecord()).not.toBeInTheDocument();
    expect(await inCompany('Alpha')).toBeInTheDocument();
    expect(customer()).toHaveValue('Test Customer One');
  });
});

it('saved while the question is open: the question goes, and the company stays with what was saved', async () => {
  const page = await open();
  await fill(page);
  const answer = deferred<CommandResult>();
  page.client.execute.mockReturnValue(answer.promise);
  await page.user.click(screen.getByRole('button', { name: 'Save draft' }));
  await waitFor(() => expect(page.client.execute).toHaveBeenCalled());

  await WAYS['the header'](page, 'Beta');
  await screen.findByRole('alertdialog');
  await act(async () => answer.resolve(result({ status: 'committed', events: [] })));

  await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
  expect(await inCompany('Alpha')).toBeInTheDocument();
});
