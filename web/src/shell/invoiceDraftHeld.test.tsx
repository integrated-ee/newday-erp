import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider } from 'react-router';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandResult } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView, POST, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// #812 after #350 (coordinator, review of #871): the invoice form's *Save draft* held for a person's approval. The form
// says it waits, with the link to the queue, keeps its values and lands nowhere (there is no draft yet); saving the same
// content again asks about the same approval (the same command id), other content is another save with a new id; a
// rejection shows on the next save and the one after is a new save. And after a held *posting* from a new form, *Save
// draft* is off until a value changes: the content waits for its posting's approval. The server is a stand-in with the
// kernel's answers (test/approvalServer.ts).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const customers: LookupOption[] = [{ id: 'cust-1', label: 'Test Customer One', detail: '10000001' }];
const NEW_ID = '00000000-0000-4000-8000-0000003500aa';
const catalog = draftCatalog();

const savedDraft = (): CommandResult =>
  result({ status: 'committed', events: [{ type: 'sales.invoice-draft-saved', stream: `sales.invoice-draft/c1:${NEW_ID}`, data: { draftId: NEW_ID } }] });

function open(holds: string) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => (entity === 'customer' ? customers.filter((o) => o.label.toLowerCase().includes(text.toLowerCase())) : []));
  client.getRecord.mockResolvedValue(null);
  const server = approvalServer(client, {
    hold: (command) => command === holds,
    committed: (command, payload) => (command === SAVE ? savedDraft() : result({ status: 'committed', commandId: String(payload.commandId) })),
  });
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
const save = () => screen.findByRole('button', { name: 'Save draft' });
const off = (button: HTMLElement) => button.hasAttribute('disabled') || button.getAttribute('aria-disabled') === 'true';
const description = () => screen.getAllByLabelText(/^Description/)[0]!;

async function fill({ user }: Opened, text = 'Consulting') {
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
  if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
  await user.type(description(), text);
  await user.tab();
}

/** Clicks Save draft and waits until that save has been answered. */
async function saveDraft(o: Opened) {
  const before = o.client.execute.mock.calls.length;
  await o.user.click(await save());
  await waitFor(() => expect(o.client.execute).toHaveBeenCalledTimes(before + 1));
  await settle();
}

async function edit({ user }: Opened, text: string) {
  await user.clear(description());
  await user.type(description(), text);
  await user.tab();
  await settle();
}

describe('#812 Save draft held for approval', () => {
  it('says it waits, with the queue link, keeps the values and lands nowhere; saved again unchanged it asks about the same approval', async () => {
    const o = open(SAVE);
    await fill(o);

    await saveDraft(o);

    expect(await screen.findByText(/Waiting for approval: nothing changes until a person approves it\./)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the queue' })).toBeInTheDocument();
    expect(o.router.state.location.pathname, 'no draft to land on yet').toBe('/views/sales.invoice');
    expect(description()).toHaveValue('Consulting');

    await saveDraft(o);

    expect(await o.server.answers()).toEqual(['approval-1', 'approval-1']);
    const [first, second] = o.server.executedIds();
    expect(second).toBe(first);
    expect(o.server.approvals.size).toBe(1);
  });

  it('other content after the hold is another save, with a new command id; the notice says the earlier one still waits', async () => {
    const o = open(SAVE);
    await fill(o);
    await saveDraft(o);

    await edit(o, 'Consulting and travel');
    expect(await screen.findByText(/What you sent earlier still waits for approval; the changes since are not part of it\./)).toBeInTheDocument();
    await saveDraft(o);

    expect(await o.server.answers()).toEqual(['approval-1', 'approval-2']);
    const [first, second] = o.server.executedIds();
    expect(second).not.toBe(first);
    expect(await screen.findByText(/What you sent before the last change still waits for approval too\./)).toBeInTheDocument();
  });

  it('rejected: the next save shows the rejection and no longer says it waits; the one after is a new save', async () => {
    const o = open(SAVE);
    await fill(o);
    await saveDraft(o);
    o.server.rejectAll();

    await saveDraft(o);
    expect((await screen.findAllByText(/approval\.rejected/)).length).toBeGreaterThan(0);
    expect(screen.queryByText(/Waiting for approval/)).not.toBeInTheDocument();

    await saveDraft(o);
    expect(await o.server.answers()).toEqual(['approval-1', 'approval.rejected', 'approval-2']);
    const ids = o.server.executedIds();
    expect(ids[2]).not.toBe(ids[0]);
  });
});

describe('#812 after a held posting from a new form', () => {
  it('Save draft is off until a value changes', async () => {
    const o = open(POST);
    await fill(o);
    expect(off(await save()), 'a new form with content can be saved').toBe(false);

    await o.user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(o.client.execute).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/Waiting for approval/)).toBeInTheDocument();
    expect(o.client.execute.mock.calls[0]![0]).toBe(POST);

    expect(off(await save()), 'the content waits for its posting').toBe(true);
    await edit(o, 'Consulting and travel');
    await waitFor(async () => expect(off(await save())).toBe(false));
  });
});
