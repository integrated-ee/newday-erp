import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider, useLocation } from 'react-router';
import type { Company, CommandPayload } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandResult, RecordData } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// #812, fourth review of #871 (3): a change of a record sent from a form whose answer was lost, then corrected and sent
// again, and the earlier send was committed. The form takes the record's new version only when nobody else changed the
// record meanwhile: its version is then the form's moved on by the events the earlier send appended to its stream.
// Someone else changed it, the form keeps its version and does not say to send it again, and the next press is refused
// by the server's version check, which says to reload: what someone else changed is never overwritten unseen, and an
// account nobody saw on this form is never confirmed. (Nobody else: foundEarlier.records.test.tsx, the customer edit.)
// From the reviewer's probes Probe.colleague.test.tsx and Probe.bank.test.tsx, with their findings turned into assertions.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const catalog = draftCatalog();
const UPDATE_CUSTOMER = 'customer.update';
const CONFIRM = 'vendor.confirm-bank-account-change';
const label = (name: string) => catalog.commands.find((c) => c.name === name)!.label.en;

function Landed() {
  const location = useLocation();
  return <pre aria-label="Landed">{JSON.stringify(location.state)}</pre>;
}

type Client = ReturnType<typeof fakeClient>;

function open(path: string, client: Client) {
  client.lookup.mockImplementation(async (entity) => (entity === 'customer' ? [{ id: 'cust-1', label: 'Test Customer One' }] : []));
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: ['sales.post', 'vendor.write'], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views: [draftInvoiceView, draftListView],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: ['sales.post', 'vendor.write'],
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
const FOUND = 'What you sent before was saved. Your changes since then were not.';
/** Waits until the form has the answer to a press of `name` (the button is on again, or the form is gone). */
async function answered(name: string) {
  await waitFor(() => {
    const button = screen.queryByRole('button', { name });
    if (button) expect(button).toBeEnabled();
  }, patiently);
  await settle();
}
const sentField = (client: Client, field: string) => client.execute.mock.calls.map(([, p]) => (p as Record<string, unknown>)[field]);

/** The server's version check (`<entity>.version-conflict`), before and after the kernel's id check. */
const versionCheck = (entity: string, version: () => number) => (p: CommandPayload): CommandResult | null =>
  Number(p.expectedVersion) === version()
    ? null
    : result({
        status: 'refused',
        errors: [{ code: `${entity}.version-conflict`, message: `The ${entity} is at version ${version()}; reload it and try again.`, field: 'expectedVersion' }],
      });

describe('#812 a record someone else changed after a lost answer whose send was committed (fourth review of #871)', () => {
  it('Edit customer: a colleague changed the payment terms meanwhile; the form keeps its version, and the correction is refused, not saved over them', async () => {
    const client = fakeClient();
    let version = 1;
    let name = 'Old name';
    let terms = 14;
    const customer = (): RecordData => ({
      id: 'cust-1',
      entity: 'customer',
      stream: 'sales.customer/c1:cust-1',
      version,
      values: { id: 'cust-1', name, postingGroup: 'DOMESTIC', paymentTermsDays: terms, blocked: false },
    });
    client.getRecord.mockImplementation(async (entity) => (entity === 'customer' ? customer() : null));
    const conflict = versionCheck('customer', () => version);
    const server = approvalServer(client, {
      hold: () => false,
      simulated: (_n, p) => conflict(p) ?? result({ status: 'simulated', commandId: String(p.commandId) }),
      committed: (_n, p) => {
        const refused = conflict(p);
        if (refused) return refused;
        version += 1;
        name = String(p.name);
        terms = Number(p.paymentTermsDays);
        return result({ status: 'committed', commandId: String(p.commandId), events: [{ type: 'customer.updated', stream: 'sales.customer/c1:cust-1', data: {} }] });
      },
    });
    const { router, user } = open(`/records/customer/cust-1/do/${UPDATE_CUSTOMER}?expected=1`, client);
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
    await rename('Acme');
    server.loseNextAnswer();
    await save();
    await screen.findByText(NO_ANSWER, {}, patiently);
    // A colleague changes the payment terms.
    version += 1;
    terms = 30;
    await rename('Acme Holding');

    await save();

    const notice = await screen.findByText(FOUND, {}, patiently);
    expect(notice, 'the form does not hold the record as it is now').not.toHaveTextContent(/send it again/);
    expect(sentField(client, 'name')).toEqual(['Acme']);
    expect(screen.getByLabelText(/^Name/)).toHaveValue('Acme Holding');

    await save();

    expect((await screen.findAllByText('The customer is at version 3; reload it and try again.', {}, patiently)).length).toBeGreaterThan(0);
    expect(sentField(client, 'expectedVersion').every((v) => v === 1), 'only ever the version the form was opened on').toBe(true);
    expect({ version, name, terms }, 'the colleague’s terms stay; the correction is not saved over them').toEqual({ version: 3, name: 'Acme', terms: 30 });
    expect(router.state.location.pathname).toBe(`/records/customer/cust-1/do/${UPDATE_CUSTOMER}`);
  });

  it('Confirm bank accounts: another change was requested meanwhile; the form keeps its version, and the account never seen here is not confirmed', async () => {
    const client = fakeClient();
    let version = 5;
    let pending: string | null = 'EE11 (seen by the person)';
    let inEffect = 'EE00 (old)';
    const vendor = (): RecordData => ({
      id: 'v-1',
      entity: 'vendor',
      stream: 'purchasing.vendor/c1:v-1',
      version,
      values: { id: 'v-1', name: 'Supplier', bankAccountChange: pending ? 'pending' : 'none', pendingBankAccounts: pending, bankAccounts: [] },
    });
    client.getRecord.mockImplementation(async (entity) => (entity === 'vendor' ? vendor() : null));
    const conflict = versionCheck('vendor', () => version);
    const server = approvalServer(client, {
      hold: () => false,
      simulated: (_n, p) => conflict(p) ?? result({ status: 'simulated', commandId: String(p.commandId) }),
      committed: (_n, p) => {
        const refused = conflict(p);
        if (refused) return refused;
        version += 1;
        inEffect = pending ?? inEffect;
        pending = null;
        return result({ status: 'committed', commandId: String(p.commandId), events: [{ type: 'record.saved', stream: 'purchasing.vendor/c1:v-1', data: {} }] });
      },
    });
    const { router, user } = open(`/records/vendor/v-1/do/${CONFIRM}?expected=5`, client);
    const reason = async (text: string) => {
      const field = await screen.findByLabelText(/^Reason/, {}, patiently);
      await user.clear(field);
      await user.type(field, text);
      await user.tab();
      await settle();
    };
    const press = async () => {
      await user.click(await screen.findByRole('button', { name: label(CONFIRM) }));
      await answered(label(CONFIRM));
    };
    await reason('Called back');
    server.loseNextAnswer();
    await press();
    await screen.findByText(NO_ANSWER, {}, patiently);
    // Someone else requests another change, and its callback is recorded.
    version += 2;
    pending = 'EE99 (never seen on this form)';
    await reason('Called back on Monday');

    await press();

    const notice = await screen.findByText(FOUND, {}, patiently);
    expect(notice).not.toHaveTextContent(/send it again/);
    expect(sentField(client, 'expectedVersion')).toEqual([5]);

    await press();

    expect((await screen.findAllByText('The vendor is at version 8; reload it and try again.', {}, patiently)).length).toBeGreaterThan(0);
    expect(sentField(client, 'expectedVersion').every((v) => v === 5), 'only ever the version the form was opened on').toBe(true);
    expect({ inEffect, pending }, 'the account requested meanwhile still waits for its own confirmation').toEqual({
      inEffect: 'EE11 (seen by the person)',
      pending: 'EE99 (never seen on this form)',
    });
    expect(router.state.location.pathname).toBe(`/records/vendor/v-1/do/${CONFIRM}`);
  });
});
