import { screen, waitFor, within } from '@testing-library/react';
import { ApprovalCardServer, MARI, refusal } from '../test/approvalCardServer';
import { button, COMPANY, H, noButton, open, pageText, part, ready, T } from '../test/approvalCardPage';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV30-RV34 (#116): who may not approve sees the request, is told
 * why the effect or the button is missing, and in the server's words where the server refused.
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

/** The effect's place is settled: no longer being worked out. */
const settled = async (text: string) => expect(await screen.findByText(text)).toBeInTheDocument();

const mine = () => {
  const server = new ApprovalCardServer();
  server.caller = MARI;
  return server;
};

describe('RV30: one\'s own request, or one\'s agent\'s', () => {
  it('can be withdrawn and not approved, and nothing is simulated', async () => {
    const server = mine();
    open(server);
    await settled(T[20]);
    expect(within(part(H.effect)).getByText(T[20])).toBeInTheDocument();
    expect(part(H.asked)).toHaveTextContent('Monthly fee');
    noButton('Approve');
    noButton('Reject');
    expect(button('Withdraw')).toBeEnabled();
    expect(server.simulations()).toEqual([]);
  });

  it('has no Withdraw for an asker who may not run approval.reject', async () => {
    const server = mine();
    open(server, { notPermitted: ['approval.reject', 'approval.approve'] });
    await settled(T[20]);
    noButton('Withdraw');
    noButton('Approve');
    expect(server.simulations()).toEqual([]);
  });
});

it('RV31: a right that is missing is named by the server\'s text; the request can be rejected', async () => {
  const server = new ApprovalCardServer();
  server.refused = refusal(403, 'auth.missing-scope', { command: 'sales.post-invoice', scope: 'sales.post' });
  open(server);
  await settled(T[21]);
  expect(part(H.effect)).toHaveTextContent('You do not have permission to Post sales invoice');
  noButton('Approve');
  expect(button('Reject')).toBeEnabled();
});

it('RV32: without the two commands there are no actions, and nothing is simulated', async () => {
  const server = new ApprovalCardServer();
  open(server, { notPermitted: ['approval.approve', 'approval.reject'] });
  await settled(T[22]);
  expect(part(H.asked)).toHaveTextContent('Monthly fee');
  for (const name of ['Approve', 'Reject', 'Withdraw']) noButton(name);
  expect(screen.getByRole('link', { name: T[30] })).toBeInTheDocument();
  expect(server.simulations()).toEqual([]);
});

it('RV33: a sign-in that is too old, and after a new one the effect', async () => {
  const server = new ApprovalCardServer();
  server.refused = refusal(422, 'kernel.recent-sign-in-required');
  const { unmount } = open(server);
  await settled(T[23]);
  expect(part(H.effect)).toHaveTextContent('This action needs a recent sign-in.');
  noButton('Approve');
  expect(button('Reject')).toBeEnabled();
  unmount();

  server.refused = null;
  open(server);
  await ready();
  expect(pageText()).not.toContain(T[23]);
});

describe('RV34: an archived company', () => {
  const company = { ...COMPANY, archived: true };
  const none = () => {
    for (const name of ['Approve', 'Reject', 'Withdraw']) noButton(name);
  };

  it('is refused by the server for the approver, who has no action left', async () => {
    const server = new ApprovalCardServer();
    server.refused = refusal(422, 'company.archived', { command: 'approval.approve' });
    open(server, { company });
    await waitFor(() => expect(part(H.effect)).toHaveTextContent('This company is archived: Approve cannot change anything in it.'));
    none();
  });

  it('has no Withdraw for the asker', async () => {
    open(mine(), { company });
    await settled(T[20]);
    none();
  });
});
