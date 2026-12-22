import { screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { planServer } from '../test/approvalServer';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FollowUpsPage } from './FollowUpsPage';

// #812, review of #871 (major 3): a follow-up action held for a person's approval. The dialog says so and links to the
// queue, and keeps the input; sending the same input again is the same plan (the same plan id and command ids, so the
// server answers the same approval), any other input a new plan. From the reviewer's probe (Probe.followups.test.tsx)
// with its assertions turned to the wanted behaviour, against a stand-in for the server's plan policy (PlanPolicy:
// decision 10, a retry of a waiting plan returns the same decision, a rejected one is refused, the plan id with other
// commands is a reused id).

const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const K = '00000000-0000-4000-8000-00000000c0a1';
const SQ13 = '10000000-0000-4000-8000-000000000013';
const SQ12 = '10000000-0000-4000-8000-000000000012';
const KASK_CONTACT = '00000000-0000-4000-8000-0000000000b1';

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
];

const CONTACTS = [{ id: KASK_CONTACT, contactId: KASK_CONTACT, name: 'Kask', kind: 'company', customerId: K }];

function setup(server: ReturnType<typeof planServer>, locale: Locale = 'en') {
  const base = fakeClient();
  const rowsFor = async (name: string) => (name === 'follow-up.list' ? ROWS : name === 'contact.list' ? CONTACTS : []);
  base.query.mockImplementation(async (name) => rowsFor(name));
  base.queryPage.mockImplementation(async (name) => ({ rows: await rowsFor(name), nextAfter: null }));
  base.lookup.mockImplementation(async () => CONTACTS.map((c) => ({ id: c.id, label: c.name })) as never);
  const client = Object.assign(base, server.plans);
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
    operationPermitted: () => true,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/crm/follow-ups']}>
      <Routes>
        <Route path="/crm/follow-ups" element={<FollowUpsPage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

type User = ReturnType<typeof renderIn>['user'];

async function openAction(user: User, name: string) {
  const text = await screen.findByText(ROWS[0]!.reason);
  const row = (text.closest('tr') ?? text.closest('li') ?? text.parentElement) as HTMLElement;
  await user.click(within(row).getByRole('button', { name }));
  return screen.findByRole('dialog');
}

const submitOf = (dialog: HTMLElement) => within(dialog).getAllByRole('button').find((b) => b.getAttribute('type') === 'submit')!;

/** Presses the dialog's action and waits until the `executes`-th plan execution is answered. */
async function press(user: User, dialog: HTMLElement, server: ReturnType<typeof planServer>, executes: number) {
  await user.click(submitOf(dialog));
  await waitFor(() => expect(server.plans.executePlan).toHaveBeenCalledTimes(executes));
  await waitFor(() => expect(submitOf(dialog)).toBeEnabled());
}

/** The ids of each executed plan: its plan id, then each step's command id. */
const executedIds = (server: ReturnType<typeof planServer>) => server.plans.executePlan.mock.calls.map(([p]) => [p.planId, ...p.steps.map((s) => String(s.input.commandId))]);

const WAITING = /Waiting for approval/;
const EARLIER = 'What you sent earlier still waits for approval; the changes since are not part of it.';

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2026-12-13T08:00:00Z'));
});

afterEach(() => {
  vi.useRealTimers();
});

async function doneDialog(user: User, subject: string) {
  const dialog = await openAction(user, 'Done');
  await waitFor(() => expect(within(dialog).getByText('Kask')).toBeInTheDocument());
  await user.type(within(dialog).getByRole('textbox', { name: 'Subject' }), subject);
  return dialog;
}

