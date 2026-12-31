import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider, useLocation } from 'react-router';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandPayload } from '../api/client';
import type { CommandResult, RecordData } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView, POST } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// #812, third review of #871 (major): a change sent from a form whose answer was lost, then corrected and sent again.
// The earlier send was committed: the correction is not sent, the form says what was done and keeps the correction.
// - A change of an existing record (Edit customer, no number drawn): the form takes the record's new version, so the next
//   press sends the correction, which the server's version check takes.
// - A posted document: the form says it was posted as SI-1, links it, and the correction stays on the form, which asks
//   before it is left.
// From the reviewer's probes Probe.found.test.tsx and Probe.found2.test.tsx, with their findings turned into assertions.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const catalog = draftCatalog();
const UPDATE_CUSTOMER = 'customer.update';
const label = (name: string) => catalog.commands.find((c) => c.name === name)!.label.en;

function Landed() {
  const location = useLocation();
  return <pre aria-label="Landed">{JSON.stringify(location.state)}</pre>;
}

type Client = ReturnType<typeof fakeClient>;

function open(path: string, client: Client) {
  client.lookup.mockImplementation(async (entity) => (entity === 'customer' ? [{ id: 'cust-1', label: 'Test Customer One' }] : []));
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: ['sales.post'], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views: [draftInvoiceView, draftListView],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: ['sales.post'],
    permitted: () => true,
  };
  const router = createMemoryRouter(
    [
      {
        element: <Outlet />,
        children: [
          { path: '/views/:id', element: <ViewPage /> },
          { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
          { path: '/records/:entity/:id', element: <Landed /> },
        ],
      },
    ],
    { initialEntries: [path] },
  );
  return { router, ...renderIn(<RouterProvider router={router} />) };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 60)));
/** Waits as long as a loaded machine may need: each step below runs a lookup, a simulation and a read. */
const patiently = { timeout: 4000 };
const NO_ANSWER = /No answer from the server, so the result is unknown/;
/** Waits until the form has the answer to a press of `name` (the button is on again, or the form is gone). */
async function answered(name: string) {
  await waitFor(() => {
    const button = screen.queryByRole('button', { name });
    if (button) expect(button).toBeEnabled();
  }, patiently);
  await settle();
}
const sentField = (client: Client, field: string) => client.execute.mock.calls.map(([, p]) => (p as Record<string, unknown>)[field]);

const CONFLICT = /version-conflict|reload it and try again/;

/** Opens Edit customer on version 1 of a customer, on a server that checks the version a change was made to. */
async function editCustomer() {
  const client = fakeClient();
  let version = 1;
  let name = 'Old name';
  const customer = (): RecordData => ({
    id: 'cust-1',
    entity: 'customer',
    stream: 'sales.customer/c1:cust-1',
    version,
    values: { id: 'cust-1', name, postingGroup: 'DOMESTIC', paymentTermsDays: 14, blocked: false },
  });
  client.getRecord.mockImplementation(async (entity) => (entity === 'customer' ? customer() : null));
  // The server's version check (customer.version-conflict), before and after the kernel's id check.
  const conflict = (p: CommandPayload): CommandResult | null =>
    Number(p.expectedVersion) === version
      ? null
      : result({ status: 'refused', errors: [{ code: 'customer.version-conflict', message: `The customer is at version ${version}; reload it and try again.`, field: 'expectedVersion' }] });
  const server = approvalServer(client, {
    hold: () => false,
    simulated: (_n, p) => conflict(p) ?? result({ status: 'simulated', commandId: String(p.commandId) }),
    committed: (_n, p) => {
      const refused = conflict(p);
      if (refused) return refused;
      version += 1;
      name = String(p.name);
      return result({ status: 'committed', commandId: String(p.commandId), events: [{ type: 'customer.updated', stream: 'sales.customer/c1:cust-1', data: {} }] });
    },
  });
  const { user, router } = open(`/records/customer/cust-1/do/${UPDATE_CUSTOMER}?expected=1`, client);
  await waitFor(() => expect(screen.getByLabelText(/^Name/)).toHaveValue('Old name'), patiently);
  const rename = async (text: string) => {
    await user.clear(screen.getByLabelText(/^Name/));
    await user.type(screen.getByLabelText(/^Name/), text);
    await user.tab();
    await settle();
  };
  const save = async () => {
    await user.click(await screen.findByRole('button', { name: label(UPDATE_CUSTOMER) }));
    await answered(label(UPDATE_CUSTOMER));
  };
  return { client, server, user, router, rename, save, savedName: () => name };
}

