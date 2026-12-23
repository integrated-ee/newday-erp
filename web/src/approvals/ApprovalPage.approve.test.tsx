import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { EffectStep } from './compareEffects';
import { ANNE, ApprovalCardServer, effectStep, invoiceStep, LABELS, PEETER, R1, r1, refusal, stored } from '../test/approvalCardServer';
import { APPROVED, button, changedRows, H, location, noButton, open, pageText, part, ready, T } from '../test/approvalCardPage';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV40-RV49 (#116): what was seen is what is approved, once.
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

// Only the clock: 11:30 in Tallinn.
beforeEach(() => vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-22T09:30:00Z') }));
afterEach(() => vi.useRealTimers());

const closed = refusal(422, 'period.closed', { from: '2026-12-01', to: '2026-12-31', date: '2026-12-22' }, { command: 'period.reopen', reason: 'Reopen the period.' });

/** Back in the queue with the outcome. */
async function approved() {
  await waitFor(() => expect(location()).toBe('/'));
  expect(await screen.findByText(APPROVED, { exact: false })).toBeInTheDocument();
}

describe('RV40: approving', () => {
  it('simulates once more, sends one approval and goes back to the queue', async () => {
    const server = new ApprovalCardServer(r1(), r1({ id: 'aaaaaaaa-0000-4000-8000-000000000002', labels: LABELS.createCustomer }));
    const { user } = open(server);
    await user.click(await ready());
    await approved();

    expect(server.simulations()).toHaveLength(2);
    expect(server.approvals().map((s) => s.body)).toEqual([{ commandId: expect.any(String), approvalId: R1 }]);
    // One id for every simulation and the approval (decision 15).
    expect(server.approveIds().size).toBe(1);
    expect(server.commits).toEqual([R1]);

    const notice = screen.getByText(APPROVED, { exact: false }).closest('[role="status"]')!;
    expect(within(notice as HTMLElement).getByRole('link', { name: 'Open' }).getAttribute('href')).toBe('/records/sales-invoice/SI-1');
    const queue = await screen.findByRole('table', { name: 'Queue' });
    expect(within(queue).getAllByRole('link').map((a) => a.textContent)).toEqual(['Create customer']);
    const waiting = screen.getByText('Waiting for approval').closest('a, li, div')!;
    expect(waiting).toHaveTextContent('1');
  });

  it('says so in Estonian', async () => {
    const { user } = open(new ApprovalCardServer(), { locale: 'et' });
    await waitFor(() => expect(button('Kinnita')).toBeEnabled());
    await user.click(button('Kinnita'));
    expect(await screen.findByText('Kinnitatud: Kinnita müügiarve.', { exact: false })).toBeInTheDocument();
  });

  it('does not send the approval before the second simulation has answered', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    const release = server.hold(/approve\/simulate/);
    await user.click(approve);
    await waitFor(() => expect(server.simulations()).toHaveLength(2));
    expect(server.approvals()).toEqual([]);
    release();
    await approved();
  });
});

describe('RV41: a double click', () => {
  it('sends one approval, and the button says what it does', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    const release = server.hold(/approve\/simulate/);
    await user.dblClick(approve);
    const busy = button(T[25]);
    expect(busy).toBeDisabled();
    release();
    await approved();
    expect(server.simulations()).toHaveLength(2);
    expect(server.approvals()).toHaveLength(1);
  });

  it('sends one approval for two clicks before the page is drawn again', async () => {
    const server = new ApprovalCardServer();
    open(server);
    const approve = await ready();
    // Two events in one task: state alone does not stop the second.
    approve.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    approve.dispatchEvent(new MouseEvent('click', { bubbles: true }));
    await approved();
    expect(server.approvals()).toHaveLength(1);
    expect(server.commits).toEqual([R1]);
  });

  it('cannot be rejected while it is being approved', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    const release = server.hold(/^\/commands\/approval.approve$/);
    await user.click(approve);
    await waitFor(() => expect(server.approvals()).toHaveLength(1));
    const reject = screen.queryByRole('button', { name: 'Reject' });
    if (reject) expect(reject).toBeDisabled();
    release();
    await approved();
    expect(server.rejections()).toEqual([]);
  });
});

/** Opens R1 with one effect, and changes the books before *Approve*. */
async function changed(shown: EffectStep[], now: EffectStep[]) {
  const server = new ApprovalCardServer();
  server.effect = () => shown;
  const opened = open(server);
  const approve = await ready();
  server.effect = () => now;
  await opened.user.click(approve);
  return { server, ...opened };
}

