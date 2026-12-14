import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { APP_PAGES } from '../views/viewDefinition';
import { FollowUpsPage } from './FollowUpsPage';

// Spec docs/specs/sales-assistant.md section 8 (SA83, SA84), #582. The page reads `follow-up.list` (rows already in the
// list's order: RowScore, target, score) and groups them by target; "Done" is one plan of `crm.log-interaction` then
// `follow-up.complete` through PlanClient; "Snooze" and "Not relevant" are single commands sent the same way.

const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const K = '00000000-0000-4000-8000-00000000c0a1';
const T = '00000000-0000-4000-8000-00000000c0a2';
const SQ13 = '10000000-0000-4000-8000-000000000013';
const SQ12 = '10000000-0000-4000-8000-000000000012';
const T_RHYTHM = '10000000-0000-4000-8000-000000000021';
const KASK_CONTACT = '00000000-0000-4000-8000-0000000000b1';

/** SA72's list for Anna on 13 Dec, as `follow-up.list` returns it. */
const ROWS = [
  {
    id: SQ13,
    targetKind: 'customer',
    targetId: K,
    targetName: 'Kask OÜ',
    ownerId: 'p-anna',
    ownerName: 'Anna Tamm',
    kind: 'quote-expiring',
    reason: 'Quote SQ-13 is valid until 15 Dec (2 days left)',
    score: 61,
    rowScore: 71,
    asOf: '2026-12-13',
    targetFollowUpIds: [SQ13, SQ12],
  },
  {
    id: SQ12,
    targetKind: 'customer',
    targetId: K,
    targetName: 'Kask OÜ',
    ownerId: 'p-anna',
    ownerName: 'Anna Tamm',
    kind: 'quote-follow-up',
    reason: 'Quote SQ-12 sent 1 Dec (12 days ago); no contact since',
    score: 55,
    rowScore: 71,
    asOf: '2026-12-13',
    targetFollowUpIds: [SQ13, SQ12],
  },
  {
    id: T_RHYTHM,
    targetKind: 'customer',
    targetId: T,
    targetName: 'Tamm AS',
    ownerId: 'p-mart',
    ownerName: 'Mart Saar',
    kind: 'order-rhythm',
    reason: 'Last order 19 Nov (24 days ago), usually every 9 days',
    score: 51,
    rowScore: 51,
    asOf: '2026-12-13',
    targetFollowUpIds: [T_RHYTHM],
  },
];

const CONTACTS = [{ id: KASK_CONTACT, contactId: KASK_CONTACT, name: 'Kask', kind: 'company', customerId: K }];

function outcome(plan: PlanBody, committed: boolean): PlanOutcome {
  return {
    succeeded: true,
    committed,
    steps: plan.steps.map((s) => ({ command: s.command, commandId: String(s.input.commandId), succeeded: true, journalLines: [], errors: [], warnings: [] })),
    errors: [],
    warnings: [],
  };
}

function setup(options: { manageAll?: boolean; locale?: Locale } = {}) {
  const base = fakeClient();
  const rowsFor = async (name: string) => (name === 'follow-up.list' ? ROWS : name === 'contact.list' ? CONTACTS : []);
  base.query.mockImplementation(async (name) => rowsFor(name));
  base.queryPage.mockImplementation(async (name) => ({ rows: await rowsFor(name), nextAfter: null }));
  base.lookup.mockImplementation(async () => CONTACTS.map((c) => ({ id: c.id, label: c.name })) as never);
  const plans = {
    simulatePlan: vi.fn(async (plan: PlanBody, _companyId: string) => outcome(plan, false)),
    executePlan: vi.fn(async (plan: PlanBody, _companyId: string) => outcome(plan, true)),
  } satisfies PlanClient;
  const client = Object.assign(base, plans);

  const manageAll = options.manageAll ?? false;
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
    operationPermitted: (name) => name !== 'follow-up.manage-all' || manageAll,
  };

  const utils = renderIn(
    <MemoryRouter initialEntries={['/crm/follow-ups']}>
      <Routes>
        <Route path="/crm/follow-ups" element={<FollowUpsPage />} />
      </Routes>
    </MemoryRouter>,
    options.locale ?? 'en',
  );
  return { client, plans, ...utils };
}