describe('#812 a corrected change after a lost answer whose send was committed (third review of #871)', () => {
  it('Edit customer: the form takes the new version and says so; the next press saves the correction', async () => {
    const { client, server, router, rename, save, savedName } = await editCustomer();
    // The press comes before the preview of the correction is answered; the next test has the press after it.
    const simulate = client.simulate.getMockImplementation()!;
    client.simulate.mockImplementation((command, payload, ...rest) =>
      payload.name === 'Acme Holding' && Number(payload.expectedVersion) === 1 ? new Promise<CommandResult>(() => {}) : simulate(command, payload, ...rest),
    );
    await rename('Acme');
    server.loseNextAnswer();
    await save();
    await screen.findByText(NO_ANSWER, {}, patiently);
    await rename('Acme Holding');

    await save();

    const notice = await screen.findByText('What you sent before was saved. Your changes since then were not.', {}, patiently);
    expect(sentField(client, 'name'), 'the correction is not sent with the old version').toEqual(['Acme']);
    expect(notice).toHaveTextContent(
      'What you sent before was saved. Your changes since then were not. They are still on the form, with the record as it is now: send it again to save them.',
    );
    expect(screen.getByLabelText(/^Name/)).toHaveValue('Acme Holding');
    expect(screen.queryByText(CONFLICT)).not.toBeInTheDocument();
    expect(router.state.location.pathname).toBe(`/records/customer/cust-1/do/${UPDATE_CUSTOMER}`);

    await save();

    await waitFor(() => expect(router.state.location.pathname).toBe('/records/customer/cust-1'), patiently);
    expect(sentField(client, 'name')).toEqual(['Acme', 'Acme Holding']);
    expect(sentField(client, 'expectedVersion')).toEqual([1, 2]);
    expect(savedName()).toBe('Acme Holding');
    expect(await screen.findByLabelText('Landed', {}, patiently)).toHaveTextContent('"en":"Saved"');
  });

  it.each([
    ['the new preview answers', false],
    ['the new preview gets no answer', true],
  ])('Edit customer: a version conflict the preview showed before the press is gone once the form took the new version: %s', async (_, lost) => {
    const { client, server, rename, save } = await editCustomer();
    const answer = client.simulate.getMockImplementation()!;
    client.simulate.mockImplementation((...sent) => (lost && Number((sent[1] as CommandPayload).expectedVersion) === 2 ? Promise.reject(new Error('no network')) : answer(...sent)));
    await rename('Acme');
    server.loseNextAnswer();
    await save();
    await screen.findByText(NO_ANSWER, {}, patiently);
    await rename('Acme Holding');
    // The earlier send moved the customer to version 2, so the preview of the correction, still of version 1, is refused.
    expect(await screen.findAllByText(CONFLICT, {}, patiently)).not.toHaveLength(0);

    await save();

    const notice = await screen.findByText('What you sent before was saved. Your changes since then were not.', {}, patiently);
    expect(notice).toHaveTextContent('send it again to save them');
    expect(sentField(client, 'name')).toEqual(['Acme']);
    // The notice says to send it again; the form must not also say to reload.
    await waitFor(() => expect(client.simulate.mock.lastCall![1]).toMatchObject({ expectedVersion: 2, name: 'Acme Holding' }), patiently);
    await settle();
    expect(screen.queryAllByText(CONFLICT)).toHaveLength(0);
  });

  it('a posted invoice: the correction is not posted; the form says it was posted as SI-1, links it, and asks before it is left', async () => {
    const client = fakeClient();
    let n = 0;
    const server = approvalServer(client, {
      hold: () => false,
      committed: (_n, p) => {
        const no = `SI-${++n}`;
        return result({
          status: 'committed',
          commandId: String(p.commandId),
          events: [{ type: 'sales.invoice-posted', stream: `sales.invoice/c1:${no}`, data: {} }],
          journalLines: [{ account: '1200', debit: '100.00', credit: '0' } as never],
          numbers: [{ series: 'SI', number: no, preview: false }],
        });
      },
    });
    const { user, router } = open('/views/sales.invoice', client);
    await user.type(await screen.findByRole('combobox', { name: /^Customer/ }, patiently), 'Test Customer One');
    await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
    if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
    await user.type(screen.getAllByLabelText(/^Description/)[0]!, 'Consulting');
    const price = async (text: string) => {
      const field = screen.getAllByLabelText(/^Unit price/)[0]!;
      await user.clear(field);
      await user.type(field, text);
      await user.tab();
      await settle();
    };
    const postIt = async () => {
      await user.click(await screen.findByRole('button', { name: label(POST) }));
      await answered(label(POST));
    };
    await price('100');
    server.loseNextAnswer();
    await postIt();
    await screen.findByText(NO_ANSWER, {}, patiently);
    await price('120');

    await postIt();

    const notice = await screen.findByText(/What you sent before was posted as SI-1\. Your changes since then were not\./, {}, patiently);
    const prices = () => client.execute.mock.calls.map(([, p]) => String(((p as Record<string, unknown>).lines as Record<string, unknown>[])[0]!.unitPrice));
    expect(prices(), 'only the first price was posted').toEqual(['100']);
    expect(screen.getAllByLabelText(/^Unit price/)[0]).toHaveValue('120.00');
    expect(router.state.location.pathname).toBe('/views/sales.invoice');

    // Its link opens SI-1, but the form is not clean: leaving asks first.
    await user.click(within(notice).getByRole('link', { name: 'Open SI-1' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Leave without posting?' });
    await user.click(within(ask).getByRole('button', { name: 'Stay' }));
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(screen.getAllByLabelText(/^Unit price/)[0]).toHaveValue('120.00');
    await user.click(within(notice).getByRole('link', { name: 'Open SI-1' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave' }));
    await waitFor(() => expect(router.state.location.pathname).toBe('/records/sales-invoice/SI-1'), patiently);
    expect(prices()).toEqual(['100']);
  });
});