describe('RV42, RV49: the effect changed', () => {
  it('RV42: sends nothing, shows what changed and waits for another decision', async () => {
    const { server, user } = await changed([invoiceStep()], [invoiceStep('SI-1', { dueDate: '2027-01-21' })]);
    const told = await screen.findByText(T[26]);
    expect(server.approvals()).toEqual([]);
    expect(changedRows()).toEqual([['Due date', '2027-01-05', '2027-01-21']]);
    await waitFor(() => expect(document.activeElement).toHaveTextContent(T[26]));
    expect(document.activeElement).not.toBe(document.body);
    expect(document.activeElement!.contains(told)).toBe(true);
    expect(location()).toMatch(/^\/approvals\//);

    await user.click(await ready());
    await approved();
    expect(server.approvals()).toHaveLength(1);
    expect(server.approveIds().size).toBe(1);
  });

  it('compares with what is shown now, not with what was shown first', async () => {
    const { server, user } = await changed([invoiceStep()], [invoiceStep('SI-1', { dueDate: '2027-01-21' })]);
    await screen.findByText(T[26]);
    // Back to the first effect: the person last saw 21 January.
    server.effect = () => [invoiceStep()];
    await user.click(await ready());
    await waitFor(() => expect(changedRows()).toEqual([['Due date', '2027-01-21', '2027-01-05']]));
    expect(server.approvals()).toEqual([]);
  });

  it('RV49: another account, though its number is the one that was drawn', async () => {
    const { server } = await changed([invoiceStep('1200')], [invoiceStep('1201', { account: '1201' })]);
    await screen.findByText(T[26]);
    expect(server.approvals()).toEqual([]);
    const rows = changedRows();
    expect(rows.length).toBeGreaterThan(0);
    expect(rows.every(([, was, is]) => was === '1200' && is === '1201')).toBe(true);
  });

  it('RV49: SI-11 in the text where SI-10 was', async () => {
    const warning = (no: string) => [{ code: 'test.open', message: `${no} is still open.`, field: null, rule: null, suggestion: null, args: null }];
    const { server } = await changed([invoiceStep('SI-1', { warnings: warning('SI-10') })], [invoiceStep('SI-2', { warnings: warning('SI-11') })]);
    await screen.findByText(T[26]);
    expect(server.approvals()).toEqual([]);
    expect(changedRows().map((r) => r.slice(-2))).toEqual([['SI-10 is still open.', 'SI-11 is still open.']]);
  });

  it('a journal line that was added is one row, empty where it is missing', async () => {
    const now = invoiceStep();
    now.journalEntries[0]!.lines.push({ account: '4000', amount: 0, dimensions: {}, description: 'Rounding' });
    const { server } = await changed([invoiceStep()], [now]);
    await screen.findByText(T[26]);
    expect(server.approvals()).toEqual([]);
    const rows = changedRows();
    expect(rows).toHaveLength(1);
    expect(rows[0]![1]).toBe(T[40]);
    expect(rows[0]![2]).toContain('4000');
  });

  it('a command that now runs along is a change', async () => {
    const { server } = await changed([invoiceStep()], [invoiceStep(), effectStep({ command: 'customer.create' })]);
    await screen.findByText(T[26]);
    expect(server.approvals()).toEqual([]);
  });
});

it.each([
  ['RV43: the previewed number was taken', [invoiceStep('SI-1')], [invoiceStep('SI-2')]],
  ['RV48: the number is that of an account', [invoiceStep('1200')], [invoiceStep('1201')]],
])('%s: it is approved', async (_name, shown, now) => {
  const { server } = await changed(shown, now);
  await approved();
  expect(server.commits).toEqual([R1]);
  expect(server.approvals()).toHaveLength(1);
});

describe('RV44, RV45: it cannot be carried out now', () => {
  const cannot = async (server: ApprovalCardServer) => {
    expect(await screen.findByText(T[27])).toBeInTheDocument();
    noButton('Approve');
    expect(button('Reject')).toBeEnabled();
    expect(server.request().status).toBe('pending');
    expect(server.approvals()).toEqual([]);
  };

  it('RV44: the period is closed when the card is opened; Try again simulates again', async () => {
    const server = new ApprovalCardServer();
    server.refused = closed;
    const { user } = open(server);
    await cannot(server);
    expect(part(H.effect)).toHaveTextContent('is closed; nothing can be posted on 2026-12-22');
    expect(part(H.effect)).toHaveTextContent('Next step');

    server.refused = null;
    await user.click(within(part(H.effect)).getByRole('button', { name: 'Try again' }));
    await ready();
    expect(screen.queryByText(T[27])).toBeNull();
    expect(part(H.effect)).toHaveTextContent('Sales invoice posted');
  });

  it('RV44: the period is closed after the card was opened', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.refused = closed;
    await user.click(approve);
    await cannot(server);
    expect(part(H.effect)).not.toHaveTextContent('Sales invoice posted');
  });

  it('is told too when only the approval itself is refused', async () => {
    const server = new ApprovalCardServer();
    server.refusedOnExecute = closed;
    const { user } = open(server);
    await user.click(await ready());
    expect(await screen.findByText(T[27])).toBeInTheDocument();
    noButton('Approve');
    expect(server.commits).toEqual([]);
  });

  it.each([
    ['approval.follow-ups-changed', { command: 'customer.create', change: 'added' }, 'The commands this approval would run are no longer the ones you saw'],
    ['approval.facts-changed', { command: 'sales.post-invoice', fact: 'total' }, 'The figures this approval was asked for have changed'],
  ])('RV45: %s', async (code, args, text) => {
    const server = new ApprovalCardServer();
    server.refused = refusal(422, code, args, { command: 'approval.reject', reason: 'Reject it.' });
    open(server);
    await cannot(server);
    expect(part(H.effect)).toHaveTextContent(text);
    expect(part(H.effect)).toHaveTextContent('Reject this approval and ask for a new one.');
  });
});

