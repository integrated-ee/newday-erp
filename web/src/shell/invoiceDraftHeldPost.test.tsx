import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider } from 'react-router';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandResult } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView, draftRecordData, ENTITY, POST, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// #812 after #350, second review of #871 (minor 5): a new invoice's *Save draft* held for approval, then *Post* from the
// still open form. The held save's command id is the new draft's id, so the posting looks the draft up first, as after a
// lost answer: approved meanwhile, the draft exists and the posting closes it (its id and version go with the posting);
// still waiting, the posting goes without a draft. A posting held too says that the save still waits as well. From the
// reviewer's probe Probe.drafts.test.tsx, with its findings turned into assertions.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const customers: LookupOption[] = [{ id: 'cust-1', label: 'Test Customer One', detail: '10000001' }];
const catalog = draftCatalog();

const savedDraft = (id: string): CommandResult =>
  result({ status: 'committed', events: [{ type: 'sales.invoice-draft-saved', stream: `sales.invoice-draft/c1:${id}`, data: { draftId: id } }] });

function open(holds: readonly string[]) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => (entity === 'customer' ? customers.filter((o) => o.label.toLowerCase().includes(text.toLowerCase())) : []));
  const server = approvalServer(client, {
    hold: (command) => holds.includes(command),
    committed: (command, payload) => (command === SAVE ? savedDraft(String(payload.commandId)) : result({ status: 'committed', commandId: String(payload.commandId) })),
  });
  // A new draft's id is its save's command id: it exists once a person approved that save.
  client.getRecord.mockImplementation(async (entity, id) => (entity === ENTITY && server.approvals.get(id)?.status === 'approved' ? { ...draftRecordData({}, 1), id } : null));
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
          { path: '/records/:entity/:id', element: <p>Record page</p> },
        ],
      },
    ],
    { initialEntries: ['/views/sales.invoice'] },
  );
  return { client, server, router, ...renderIn(<RouterProvider router={router} />) };
}

type Opened = ReturnType<typeof open>;

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));
const description = () => screen.getAllByLabelText(/^Description/)[0]!;

async function fill({ user }: Opened, text = 'Consulting') {
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
  if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
  await user.type(description(), text);
  await user.tab();
}

/** Clicks the button and waits until its execute has been answered. */
async function click(o: Opened, name: string) {
  const before = o.client.execute.mock.calls.length;
  await o.user.click(await screen.findByRole('button', { name }));
  await waitFor(() => expect(o.client.execute.mock.calls.length).toBeGreaterThan(before));
  await settle();
}

/** The payloads of the executes of `command`, in order. */
const sent = (o: Opened, command: string) => o.client.execute.mock.calls.filter(([name]) => name === command).map(([, payload]) => payload as Record<string, unknown>);

describe('#812 a held Save draft, then Post from the open form (second review of #871)', () => {
  it('the save was approved meanwhile: the posting closes that draft, with its id and version', async () => {
    const o = open([SAVE]);
    await fill(o);
    await click(o, 'Save draft');
    await screen.findByText(/Waiting for approval/);
    const saveId = String(sent(o, SAVE)[0]!.commandId);
    o.server.approveAll();

    await click(o, 'Post sales invoice');

    const posting = sent(o, POST)[0]!;
    expect(posting.draftId, 'the approved save made the draft the posting closes').toBe(saveId);
    expect(posting.draftVersion).toBe(1);
    expect(o.client.getRecord).toHaveBeenCalledWith(ENTITY, saveId, 'c1');
  });

  it('the save still waits: the posting looks it up and goes without a draft', async () => {
    const o = open([SAVE]);
    await fill(o);
    await click(o, 'Save draft');
    await screen.findByText(/Waiting for approval/);
    const saveId = String(sent(o, SAVE)[0]!.commandId);

    await click(o, 'Post sales invoice');

    expect(o.client.getRecord).toHaveBeenCalledWith(ENTITY, saveId, 'c1');
    expect(sent(o, POST)[0]!.draftId ?? null).toBeNull();
  });

  it('a posting held as well says the save still waits too', async () => {
    const o = open([SAVE, POST]);
    await fill(o);
    await click(o, 'Save draft');
    await screen.findByText(/Waiting for approval/);

    await click(o, 'Post sales invoice');

    expect(await o.server.answers()).toEqual(['approval-1', 'approval-2']);
    expect(await screen.findByText(/What you sent before the last change still waits for approval too\./)).toBeInTheDocument();
  });

  it('the lookup fails: nothing is posted', async () => {
    const o = open([SAVE]);
    await fill(o);
    await click(o, 'Save draft');
    await screen.findByText(/Waiting for approval/);
    o.client.getRecord.mockRejectedValueOnce(new TypeError('Failed to fetch'));

    await o.user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await settle();

    expect(sent(o, POST)).toEqual([]);
    expect(await screen.findByText(/No answer from the server/)).toBeInTheDocument();
  });
});