/** Every call that read `follow-up.list`, by `query` or `queryPage`, with its filter. */
function listReads(client: ReturnType<typeof setup>['client']): unknown[] {
  return [...client.query.mock.calls, ...client.queryPage.mock.calls].filter((call) => call[0] === 'follow-up.list').map((call) => call[2]);
}

/** The element holding a row's reason: the row (or list item) the reason text is in. */
async function rowOf(reason: string): Promise<HTMLElement> {
  const text = await screen.findByText(reason);
  return (text.closest('tr') ?? text.closest('li') ?? text.closest('[role="row"]') ?? text.parentElement) as HTMLElement;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2026-12-13T08:00:00Z'));
});

afterEach(() => {
  vi.useRealTimers();
});

describe('FollowUpsPage (spec sales-assistant SA83, SA84)', () => {
  it('SA83: the app page follow-ups is /crm/follow-ups', () => {
    expect(APP_PAGES['follow-ups']).toBe('/crm/follow-ups');
  });

  it('SA83: reads follow-up.list and shows it grouped by target in the list order', async () => {
    const { client } = setup();

    await screen.findByText(ROWS[2]!.reason);
    expect(listReads(client).length).toBeGreaterThan(0);

    const kask = screen.getByText('Kask OÜ');
    const tamm = screen.getByText('Tamm AS');
    expect(kask.compareDocumentPosition(tamm) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getAllByText('Kask OÜ')).toHaveLength(1);
    const reasons = ROWS.map((r) => screen.getByText(r.reason));
    for (let i = 1; i < reasons.length; i++) {
      expect(reasons[i - 1]!.compareDocumentPosition(reasons[i]!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    }
    expect(tamm.compareDocumentPosition(reasons[1]!) & Node.DOCUMENT_POSITION_PRECEDING).toBeTruthy();
  });

  it('SA83: the salesperson column and filter are shown only to follow-up.manage-all', async () => {
    setup({ manageAll: false });
    await screen.findByText(ROWS[0]!.reason);

    expect(screen.queryByText('Mart Saar')).not.toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Salesperson' })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Salesperson' })).not.toBeInTheDocument();
  });

  it('SA83: a sales manager sees the salesperson of each row and can filter by salesperson', async () => {
    const { client, user } = setup({ manageAll: true });
    await screen.findByText(ROWS[0]!.reason);

    expect(screen.getByText('Mart Saar')).toBeInTheDocument();
    const filter = screen.getByRole('combobox', { name: 'Salesperson' });
    expect(filter).toBeInTheDocument();

    await user.selectOptions(filter, within(filter).getByRole('option', { name: 'Mart Saar' }));

    await waitFor(() => expect(listReads(client).at(-1)).toMatchObject({ ownerId: 'p-mart' }));
  });

  it('SA83: the kind filter reads the list again with the kind', async () => {
    const { client, user } = setup();
    await screen.findByText(ROWS[0]!.reason);

    const kind = screen.getByRole('combobox', { name: 'Kind' });
    await user.selectOptions(kind, 'order-rhythm');

    await waitFor(() => expect(listReads(client).at(-1)).toMatchObject({ kind: 'order-rhythm' }));
  });

  it('SA84: Done simulates then executes one plan: log the interaction, then complete every row of the target with it', async () => {
    const { plans, user } = setup();
    const row = await rowOf(ROWS[1]!.reason);

    await user.click(within(row).getByRole('button', { name: 'Done' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: 'Subject' }), 'Asked about SQ-12');
    await user.click(within(dialog).getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(plans.executePlan).toHaveBeenCalledTimes(1));
    expect(plans.simulatePlan).toHaveBeenCalledTimes(1);
    expect(plans.simulatePlan.mock.invocationCallOrder[0]!).toBeLessThan(plans.executePlan.mock.invocationCallOrder[0]!);
    const simulated = plans.simulatePlan.mock.calls[0]![0];
    const executed = plans.executePlan.mock.calls[0]![0];
    expect(executed).toEqual(simulated);
    expect(plans.executePlan.mock.calls[0]![1]).toBe('demo');

    expect(executed.steps.map((s) => s.command)).toEqual(['crm.log-interaction', 'follow-up.complete']);
    const [log, complete] = executed.steps;
    expect(log!.input).toMatchObject({ kind: 'call', subject: 'Asked about SQ-12', contactId: KASK_CONTACT });
    expect(String(log!.input.interactionId)).toMatch(UUID);
    expect(String(log!.input.commandId)).toMatch(UUID);
    expect(typeof log!.input.occurredAt).toBe('string');
    expect(complete!.input.interactionId).toBe(log!.input.interactionId);
    expect([...(complete!.input.followUpIds as string[])].sort()).toEqual([SQ12, SQ13].sort());
    expect(String(complete!.input.commandId)).toMatch(UUID);
    expect(complete!.input.commandId).not.toBe(log!.input.commandId);
  });

  it('SA84: the Done dialog offers call, meeting and email only', async () => {
    const { user } = setup();
    const row = await rowOf(ROWS[2]!.reason);

    await user.click(within(row).getByRole('button', { name: 'Done' }));
    const dialog = await screen.findByRole('dialog');

    const kinds = within(within(dialog).getByRole('combobox', { name: 'Kind' })).getAllByRole('option').map((o) => (o as HTMLOptionElement).value);
    expect([...kinds].sort()).toEqual(['call', 'email', 'meeting']);
  });

  it('SA84: Snooze is prefilled one week ahead and sends follow-up.snooze for that row', async () => {
    const { plans, user } = setup();
    const row = await rowOf(ROWS[2]!.reason);

    await user.click(within(row).getByRole('button', { name: 'Snooze' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByLabelText('Until')).toHaveValue('2026-12-20');
    await user.click(within(dialog).getByRole('button', { name: 'Snooze' }));

    await waitFor(() => expect(plans.executePlan).toHaveBeenCalledTimes(1));
    const executed = plans.executePlan.mock.calls[0]![0];
    expect(executed.steps).toHaveLength(1);
    expect(executed.steps[0]!.command).toBe('follow-up.snooze');
    expect(executed.steps[0]!.input).toMatchObject({ followUpIds: [T_RHYTHM], until: '2026-12-20' });
  });

  it('SA84: Not relevant sends follow-up.dismiss for that row only, with the reason code and the command reason', async () => {
    const { plans, user } = setup();
    const row = await rowOf(ROWS[1]!.reason);

    await user.click(within(row).getByRole('button', { name: 'Not relevant' }));
    const dialog = await screen.findByRole('dialog');
    await user.selectOptions(within(dialog).getByRole('combobox', { name: 'Reason code' }), 'seasonal');
    await user.type(within(dialog).getByRole('textbox', { name: 'Reason' }), 'Buys in spring');
    await user.click(within(dialog).getByRole('button', { name: 'Not relevant' }));

    await waitFor(() => expect(plans.executePlan).toHaveBeenCalledTimes(1));
    const executed = plans.executePlan.mock.calls[0]![0];
    expect(executed.steps).toHaveLength(1);
    expect(executed.steps[0]!.command).toBe('follow-up.dismiss');
    expect(executed.steps[0]!.input).toMatchObject({ followUpId: SQ12, reason: 'seasonal', provenance: { reason: 'Buys in spring' } });
  });

  it('SA84: Open customer links to the target customer record', async () => {
    setup();
    const row = await rowOf(ROWS[2]!.reason);

    const link = within(row).getByRole('link', { name: 'Open customer' });
    expect(link.getAttribute('href')).toContain(T);
  });

  it('SA84: a committed Done takes the target rows off the page', async () => {
    const { client, plans, user } = setup();
    const row = await rowOf(ROWS[2]!.reason);
    const after = ROWS.slice(0, 2);
    client.query.mockImplementation(async (name) => (name === 'follow-up.list' ? after : name === 'contact.list' ? CONTACTS : []));
    client.queryPage.mockImplementation(async (name) => ({ rows: name === 'follow-up.list' ? after : name === 'contact.list' ? CONTACTS : [], nextAfter: null }));

    await user.click(within(row).getByRole('button', { name: 'Done' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: 'Subject' }), 'Called');
    await user.click(within(dialog).getByRole('button', { name: 'Done' }));

    await waitFor(() => expect(plans.executePlan).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(screen.queryByText(ROWS[2]!.reason)).not.toBeInTheDocument());
  });
});