describe('RV46: somebody else answered first', () => {
  const answered = async (text: RegExp | string) => {
    await waitFor(() => expect(pageText()).toMatch(text));
    expect(pageText()).not.toContain(T[27]);
    noButton('Approve');
    noButton('Reject');
    expect(screen.getByRole('link', { name: T[30] })).toBeInTheDocument();
  };

  it('Anne approved: her name, and the invoice exists once', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.approveAs(ANNE);
    await user.click(approve);
    await answered(T[28]);
    expect(server.commits).toEqual([R1]);
    expect(location()).toMatch(/^\/approvals\//);
  });

  it('Anne rejected: her name and reason, and no invoice', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.rejectAs(ANNE, 'not-needed');
    await user.click(approve);
    await answered('Anne Aas has rejected this request: It is not needed.');
    expect(server.commits).toEqual([]);
  });

  it('Anne approved between the last simulation and the approval', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    const release = server.hold(/^\/commands\/approval.approve$/);
    await user.click(approve);
    await waitFor(() => expect(server.approvals()).toHaveLength(1));
    server.approveAs(ANNE);
    release();
    await answered(T[28]);
    expect(server.commits).toEqual([R1]);
  });

  it('a refusal about a request inside this one leaves this one waiting (decision 16)', async () => {
    const server = new ApprovalCardServer(r1({ requestedBy: ANNE, onBehalfOf: null, labels: LABELS.approve, steps: [stored('approval.approve', LABELS.approve, { approvalId: 'aaaaaaaa-0000-4000-8000-000000000009' })] }));
    server.refused = refusal(422, 'approval.not-pending', { status: 'approved' });
    open(server);
    expect(await screen.findByText(T[27])).toBeInTheDocument();
    expect(part(H.effect)).toHaveTextContent('This approval is no longer waiting');
    noButton('Approve');
    expect(button('Reject')).toBeEnabled();
  });
});

describe('RV47: the right is taken away while the card is open', () => {
  it.each(['before the last simulation', 'before the approval'])('%s', async (when) => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    const release = when === 'before the approval' ? server.hold(/^\/commands\/approval.approve$/) : () => {};
    if (when !== 'before the approval') server.refused = refusal(403, 'auth.not-permitted');
    await user.click(approve);
    if (when === 'before the approval') {
      await waitFor(() => expect(server.approvals()).toHaveLength(1));
      server.refused = refusal(403, 'auth.not-permitted');
      release();
    }
    await waitFor(() => expect(pageText()).toContain('Your role in this company does not allow this action.'));
    expect(server.commits).toEqual([]);
    expect(server.request().status).toBe('pending');
    expect(location()).toMatch(/^\/approvals\//);
  });
});

it('Enter held down on Approve sends one approval', async () => {
  const server = new ApprovalCardServer();
  open(server);
  const approve = await ready();
  for (let i = 0; i < 3; i++) fireEvent.click(approve);
  await approved();
  expect(server.approvals()).toHaveLength(1);
  expect(server.request()).toMatchObject({ status: 'approved', decidedBy: PEETER });
});
