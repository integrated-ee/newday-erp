import { screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { MockServer } from '../../mock/handlers';
import type { CommandPayload } from '../api/client';
import { HttpApiClient } from '../api/http';
import { AppFrame } from '../shell/AppFrame';
import { HomePage } from '../shell/pages';
import { SessionProvider } from '../shell/session';
import { renderIn } from '../test/render';
import { ApprovalPage } from './pages';

/*
 * Spec docs/specs/approval-review-card.md, RV34, RV34a (erratum #885) and RVA44 (#116), written with the implementation: in an
 * archived company only the request to take it out of the archive can be answered, and the app then shows that it is out,
 * whoever answered it. The app's frame, session and pages over the mock server, for the person who approves and the one who asked.
 */

const ASKER = 'admin@dev';
const APPROVER = 'second-admin@dev';
/** One more person who may archive a company: nobody approves what they may not do themselves (PE56). */
vi.mock('../auth/devUsers', async (original) => {
  const { DEV_USERS } = await original<typeof import('../auth/devUsers')>();
  return { DEV_USERS: [...DEV_USERS, { ...DEV_USERS.find((u) => u.email === 'admin@dev')!, email: 'second-admin@dev', name: 'Second admin' }] };
});
const BANNER = 'This company is archived. Everything can be looked at; nothing can be changed.';
const ACTIONS = ['Approve', 'Reject', 'Withdraw'];

/** Who is signed in: the same object at every render, as the session makes its client from it. */
const signedIn: { auth: unknown } = { auth: null };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => signedIn.auth }));

/**
 * The server of the test, and what was read from it; `losing` keeps the answer to an approval from arriving, once, and
 * `unreadable` every answer to a read of a request.
 */
let server: MockServer;
let reads: string[];
let losing: boolean;
let unreadable: boolean;
const fetchOver: typeof fetch = async (url, init) => {
  const path = String(url);
  if ((init?.method ?? 'GET') === 'GET') reads.push(path);
  if (unreadable && path.startsWith('/approvals/')) throw new TypeError('Failed to fetch');
  const headers = Object.fromEntries([...new Headers(init?.headers)].map(([name, value]) => [name.toLowerCase(), value]));
  // The mock seeds one admin's role: the second one may run the same commands.
  if (path === '/me/commands') headers.authorization = `Bearer dev:${ASKER}`;
  const { status, body } = server.handle({ method: init?.method ?? 'GET', url: path, headers, body: String(init?.body ?? '') });
  if (losing && path === '/commands/approval.approve') {
    losing = false;
    throw new TypeError('Failed to fetch');
  }
  return new Response(body === null ? null : JSON.stringify(body), { status });
};

const clientOf = (person: string) => new HttpApiClient({ baseUrl: '', getToken: async () => `dev:${person}`, fetch: fetchOver });
const asker = () => clientOf(ASKER);
const payload = (more: Record<string, unknown> = {}): CommandPayload => ({ commandId: crypto.randomUUID(), ...more });

beforeEach(async () => {
  server = new MockServer();
  reads = [];
  losing = false;
  unreadable = false;
  vi.stubGlobal('fetch', fetchOver);
  window.localStorage.clear();
  window.localStorage.setItem('newday.company', 'demo');
  await holds('company.unarchive', 'customer.create');
});
afterEach(() => vi.unstubAllGlobals());

/** From now on these commands of a person wait for another person. */
const holds = (...commands: string[]) =>
  asker().execute('policy.update', payload({ rules: commands.map((command) => ({ code: command, actorKind: 'person', command, level: 'approval-required' })) }), 'demo');

/** The asker sends a command that waits: to unarchive the company, unless the test says otherwise. */
async function asked(command = 'company.unarchive', input: Record<string, unknown> = {}): Promise<string> {
  const { approvalId } = await asker().execute(command, payload({ provenance: { reason: 'Back in use' }, ...input }), 'demo');
  return approvalId!;
}
const archive = () => asker().execute('company.archive', payload(), 'demo');

/** Opens a card in the app as `person`. */
function openAs(person: string, approvalId: string) {
  const user = { id: person, name: person, email: person, tenant: 'dev', scopes: [], accessToken: `dev:${person}` };
  signedIn.auth = { user, service: { kind: 'dev', getUser: async () => user }, loading: false, signOut: async () => {}, signInAgain: async () => {} };
  const router = createMemoryRouter(
    [
      {
        element: (
          <SessionProvider apiBaseUrl="">
            <AppFrame />
          </SessionProvider>
        ),
        children: [
          { path: '/', element: <HomePage /> },
          { path: '/approvals/:approvalId', element: <ApprovalPage /> },
        ],
      },
    ],
    { initialEntries: [`/approvals/${approvalId}`] },
  );
  return renderIn(<RouterProvider router={router} />);
}

const offered = () => ACTIONS.filter((name) => screen.queryByRole('button', { name }));

