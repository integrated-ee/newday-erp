import { screen, waitFor } from '@testing-library/react';
import { button, H, open, part, ready, T } from '../test/approvalCardPage';
import { ApprovalCardServer, refusal } from '../test/approvalCardServer';

/*
 * Spec docs/specs/approval-review-card.md, increment A2 (#116), written with the implementation: what comes of a press takes
 * the focus, as the pressed button may be gone; what the card finds out by itself never does.
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

const closed = refusal(422, 'period.closed', { from: '2026-12-01', to: '2026-12-31', date: '2026-12-22' });

describe('what the card finds when it is opened', () => {
  it.each([
    ['the effect', null],
    ['a refusal', closed],
  ])('%s leaves the focus with a rejection that is being written', async (_, refused) => {
    const server = new ApprovalCardServer();
    server.refused = refused;
    const release = server.hold(/approval\.approve\/simulate$/);
    const { user } = open(server);
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    await user.click(screen.getByRole('radio', { name: 'It is wrong' }));

    release();
    if (refused) await screen.findByText(T[27]);
    else await ready();

    expect(screen.getByRole('radio', { name: 'It is wrong' })).toHaveFocus();
  });
});

it('what comes of Try again takes the focus: the refusal, then the effect', async () => {
  const server = new ApprovalCardServer();
  server.refused = closed;
  const { user } = open(server);
  await user.click(await screen.findByRole('button', { name: 'Try again' }));
  await waitFor(() => expect(document.activeElement).toHaveTextContent(T[27]));
  expect(document.activeElement).not.toBe(document.body);

  server.refused = null;
  await user.click(button('Try again'));
  await ready();
  await waitFor(() => expect(part(H.effect)).toContainElement(document.activeElement as HTMLElement));
});

it('the browser tab is named after the request, so that several cards can be told apart', async () => {
  open(new ApprovalCardServer(), { locale: 'et' });
  await screen.findByRole('heading', { level: 1, name: 'Kinnita müügiarve' });
  expect(document.title).toMatch(/^Kinnita müügiarve/);
});
