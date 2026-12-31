import { screen, waitFor } from '@testing-library/react';
import { ANNE, ApprovalCardServer, PEETER, R1, type Fault } from '../test/approvalCardServer';
import { APPROVED, button, location, noButton, open, pageText, ready, REJECTED, T } from '../test/approvalCardPage';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV50-RV54 and RV-P1 (#116): an answer that does not come is never
 * told as a failure or a success; the request is read again. Nothing is carried out twice. RV55 is in its own file.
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

const approvedWithoutLink = async () => {
  await waitFor(() => expect(location()).toBe('/'));
  expect(await screen.findByText(APPROVED, { exact: false })).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Open' })).toBeNull();
};

describe('RV50, RV54: it was approved and the answer was lost', () => {
  it.each<Fault>(['lost', 'error-after'])('%s: says that it checks, then that it is approved', async (fault) => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.fault(fault);
    const release = server.hold(/^\/approvals\//);
    await user.click(approve);
    expect(await screen.findByText(T[32])).toBeInTheDocument();
    expect(location()).toMatch(/^\/approvals\//);
    release();
    await approvedWithoutLink();
    expect(server.approvals()).toHaveLength(1);
    expect(server.commits).toEqual([R1]);
  });
});

describe('RV51, RV54: it never arrived', () => {
  it.each<Fault>(['dropped', 'error'])('%s: it still waits, and the same command is sent again', async (fault) => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.fault(fault);
    await user.click(approve);
    expect(await screen.findByText(T[33])).toBeInTheDocument();
    expect(server.commits).toEqual([]);

    await user.click(await ready());
    await waitFor(() => expect(location()).toBe('/'));
    expect(server.approvals()).toHaveLength(2);
    expect(server.approveIds().size).toBe(1);
    expect(server.commits).toEqual([R1]);
  });

  it('is not sent again by itself', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.fault('dropped');
    await user.click(approve);
    await screen.findByText(T[33]);
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(server.approvals()).toHaveLength(1);
  });

  it('the second simulation gets no answer: nothing was sent, and nothing is claimed', async () => {
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const approve = await ready();
    server.offline = true;
    await user.click(approve);
    await waitFor(() => expect(pageText()).toMatch(/There is no connection|could not be worked out/));
    expect(server.approvals()).toEqual([]);
    expect(location()).toMatch(/^\/approvals\//);
  });
});

describe('RV52: it arrives late', () => {
  const late = async () => {
    const server = new ApprovalCardServer();
    const opened = open(server);
    const approve = await ready();
    server.fault('late');
    await opened.user.click(approve);
    await screen.findByText(T[33]);
    return { server, ...opened };
  };

  it('before Approve is pressed again: told as approved, and nothing more is sent', async () => {
    const { server, user } = await late();
    server.deliverLate();
    await user.click(await ready());
    await approvedWithoutLink();
    expect(server.approvals()).toHaveLength(1);
    expect(server.commits).toEqual([R1]);
  });

  it('between the simulation and the approval: the stored answer, with the link', async () => {
    const { server, user } = await late();
    const release = server.hold(/^\/commands\/approval.approve$/);
    await user.click(await ready());
    await waitFor(() => expect(server.approvals()).toHaveLength(2));
    server.deliverLate();
    release();
    await waitFor(() => expect(location()).toBe('/'));
    expect(await screen.findByRole('link', { name: 'Open' })).toHaveAttribute('href', '/records/sales-invoice/SI-1');
    expect(server.commits).toEqual([R1]);
  });
});

it('RV53: nothing can be read either: it says that it does not know, until it can', async () => {
  const server = new ApprovalCardServer();
  const { user } = open(server);
  const approve = await ready();
  server.fault('lost');
  server.readsFail = true;
  await user.click(approve);
  expect(await screen.findByText(T[34])).toBeInTheDocument();
  expect(pageText()).not.toContain(T[33]);
  for (const name of ['Approve', 'Reject']) {
    const action = screen.queryByRole('button', { name });
    if (action) expect(action).toBeDisabled();
  }

  // Still nothing: it goes on not knowing.
  await user.click(button('Try again'));
  expect(await screen.findByText(T[34])).toBeInTheDocument();
  server.readsFail = false;
  await user.click(button('Try again'));
  await approvedWithoutLink();
  expect(server.approvals()).toHaveLength(1);
  expect(server.commits).toEqual([R1]);
});

it('a lost answer, and somebody else had approved it: her name, not one\'s own', async () => {
  const server = new ApprovalCardServer();
  const { user } = open(server);
  const approve = await ready();
  server.fault('dropped');
  const release = server.hold(/^\/approvals\//);
  await user.click(approve);
  await screen.findByText(T[32]);
  server.approveAs(ANNE);
  release();
  await waitFor(() => expect(pageText()).toContain(T[28]));
  expect(location()).toMatch(/^\/approvals\//);
  noButton('Approve');
});

describe('RV-P1: any order of answers, losses and people (property)', () => {
  /** A small seeded generator (mulberry32), so a failure can be run again. */
  const random = (seed: number) => () => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };

  it.each(Array.from({ length: 16 }, (_, i) => i + 1))('seed %i: at most one commit, none after a rejection, and the card tells the truth', async (seed) => {
    const next = random(seed);
    const pick = <V,>(values: readonly V[]) => values[Math.floor(next() * values.length)]!;
    const server = new ApprovalCardServer();
    const { user } = open(server);
    const enabled = (name: string) => {
      const found = screen.queryByRole('button', { name });
      return found && !(found as HTMLButtonElement).disabled ? found : null;
    };
    /** The card stays and names the other person who answered. */
    const answeredByAnne = () => /Anne Aas has (approved|rejected) this request/.test(pageText());
    /**
     * Nothing is under way any more. The person's own answer may stand on the card for a moment before the queue opens, so
     * only another person's ends the wait on the card.
     */
    const still = () =>
      waitFor(() => {
        if (location() === '/') return;
        expect(screen.queryByText(T[17])).toBeNull();
        expect(screen.queryByText(T[32])).toBeNull();
        expect(screen.queryByRole('button', { name: T[25] })).toBeNull();
        expect(['Approve', 'Reject', 'Try again', 'Reject request'].some((n) => enabled(n)) || answeredByAnne()).toBe(true);
      });
    const reject = async (button: HTMLElement) => {
      await user.click(button);
      await user.click(screen.getByRole('radio', { name: 'It was already done' }));
      await user.click(screen.getByRole('button', { name: 'Reject request' }));
    };
    const trail: string[] = [];
    await still();
    for (let turn = 0; turn < 6 && location() !== '/'; turn++) {
      const action = pick(['approve', 'approve', 'reject', 'late', 'anne-approves', 'anne-rejects', 'reads']);
      const fault = pick<Fault | null>([null, 'lost', 'dropped', 'late', 'error', 'error-after']);
      trail.push(`${action}/${fault}`);
      if (action === 'late') server.deliverLate();
      else if (action === 'anne-approves') server.approveAs(ANNE);
      else if (action === 'anne-rejects') server.rejectAs(ANNE, 'incorrect');
      else if (action === 'reads') server.readsFail = !server.readsFail;
      else {
        const go = action === 'approve' ? enabled('Approve') : (enabled('Reject request') ?? enabled('Reject'));
        if (go) {
          if (fault) server.fault(fault);
          if (go.textContent === 'Reject request') await user.click(go);
          else if (action === 'reject') await reject(go);
          else await user.click(go);
        } else if (enabled('Try again')) await user.click(enabled('Try again')!);
      }
      await still();
      expect(server.commits.length, trail.join(' ')).toBeLessThanOrEqual(1);
      if (server.request().status === 'rejected') expect(server.commits, trail.join(' ')).toEqual([]);
    }

    // The network is back, and what was late has come: one more press brings the card to what the server knows.
    server.readsFail = false;
    server.deliverLate();
    for (let turn = 0; turn < 3 && location() !== '/' && !answeredByAnne(); turn++) {
      const go = enabled('Try again') ?? enabled('Approve') ?? enabled('Reject request');
      if (go) await user.click(go);
      await still();
    }
    const { status, decidedBy } = server.request();
    const told = trail.join(' ');
    expect(status, told).not.toBe('pending');
    expect(server.commits, told).toHaveLength(status === 'approved' ? 1 : 0);
    if (decidedBy!.id === PEETER.id) {
      expect(location(), told).toBe('/');
      expect(pageText(), told).toContain(status === 'approved' ? APPROVED : REJECTED);
    } else {
      expect(pageText(), told).toContain(`Anne Aas has ${status} this request`);
    }
  });
});