describe('the request to take the company out of the archive', () => {
  it.each([
    ['its answer comes', false],
    ['its answer is lost', true],
  ])('is approved in there, and the company is archived no more, when %s', async (_, lost) => {
    await archive();
    const { user } = openAs(APPROVER, await asked());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled());
    expect(offered()).toEqual(['Approve', 'Reject']);
    expect(screen.getByText(BANNER)).toBeInTheDocument();

    losing = lost;
    await user.click(screen.getByRole('button', { name: 'Approve' }));

    expect(await screen.findByText('Approved: Unarchive company.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText(BANNER)).toBeNull());
  });

  it('is rejected in there: the company stays archived', async () => {
    await archive();
    const { user } = openAs(APPROVER, await asked());
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: 'Reject request' }));

    expect(await screen.findByText('Rejected: Unarchive company. Nothing was changed.')).toBeInTheDocument();
    expect(screen.getByText(BANNER)).toBeInTheDocument();
  });

  it('is withdrawn in there by the one who asked', async () => {
    await archive();
    const { user } = openAs(ASKER, await asked());
    const withdraw = await screen.findByRole('button', { name: 'Withdraw' });
    expect(offered()).toEqual(['Withdraw']);
    await user.click(withdraw);
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: 'Withdraw request' }));

    expect(await screen.findByText('Withdrawn: Unarchive company. Nothing was changed.')).toBeInTheDocument();
  });
});

describe('any other request waits until the company is out of the archive', () => {
  const customer = { command: 'customer.create', input: () => payload({ customerId: crypto.randomUUID(), name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC' }) };
  const unarchive = { command: 'company.unarchive', input: () => payload() };

  it.each([
    ['one that has nothing to do with it', [customer]],
    ['to unarchive and something else', [unarchive, customer]],
    ['something else and to unarchive', [customer, unarchive]],
    ['to unarchive, twice', [unarchive, unarchive]],
  ])('%s', async (_, commands) => {
    const plan = { planId: crypto.randomUUID(), steps: commands.map(({ command, input }) => ({ command, input: input() })) };
    const body = JSON.stringify(plan);
    const headers = { authorization: `Bearer dev:${ASKER}`, 'x-company-id': 'demo' };
    const waiting = server.handle({ method: 'POST', url: '/plans', headers, body }).body as { policy: { approvalId: string } };
    await archive();

    const { unmount } = openAs(APPROVER, waiting.policy.approvalId);
    await waitFor(() => expect(screen.getByRole('region', { name: 'What happens if you approve' })).toHaveTextContent('This company is archived: Approve cannot change anything in it.'));
    expect(offered()).toEqual([]);
    unmount();

    openAs(ASKER, waiting.policy.approvalId);
    expect(await screen.findByText(/^This is your own request/)).toBeInTheDocument();
    expect(offered()).toEqual([]);
  });
});

// RVA44: the app shows what an approval did also when no answer said so.
describe('what the app knows is read again', () => {
  it.each([
    ['company.unarchive', true],
    ['company.archive', false],
  ] as const)('when somebody else has approved %s: the banner is right, and the app stays in the company', async (command, archived) => {
    if (archived) await archive();
    else await holds(command);
    const approvalId = await asked(command);
    const { user } = openAs(ASKER, approvalId);
    const withdraw = await screen.findByRole('button', { name: 'Withdraw' });
    expect(screen.queryByText(BANNER) !== null).toBe(archived);

    await clientOf(APPROVER).execute('approval.approve', payload({ approvalId }), 'demo');
    await user.click(withdraw);
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: 'Withdraw request' }));

    expect(await screen.findByText('Second admin has approved this request.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText(BANNER) !== null).toBe(!archived));
    // Not moved to another company, as after an archive of one's own (company-archive CA53): the card is about this one.
    expect(screen.getByText('Second admin has approved this request.')).toBeInTheDocument();
    expect(screen.queryByText(/^You have archived/)).toBeNull();
  });

  it.each([
    [ASKER, 'Withdraw', 'Withdraw request', null],
    [APPROVER, 'Reject', 'Reject request', 'This company is archived: Reject cannot change anything in it.'],
  ])('when the company was archived since the card was opened, and the request still waits: %s sees no more actions', async (person, press, send, refusal) => {
    const { user } = openAs(person, await asked('customer.create', { customerId: crypto.randomUUID(), name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC' }));
    await user.click(await screen.findByRole('button', { name: press }));
    await archive();
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: send }));

    // The app's banner, and what the press is answered with, which has the focus.
    await waitFor(() => expect(screen.getAllByText(BANNER)).toHaveLength(refusal ? 1 : 2));
    expect(document.activeElement).toHaveTextContent(refusal ?? BANNER);
    expect(offered()).toEqual([]);
    expect(screen.getByText('Waiting for approval')).toBeInTheDocument();
  });

  it('when the company was archived, and the request cannot be read at once: says so when it can', async () => {
    const { user } = openAs(ASKER, await asked('customer.create', { customerId: crypto.randomUUID(), name: 'Saare Kala OÜ', postingGroup: 'DOMESTIC' }));
    await user.click(await screen.findByRole('button', { name: 'Withdraw' }));
    await archive();
    unreadable = true;
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: 'Withdraw request' }));
    expect(await screen.findByText(/^There is no connection, so we do not know yet/)).toBeInTheDocument();

    unreadable = false;
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(screen.getAllByText(BANNER)).toHaveLength(2));
    expect(screen.queryByText(/^There is no connection/)).toBeNull();
    expect(offered()).toEqual([]);
  });

  it.each([
    ['its answer comes', false],
    ['its answer is lost', true],
  ])('when a feature is switched on, and %s: the contracts', async (_, lost) => {
    await holds('feature.enable');
    const { user } = openAs(APPROVER, await asked('feature.enable', { feature: 'planning' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled());
    const before = reads.filter((path) => path === '/contracts').length;

    losing = lost;
    await user.click(screen.getByRole('button', { name: 'Approve' }));

    await screen.findByText(/^Approved: /);
    await waitFor(() => expect(reads.filter((path) => path === '/contracts')).toHaveLength(before + 1));
  });
});
