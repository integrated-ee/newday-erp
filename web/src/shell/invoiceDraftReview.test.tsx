// Review of #876 (docs/specs/sales-invoice-drafts.md, Web): the record action page's version at its real address with
// ?expected=, a lost answer to the save of a new draft, today's date entered on purpose on an opened draft, and Save draft
// and Post in the same tick. Seeded from the reviewer's probes.
import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider, useLocation } from 'react-router';
import type { Company } from '../api/client';
import { serializeCommand } from '../api/serialize';
import type { AuthUser } from '../auth/auth';
import type { RecordData } from '../contracts/types';
import { formatDate } from '../format/date';
import { fakeClient, result } from '../test/fixtures';
import { DISCARD, DRAFT_ID, draftCatalog, draftInvoiceView, draftListView, draftRecordData, ENTITY, POST, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const TODAY = '2026-12-22';
const catalog = draftCatalog();
const UPDATE_CUSTOMER = 'customer.update';
const label = (name: string) => catalog.commands.find((c) => c.name === name)!.label.en;

function Shell() {
  const location = useLocation();
  return (
    <>
      <output aria-label="Location">{location.pathname}</output>
      <Outlet />
    </>
  );
}

type Client = ReturnType<typeof fakeClient>;

function open(path: string, client: Client, record?: RecordData) {
  client.lookup.mockImplementation(async (entity) => (entity === 'customer' ? [{ id: 'cust-1', label: 'Test Customer One' }] : []));
  if (record) client.getRecord.mockImplementation(async (entity) => (entity === record.entity ? record : null));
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
        element: <Shell />,
        children: [
          { path: '/views/:id', element: <ViewPage /> },
          { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
          { path: '/records/:entity/:id', element: <p>Record page</p> },
        ],
      },
    ],
    { initialEntries: [path] },
  );
  return { router, ...renderIn(<RouterProvider router={router} />) };
}

type User = ReturnType<typeof open>['user'];

async function pickCustomer(user: User) {
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
}

const saveButton = () => screen.findByRole('button', { name: 'Save draft' });
const postButton = () => screen.findByRole('button', { name: label(POST) });
const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 60)));

/** The n-th payload executed with `command`, as the wire carries it. */
function sent(client: Client, command: string, n = 0): Record<string, unknown> {
  const call = client.execute.mock.calls.filter(([name]) => name === command)[n];
  expect(call, `${command} was executed ${n + 1} times`).toBeDefined();
  return JSON.parse(serializeCommand(catalog.commands.find((c) => c.name === command)!, call![1])) as Record<string, unknown>;
}

/** A draft record at `version`, as GET /records returns it for the draft `id`. */
const draftAt = (id: string, version: number): RecordData => ({ ...draftRecordData({ id }, version), id, stream: `sales.invoice-draft/c1:${id}` });

const failedToFetch = () => new TypeError('Failed to fetch');

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date(`${TODAY}T10:00:00Z`));
});
afterEach(() => vi.useRealTimers());

