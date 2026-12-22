import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { CommandPayload } from '../api/client';
import type { Session } from '../shell/session';
import { arGivens, arRun, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith, UPLOADED } from '../test/annualReportPages';
import { approvalServer } from '../test/approvalServer';
import { result } from '../test/fixtures';
import { userWith } from '../test/vatReturnPages';

// #812, review of #871 (minor 4, minor 7): the annual report page's commands held for approval. Recording the same
// filing again while it waits, also after leaving the page and coming back, is the same command (the same id), so the
// server answers the same approval and the filing is never recorded twice; after a rejection the next filing is a new
// command. The mapping and the comparatives keep their ids the same way, and a changed prior year start clears the
// comparatives' notice. The server is a stand-in with the kernel's answers (test/approvalServer.ts) over the fixture
// world.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(world: ArWorld = arGivens()) {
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
  return { world, client, server };
}

type User = ReturnType<typeof renderAnnualReport>['user'];

const WAITING = /Waiting for approval/;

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

describe('#812 Record filing held for approval', () => {
  it('recorded again while it waits: the same command id, the same approval, nothing recorded', async () => {
    const { world, server } = given();
    const { user } = renderAnnualReport();
    await recordFiling(user);
    expect((await screen.findAllByText(WAITING)).length).toBeGreaterThan(0);

    await recordFiling(user);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
    expect(world.filings).toEqual([]);
  });

  it('after leaving the page and coming back: the same command id, the same approval', async () => {
    const { server } = given();
    const first = renderAnnualReport();
    await recordFiling(first.user);
    await screen.findAllByText(WAITING);
    first.unmount();

    const { user } = renderAnnualReport();
    await recordFiling(user);

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('approved, then recorded again: answered as recorded, once', async () => {
    const { world, server } = given();
    const { user } = renderAnnualReport();
    await recordFiling(user);
    await screen.findAllByText(WAITING);
    server.approveAll();

    await recordFiling(user);

    expect(await screen.findByText('Filing 1 is recorded.')).toBeInTheDocument();
    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(world.filings).toHaveLength(1);
  });

  it('rejected: the refusal is told, and the next filing is a new command with a new id', async () => {
    const { server, client } = given();
    const { user } = renderAnnualReport();
    await recordFiling(user);
    await screen.findAllByText(WAITING);
    server.rejectAll();

    await user.click(screen.getByRole('button', { name: 'Record filing' }));
    expect(await screen.findByText(/Refused: approval\.rejected/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog'), 'a rejected filing is not offered again').not.toBeInTheDocument();
    await recordFiling(user);

    const [a, b] = server.executedIds();
    expect(b).not.toBe(a);
    expect(client.simulate.mock.calls.map(([, p]) => String(p.commandId))).toEqual([a, a, b]);
    expect(await server.answers()).toEqual(['approval-1', 'approval-2']);
  });
});

describe('#812 the mapping and the comparatives held for approval', () => {
  it('the same mapping saved again while it waits: the same command id, the same approval', async () => {
    const world = arUnmapped();
    world.mapping = { '2950': 'CAPITAL' };
    const { server } = given(world);
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('tab', { name: 'Mapping' }));
    const tab = within(await screen.findByRole('tabpanel', { name: 'Mapping' }));
    await tab.findByRole('table');
    await user.selectOptions(tab.getByRole('combobox', { name: 'Line of account 1700' }), 'RECEIVABLES');

    for (const n of [1, 2]) {
      await user.click(tab.getByRole('button', { name: 'Save mapping' }));
      const dialog = await screen.findByRole('dialog', { name: 'Save this mapping?' });
      await user.click(within(dialog).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(server.executedIds()).toHaveLength(n));
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    }

    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });

  it('comparatives held: a changed prior year start clears the notice; the same figures saved again keep the id', async () => {
    const { server } = given();
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('tab', { name: 'Comparatives' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Cash' }), { target: { value: '900' } });
    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));
    expect((await screen.findAllByText(WAITING)).length).toBeGreaterThan(0);

    const priorStart = screen.getByLabelText('Prior year start') as HTMLInputElement;
    const was = priorStart.value;
    fireEvent.change(priorStart, { target: { value: '2025-02-01' } });
    expect(screen.queryByText(WAITING), 'the notice was about the figures sent, not these').not.toBeInTheDocument();

    fireEvent.change(priorStart, { target: { value: was } });
    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));
    await waitFor(() => expect(server.executedIds()).toHaveLength(2));
    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });
});
