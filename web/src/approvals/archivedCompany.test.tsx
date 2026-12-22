import { screen, waitFor, within } from '@testing-library/react';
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
 * Spec docs/specs/approval-review-card.md, RV34, and company-archive, erratum #885 (#116), written with the implementation: in an
 * archived company only the request to take it out of the archive can be answered, and the app then shows that it is out. The app's
 * frame, session and pages over the mock server, for the person who approves and the one who asked.
 */

const ASKER = 'admin@dev';
const APPROVER = 'accountant@dev';
const BANNER = 'This company is archived. Everything can be looked at; nothing can be changed.';
const ACTIONS = ['Approve', 'Reject', 'Withdraw'];

const auth = { user: '' };
vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    user: { id: auth.user, name: auth.user, email: auth.user, tenant: 'dev', scopes: [], accessToken: `dev:${auth.user}` },
    service: { kind: 'dev', getUser: async () => ({ accessToken: `dev:${auth.user}` }) },
    loading: false,
    signOut: async () => {},
    signInAgain: async () => {},
  }),
}));

/** The server of the test; `losing` keeps the answer to an approval from arriving, once. */
let server: MockServer;
let losing: boolean;
const fetchOver: typeof fetch = async (url, init) => {
  const path = String(url);
  const headers = Object.fromEntries([...new Headers(init?.headers)].map(([name, value]) => [name.toLowerCase(), value]));
  const { status, body } = server.handle({ method: init?.method ?? 'GET', url: path, headers, body: String(init?.body ?? '') });
  if (losing && path === '/commands/approval.approve') {
    losing = false;
    throw new TypeError('Failed to fetch');
  }
  return new Response(body === null ? null : JSON.stringify(body), { status });
};

const asker = () => new HttpApiClient({ baseUrl: '', getToken: async () => `dev:${ASKER}`, fetch: fetchOver });
const payload = (more: Record<string, unknown> = {}): CommandPayload => ({ commandId: crypto.randomUUID(), ...more });

beforeEach(async () => {
  server = new MockServer();
  losing = false;
  vi.stubGlobal('fetch', fetchOver);
  window.localStorage.clear();
  window.localStorage.setItem('newday.company', 'demo');
  const rule = (command: string) => ({ code: command, actorKind: 'person', command, level: 'approval-required' });
  await asker().execute('policy.update', payload({ rules: [rule('company.unarchive'), rule('customer.create')] }), 'demo');
});
afterEach(() => vi.unstubAllGlobals());

/** The asker asks for the command, which waits. */
async function asked(command: string, input: Record<string, unknown> = {}): Promise<string> {
  const { approvalId } = await asker().execute(command, payload({ provenance: { reason: 'Back in use' }, ...input }), 'demo');
  return approvalId!;
}
const archive = () => asker().execute('company.archive', payload(), 'demo');

/** Opens a card in the app as `person`. */
function openAs(person: string, approvalId: string) {
  auth.user = person;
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

const effect = () => screen.findByRole('region', { name: 'What happens if you approve' });
const offered = () => ACTIONS.filter((name) => screen.queryByRole('button', { name }));

describe('the request to take the company out of the archive', () => {
  it.each([
    ['its answer comes', false],
    ['its answer is lost', true],
  ])('is approved in there, and the company is archived no more, when %s', async (_, lost) => {
    await archive();
    const { user } = openAs(APPROVER, await asked('company.unarchive'));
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
    const { user } = openAs(APPROVER, await asked('company.unarchive'));
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    await user.click(screen.getByRole('radio', { name: 'It is not needed' }));
    await user.click(screen.getByRole('button', { name: 'Reject request' }));

    expect(await screen.findByText('Rejected: Unarchive company. Nothing was changed.')).toBeInTheDocument();
    expect(screen.getByText(BANNER)).toBeInTheDocument();
  });

  it('is withdrawn in there by the one who asked', async () => {
    await archive();
    const { user } = openAs(ASKER, await asked('company.unarchive'));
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
    expect(await within(await effect()).findByText('This company is archived: Approve cannot change anything in it.')).toBeInTheDocument();
    expect(offered()).toEqual([]);
    unmount();

    openAs(ASKER, waiting.policy.approvalId);
    expect(await screen.findByText(/^This is your own request/)).toBeInTheDocument();
    expect(offered()).toEqual([]);
  });
});