describe('the record action page at its real address with ?expected=', () => {
  /** The draft was at version 1 on the record page; a colleague saved 9 pieces since, so it is at version 2. */
  const changed = () => {
    const stored = draftRecordData({}, 2);
    (stored.values.lines as Record<string, unknown>[])[0]!.quantity = '9';
    return stored;
  };
  const conflict = (version: number) => ({
    ...result({ status: 'refused' }),
    errors: [{ code: 'sales.invoice-draft-version-conflict', message: `The draft is at version ${version}; reload it and try again.`, field: 'draftVersion', rule: 'draft-version-current', suggestion: null }],
  });

  it.each([
    ['Post', POST],
    ['Save draft', SAVE],
  ])('the draft opened in the invoice form shows version 2 and %s sends version 2, so reloading after a conflict works', async (_, command) => {
    const client = fakeClient();
    client.execute.mockImplementation(async (_name, payload) => (Number((payload as Record<string, unknown>).draftVersion) === 2 ? result({ status: 'committed', events: [] }) : conflict(2)));
    const { user } = open(`/records/${ENTITY}/${DRAFT_ID}/do/${POST}?expected=1`, client, changed());
    await waitFor(() => expect(screen.getAllByLabelText(/^Description/)[0]).toHaveValue('Consulting'));
    expect(screen.getAllByLabelText(/^Quantity/)[0]).toHaveValue('9');

    if (command === SAVE) {
      await user.type(screen.getByLabelText(/^Reference/), 'PO 7');
      await user.tab();
    }
    await user.click(command === SAVE ? await saveButton() : await postButton());
    await settle();

    expect(sent(client, command).draftVersion).toBe(2);
    expect(screen.queryByText(/reload it and try again/)).not.toBeInTheDocument();
  });

  it('another edit form, Change customer, sends the version of the customer it shows', async () => {
    const client = fakeClient();
    const customer: RecordData = {
      id: 'cust-1',
      entity: 'customer',
      stream: 'sales.customer/c1:cust-1',
      version: 2,
      values: { id: 'cust-1', name: 'Renamed Customer', postingGroup: 'DOMESTIC', paymentTermsDays: 14, blocked: false },
    };
    const { user } = open(`/records/customer/cust-1/do/${UPDATE_CUSTOMER}?expected=1`, client, customer);
    await waitFor(() => expect(screen.getByLabelText(/^Name/)).toHaveValue('Renamed Customer'));

    await user.click(await screen.findByRole('button', { name: label(UPDATE_CUSTOMER) }));
    await settle();

    expect(sent(client, UPDATE_CUSTOMER).expectedVersion).toBe(2);
  });

  it('an action that shows no content, Discard draft, still checks against the version the record page showed', async () => {
    const client = fakeClient();
    const { user } = open(`/records/${ENTITY}/${DRAFT_ID}/do/${DISCARD}?expected=1`, client, changed());

    await user.click(await screen.findByRole('button', { name: label(DISCARD) }));
    await settle();

    expect(sent(client, DISCARD).draftVersion).toBe(1);
  });
});