describe('#812 a follow-up action held for approval', () => {
  it('Done held: the dialog says it waits, links to the queue, keeps the input, and focuses the notice', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await doneDialog(user, 'Called about the quote');

    await press(user, dialog, server, 1);

    const notice = (await within(dialog).findByText(WAITING)).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-1');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');
    await waitFor(() => expect(notice).toHaveFocus());
    expect(screen.getByRole('dialog')).toBe(dialog);
    expect(within(dialog).getByRole('textbox', { name: 'Subject' })).toHaveValue('Called about the quote');
    expect(screen.getByText(ROWS[0]!.reason), 'nothing is done: the row stays').toBeInTheDocument();
  });

  it('pressed again unchanged: the same plan id and command ids (and interaction id), the same approval', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await doneDialog(user, 'Called about the quote');
    await press(user, dialog, server, 1);
    await within(dialog).findByText(WAITING);

    await press(user, dialog, server, 2);

    const [first, second] = server.plans.executePlan.mock.calls.map(([p]) => p);
    expect(second).toEqual(first);
    expect(executedIds(server)[1]).toEqual(executedIds(server)[0]);
    expect(server.approvals.size, 'one approval, never a second plan').toBe(1);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-1']);
    expect(within(dialog).getByText(WAITING)).toBeInTheDocument();
  });

  it('edited after the hold: a new plan with new ids, and the notice says what was sent earlier still waits until it is sent', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await doneDialog(user, 'Called');
    await press(user, dialog, server, 1);
    await within(dialog).findByText(WAITING);

    await user.type(within(dialog).getByRole('textbox', { name: 'Subject' }), ' twice');
    expect(within(dialog).getByText(EARLIER)).toBeInTheDocument();

    await press(user, dialog, server, 2);

    const [a, b] = executedIds(server);
    for (const id of b!) expect(a, 'every id of the new plan is new').not.toContain(id);
    expect(server.plans.simulatePlan.mock.results.length).toBe(2);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-2']);
    expect(within(dialog).queryByText(EARLIER)).not.toBeInTheDocument();
    expect(within(dialog).getByText(/What you sent before the last change still waits for approval too\./)).toBeInTheDocument();
  });

  it('rejected, then sent again: the refusal is told, and the next send is a new plan (never the rejected ids)', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await doneDialog(user, 'Called');
    await press(user, dialog, server, 1);
    await within(dialog).findByText(WAITING);
    server.rejectAll();

    await user.click(submitOf(dialog));
    await within(dialog).findByText(/Refused: approval\.rejected/);
    expect(server.plans.executePlan, 'the rejected plan is refused by its simulation').toHaveBeenCalledTimes(1);
    expect(within(dialog).queryByText(WAITING), 'nothing waits any more').not.toBeInTheDocument();

    await press(user, dialog, server, 2);
    const [a, b] = executedIds(server);
    for (const id of b!) expect(a).not.toContain(id);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-2']);
  });

  it('no answer on sending again, then sent again: the same plan, the same approval', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await doneDialog(user, 'Called');
    await press(user, dialog, server, 1);
    await within(dialog).findByText(WAITING);
    server.failNextExecute();

    await user.click(submitOf(dialog));
    await within(dialog).findByRole('alert');
    await press(user, dialog, server, 3);

    const ids = executedIds(server);
    expect(ids[1]).toEqual(ids[0]);
    expect(ids[2]).toEqual(ids[0]);
    expect(server.approvals.size).toBe(1);
  });

  it('Not relevant with only the reason corrected after the hold: a new plan, so the corrected reason reaches the approver', async () => {
    const server = planServer();
    const { user } = setup(server);
    const dialog = await openAction(user, 'Not relevant');
    const reason = within(dialog).getByRole('textbox', { name: 'Reason' });
    await user.type(reason, 'Buys in spring');
    await press(user, dialog, server, 1);
    await within(dialog).findByText(WAITING);

    await user.clear(reason);
    await user.type(reason, 'Buys in autumn');
    await press(user, dialog, server, 2);

    const [first, second] = server.plans.executePlan.mock.calls.map(([p]) => p);
    expect(second!.planId).not.toBe(first!.planId);
    expect(second!.steps[0]!.input.commandId).not.toBe(first!.steps[0]!.input.commandId);
    expect(second!.steps[0]!.input).toMatchObject({ provenance: { reason: 'Buys in autumn' } });
  });

  it('in Estonian', async () => {
    const server = planServer();
    const { user } = setup(server, 'et');
    const dialog = await openAction(user, 'Lükka edasi');
    await press(user, dialog, server, 1);
    expect(await within(dialog).findByText(/Ootab kinnitamist/)).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: 'Ava töölaud' })).toHaveAttribute('href', '/#queue');
  });
});
