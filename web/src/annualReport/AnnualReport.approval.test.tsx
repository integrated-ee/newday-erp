import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, screen, within } from '@testing-library/react';
import { HttpApiClient } from '../api/http';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { arGivens, arRun, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, renderAnnualReport, sessionWith, UPLOADED, type FakeAnnualReportClient } from '../test/annualReportPages';
import { userWith } from '../test/vatReturnPages';

// #812, found on this page: when a policy rule holds the person's command for approval, the execute answer carries the
// proposal (here the filing's event, with filing number 1) and `policy.approvalId`, and nothing is recorded
// (docs/specs/slice-4/policy-engine.md decision 5, PE57). The page said "Filing 1 is recorded." Wanted: it says
// "Waiting for approval" with a link to the approval, and not that anything was recorded or saved.
//
// The page's client is the annual report fake (annualReportPages.tsx), but its execute goes through the real
// HttpApiClient against a stubbed server that answers what the fixture world would do, held or committed, so the
// adapter decides what the page sees. A committed control on the same route shows today's message.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const APPROVAL = '5a1e0000-0000-4000-8000-000000000812';
const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');

type Outcome = 'held' | 'committed';

/** Sends the page's executes through HttpApiClient to a server that answers the world's outcome, held or committed. */
function routeExecute(client: FakeAnnualReportClient, world: ArWorld, outcome: Outcome) {
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    const path = new URL(url, 'http://localhost').pathname;
    if ((init.method ?? 'GET') === 'GET' && path === '/api/contracts') return new Response(uiMetadataText, { status: 200, headers: { 'Content-Type': 'application/json' } });
    const route = /^\/api\/commands\/([^/]+)$/.exec(path);
    if (init.method === 'POST' && route) {
      const name = decodeURIComponent(route[1]!);
      const body = JSON.parse(String(init.body)) as Record<string, unknown>;
      const done = arRun(world, name, body);
      if (!done) throw new Error(`The page ran an unexpected command ${name}.`);
      if (done.errors.length > 0) throw new Error(`The test's command was refused: ${JSON.stringify(done.errors)}`);
      if (outcome === 'committed') done.apply();
      const answer = {
        planId: '9a000000-0000-4000-8000-000000000812',
        mode: 'execute',
        committed: outcome === 'committed',
        duplicate: false,
        succeeded: true,
        steps: [{ command: name, commandId: String(body['commandId']), succeeded: true, events: done.events, journalEntries: [], numbers: [], errors: [], records: [], warnings: [] }],
        errors: [],
        warnings: [],
        policy:
          outcome === 'held'
            ? { level: 'approval-required', rule: 'review-annual-report', policyVersion: 4, consequenceClass: false, approvalId: APPROVAL, noticeId: null, followUp: null }
            : null,
      };
      return new Response(JSON.stringify(answer), { status: 200, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(JSON.stringify({ code: 'test.unexpected', message: path }), { status: 500, headers: { 'Content-Type': 'application/json' } });
  });
  const http = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'dev:admin@dev', fetch: fetch as unknown as typeof globalThis.fetch });
  client.execute.mockImplementation((name, payload, companyId) => http.execute(name, payload, companyId));
}

function given(outcome: Outcome) {
  const world = arGivens();
  const client = annualReportClient(world);
  routeExecute(client, world, outcome);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return { world, client };
}

/** The links that lead to the approval: the home page's queue, or any link naming the approval id. */
function approvalLinks(): HTMLElement[] {
  return screen.queryAllByRole('link').filter((link) => {
    const href = link.getAttribute('href') ?? '';
    const url = new URL(href, 'http://localhost/');
    return href.includes(APPROVAL) || (url.origin === 'http://localhost' && url.pathname === '/' && url.hash.startsWith('#queue'));
  });
}

async function recordFiling(user: ReturnType<typeof renderAnnualReport>['user']) {
  await screen.findByRole('table', { name: 'Balance sheet' });
  await user.click(screen.getByRole('button', { name: 'Record filing' }));
  const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
  await user.click(within(dialog).getByRole('checkbox', { name: UPLOADED }));
  await user.click(within(dialog).getByRole('button', { name: 'Record' }));
}

async function saveComparatives(user: ReturnType<typeof renderAnnualReport>['user']) {
  await screen.findByRole('table', { name: 'Balance sheet' });
  await user.click(screen.getByRole('tab', { name: 'Comparatives' }));
  fireEvent.change(screen.getByRole('textbox', { name: 'Cash' }), { target: { value: '900' } });
  await user.click(screen.getByRole('button', { name: 'Save comparatives' }));
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe('#812 the annual report page: Record filing', () => {
  it('control: committed, the page says "Filing 1 is recorded."', async () => {
    given('committed');
    const { user } = renderAnnualReport();

    await recordFiling(user);

    expect(await screen.findByText('Filing 1 is recorded.')).toBeInTheDocument();
  });

  it('held for approval: says "Waiting for approval" with a link to the approval, not that filing 1 is recorded', async () => {
    const { world, client } = given('held');
    const { user } = renderAnnualReport();

    await recordFiling(user);

    expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length, 'a link to the approval (the queue, or naming the approval id)').toBeGreaterThan(0);
    expect(screen.queryByText('Filing 1 is recorded.'), 'nothing was recorded').not.toBeInTheDocument();
    expect(screen.queryByText(/is recorded/)).not.toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(1);
    expect(world.filings).toEqual([]);
  });
});

describe('#812 the annual report page: Save comparatives', () => {
  it('control: committed, the page says "The comparatives are saved."', async () => {
    given('committed');
    const { user } = renderAnnualReport();

    await saveComparatives(user);

    expect(await screen.findByText('The comparatives are saved.')).toBeInTheDocument();
  });

  it('held for approval: says "Waiting for approval" with a link, not that they are saved; the amounts stay entered', async () => {
    given('held');
    const { user } = renderAnnualReport();

    await saveComparatives(user);

    expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length).toBeGreaterThan(0);
    expect(screen.queryByText('The comparatives are saved.')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Cash' })).toHaveValue('900');
  });
});