describe('a lost answer to the save of a new draft', () => {
  /** The first save's answer is lost; every later command commits. The draft is found when `made`. */
  function lostOnce(made: boolean) {
    const client = fakeClient();
    let first: string | undefined;
    client.execute.mockImplementation(async (command, payload) => {
      if (command === SAVE && first === undefined) {
        first = String((payload as Record<string, unknown>).commandId);
        throw failedToFetch();
      }
      return result({ status: 'committed', events: [] });
    });
    client.getRecord.mockImplementation(async (entity, id) => (made && entity === ENTITY && id === first ? draftAt(id, 1) : null));
    return { client, first: () => first! };
  }

  it('the save made the draft: the next save changes that draft under a new command id and lands on it', async () => {
    const { client, first } = lostOnce(true);
    const { user, router } = open('/views/sales.invoice', client);
    await pickCustomer(user);
    await user.click(await saveButton());
    await settle();
    expect(screen.getByText(/^No answer from the server/)).toBeInTheDocument();

    await user.click(await saveButton());
    await settle();

    expect(client.getRecord).toHaveBeenCalledWith(ENTITY, first(), 'c1');
    const second = sent(client, SAVE, 1);
    expect([second.draftId, second.draftVersion]).toEqual([first(), 1]);
    expect(second.commandId).not.toBe(first());
    expect(router.state.location.pathname).toBe(`/records/${ENTITY}/${first()}`);
  });

  it('the save made the draft: posting the form closes it', async () => {
    const { client, first } = lostOnce(true);
    const { user } = open('/views/sales.invoice', client);
    await pickCustomer(user);
    await user.click(await saveButton());
    await settle();

    await user.click(await postButton());
    await settle();

    const post = sent(client, POST);
    expect([post.draftId, post.draftVersion]).toEqual([first(), 1]);
  });

  it('the save made nothing: the same content goes again under the same command id, other content under a new one', async () => {
    const { client } = lostOnce(false);
    // The first two saves lose their answers, so the form is still there for the third.
    client.execute.mockImplementation(async (command) => {
      if (command === SAVE && client.execute.mock.calls.filter(([n]) => n === SAVE).length <= 2) throw failedToFetch();
      return result({ status: 'committed', events: [] });
    });
    const { user } = open('/views/sales.invoice', client);
    await pickCustomer(user);
    await user.click(await saveButton());
    await settle();
    await user.click(await saveButton());
    await settle();
    const [one, two] = [sent(client, SAVE, 0), sent(client, SAVE, 1)];
    expect(two.commandId, 'a retry of the same content reuses the id').toBe(one.commandId);
    expect(two.draftId ?? null).toBeNull();

    await user.type(screen.getByLabelText(/^Reference/), 'PO 7');
    await user.tab();
    await user.click(await saveButton());
    await settle();

    const three = sent(client, SAVE, 2);
    expect(three.reference).toBe('PO 7');
    expect(three.commandId, 'other content never goes under an id that may have been used').not.toBe(one.commandId);
  });

  it('the lookup fails: nothing is sent and the form says the request failed', async () => {
    const { client } = lostOnce(true);
    client.getRecord.mockRejectedValue(failedToFetch());
    const { user } = open('/views/sales.invoice', client);
    await pickCustomer(user);
    await user.click(await saveButton());
    await settle();

    await user.click(await saveButton());
    await settle();
    await user.click(await postButton());
    await settle();

    expect(client.execute.mock.calls.map(([name]) => name)).toEqual([SAVE]);
    expect(screen.getByText(/^No answer from the server/)).toBeInTheDocument();
  });
});

describe('today entered on purpose on an opened draft', () => {
  it('turns Save draft on, and the draft keeps the date', async () => {
    const client = fakeClient();
    const { user } = open(`/records/${ENTITY}/${DRAFT_ID}/do/${POST}`, client, draftRecordData());
    await waitFor(() => expect(screen.getAllByLabelText(/^Description/)[0]).toHaveValue('Consulting'));
    await settle();
    expect(await saveButton(), 'an opened draft without a change').toBeDisabled();

    const date = screen.getByLabelText(/^Posting date/);
    await user.clear(date);
    await user.type(date, formatDate(TODAY, 'en'));
    await user.tab();
    await settle();

    expect(await saveButton()).toBeEnabled();
    await user.click(await saveButton());
    await settle();
    expect(sent(client, SAVE).postingDate).toBe(TODAY);
  });
});

describe('Save draft and Post in the same tick', () => {
  it.each([
    ['Save draft', SAVE, POST],
    ['Post', POST, SAVE],
  ])('%s clicked first: only it is sent, and nothing else while it runs', async (_, first, second) => {
    const client = fakeClient();
    let answer: (() => void) | undefined;
    client.execute.mockImplementation(
      () =>
        new Promise((resolve) => {
          answer = () => resolve({ ...result({ status: 'refused' }), errors: [{ code: 'customer.not-found', message: 'No such customer.', field: 'customerId', rule: 'customer-exists', suggestion: null }] });
        }),
    );
    const { user } = open('/views/sales.invoice', client);
    await pickCustomer(user);
    const button = (command: string) => (command === SAVE ? saveButton() : postButton());
    const [a, b] = [await button(first), await button(second)];

    // The same tick: before React has rendered either button disabled.
    a.click();
    b.click();
    await settle();
    expect(b).toBeDisabled();
    await user.keyboard('{Control>}{Enter}{/Control}');
    await settle();

    expect(client.execute.mock.calls.map(([name]) => name)).toEqual([first]);
    await act(async () => answer?.());
  });
});
