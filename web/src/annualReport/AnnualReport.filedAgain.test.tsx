import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { CommandPayload } from '../api/client';
import type { Session } from '../shell/session';
import { arGivens, arRun } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith, UPLOADED } from '../test/annualReportPages';
import { approvalServer } from '../test/approvalServer';
import { result } from '../test/fixtures';
import { userWith } from '../test/vatReturnPages';

// #812, second review of #871 (minor 6): the annual report's filing held for approval and approved, so filing 1 is
// recorded. Recording the same file again (a second filing, e.g. after the registry sent it back) is a new filing, with
// a new id: the filings recorded so far are part of what the id is bound to, so the approved filing's id is never sent
// for it (which the server would answer as filing 1, recording nothing new).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

type User = ReturnType<typeof renderAnnualReport>['user'];

async function recordFiling(user: User) {
  await screen.findByRole('table', { name: 'Balance sheet' });
  await user.click(screen.getByRole('button', { name: 'Record filing' }));
  const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
  await user.click(within(dialog).getByRole('checkbox', { name: UPLOADED }));
  await user.click(within(dialog).getByRole('button', { name: 'Record' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

it('#812 held, approved (filing 1 is recorded), then the same file recorded again: a new filing with a new id', async () => {
  const world = arGivens();
  const client = annualReportClient(world);
  const run = (name: string, payload: CommandPayload, commit: boolean) => {
    const outcome = arRun(world, name, payload as Record<string, unknown>);
    if (!outcome) throw new Error(`The page ran an unexpected command ${name}.`);
    if (outcome.errors.length > 0) return result({ status: 'refused', errors: outcome.errors.map((e) => ({ ...e, suggestion: null })) });
    if (commit) outcome.apply();
    return result({ status: commit ? 'committed' : 'simulated', commandId: String(payload.commandId), events: outcome.events });
  };
  const server = approvalServer(client, { simulated: (name, payload) => run(name, payload, false), committed: (name, payload) => run(name, payload, true) });
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);

  const first = renderAnnualReport();
  await recordFiling(first.user);
  expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
  server.approveAll();
  expect(world.filings, 'the approval recorded filing 1').toHaveLength(1);
  first.unmount();

  const { user } = renderAnnualReport();
  await screen.findByRole('table', { name: 'Filings' });
  await recordFiling(user);

  const [a, b] = server.executedIds();
  expect(b, 'the second filing is a new command').not.toBe(a);
  expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
});
