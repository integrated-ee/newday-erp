import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, Outlet, RouterProvider, useLocation } from 'react-router';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandResult } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient, result } from '../test/fixtures';
import { draftCatalog, draftInvoiceView, draftListView, ENTITY, POST, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { ViewPage } from './pages';
import type { Session } from './session';

// #812, third review of #871 (minors 4 and 7): the invoice form's *Save draft* and *Post* around lost answers and holds.
// - Save draft first looks up a posting whose answer was lost. Committed, no draft is saved: the same content is the
//   posting's retry (it lands on SI-1, "Already posted"), other content stays on the form with the notice that SI-1 was
//   posted and no draft was saved. Not committed, the draft is saved, and the form says the posting may still wait.
// - A posting that commits while a Save draft of the form waits for approval says that the save still waits.
// From the reviewer's probe Probe.drafts2.test.tsx (g, h), with its findings turned into assertions.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const customers: LookupOption[] = [{ id: 'cust-1', label: 'Test Customer One', detail: '10000001' }];
const NEW_ID = '00000000-0000-4000-8000-0000003500bb';
const catalog = draftCatalog();

const savedDraft = (): CommandResult =>
  result({ status: 'committed', events: [{ type: 'sales.invoice-draft-saved', stream: `sales.invoice-draft/c1:${NEW_ID}`, data: { draftId: NEW_ID } }] });
const posted = (commandId: string): CommandResult =>
  result({
    status: 'committed',
    commandId,
    events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/c1:SI-1', data: {} }],
    journalLines: [{ account: '1200', debit: '100.00', credit: '0' } as never],
    numbers: [{ series: 'SI', number: 'SI-1', preview: false }],
  });

function Landed() {
  const location = useLocation();
  return <pre aria-label="Landed">{JSON.stringify(location.state)}</pre>;
}

function open(holds: string | null) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => (entity === 'customer' ? customers.filter((o) => o.label.toLowerCase().includes(text.toLowerCase())) : []));
  const server = approvalServer(client, {
    hold: (command) => command === holds,
    committed: (command, payload) => (command === SAVE ? savedDraft() : posted(String(payload.commandId))),
  });
  client.getRecord.mockImplementation(async (entity) => (entity === ENTITY ? null : null));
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
          { path: '/records/:entity/:id', element: <Landed /> },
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
const executed = (o: Opened) => o.client.execute.mock.calls.map(([name]) => name);

async function fill({ user }: Opened, text = 'Consulting') {
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
  if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
  await user.type(description(), text);
  await user.tab();
  await settle();
}

async function edit({ user }: Opened, text: string) {
  await user.clear(description());
  await user.type(description(), text);
  await user.tab();
  await settle();
}

/** Presses a button of the form and waits until the form has its answer (the button is on again, or gone). */
async function press({ user }: Opened, name: string) {
  await user.click(await screen.findByRole('button', { name }));
  await waitFor(
    () => {
      const button = screen.queryByRole('button', { name });
      if (button) expect(button).toBeEnabled();
    },
    { timeout: 4000 },
  );
  await settle();
}

const POST_LABEL = catalog.commands.find((c) => c.name === POST)!.label.en;

describe('#812 Save draft after a posting whose answer was lost (third review of #871, minor 7)', () => {
  it('the posting was committed, the same content: no draft is saved; the form lands on SI-1, already posted', async () => {
    const o = open(null);
    await fill(o);
    o.server.loseNextAnswer();
    await press(o, POST_LABEL);
    expect(screen.getByText(/No answer from the server/)).toBeInTheDocument();

    await press(o, 'Save draft');

    expect(executed(o), 'no draft was saved').toEqual([POST]);
    await waitFor(() => expect(o.router.state.location.pathname).toBe('/records/sales-invoice/SI-1'));
    expect(screen.getByLabelText('Landed')).toHaveTextContent('Already posted as SI-1; nothing new was posted');
  });

  it('the posting was committed, then the content changed: no draft is saved, and the form says SI-1 was posted without the changes', async () => {
    const o = open(null);
    await fill(o);
    o.server.loseNextAnswer();
    await press(o, POST_LABEL);
    await edit(o, 'Consulting, December');

    await press(o, 'Save draft');

    expect(executed(o)).toEqual([POST]);
    const notice = await screen.findByText('What you sent before was posted as SI-1. Your changes since then were not.');
    expect(notice).toHaveTextContent('No draft was saved.');
    expect(notice).toHaveTextContent('Open SI-1');
    expect(description()).toHaveValue('Consulting, December');
    expect(o.router.state.location.pathname).toBe('/views/sales.invoice');
  });

  it('the posting never arrived: the draft is saved, and the landing says the posting may still wait', async () => {
    const o = open(null);
    await fill(o);
    o.server.failNextExecute();
    await press(o, POST_LABEL);

    await press(o, 'Save draft');

    expect(executed(o)).toEqual([POST, SAVE]);
    await waitFor(() => expect(o.router.state.location.pathname).toBe(`/records/${ENTITY}/${NEW_ID}`));
    expect(screen.getByLabelText('Landed')).toHaveTextContent('What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue');
  });
});

describe('#812 a posting that commits while the draft save waits says so (third review of #871, minor 4)', () => {
  it('the save is held, then the posting commits: the landing on SI-1 says the save still waits', async () => {
    const o = open(SAVE);
    await fill(o);
    await press(o, 'Save draft');
    expect(await screen.findByText(/Waiting for approval/)).toBeInTheDocument();

    await press(o, POST_LABEL);

    expect(executed(o)).toEqual([SAVE, POST]);
    await waitFor(() => expect(o.router.state.location.pathname).toBe('/records/sales-invoice/SI-1'));
    expect(screen.getByLabelText('Landed')).toHaveTextContent('Posted SI-1. The draft save you sent before still waits for approval: see the queue');
  });
});
