import { screen, waitFor } from '@testing-library/react';
import { ANNE, ApprovalCardServer, MARI, PEETER, R1, r1, type Fault } from '../test/approvalCardServer';
import { button, H, location, noButton, open, pageText, part, ready, REJECTED, T } from '../test/approvalCardPage';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV60-RV66 (#116): rejecting and withdrawing.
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

const REASONS = ['It is wrong', 'It was already done', 'It is not needed', 'It looks suspicious', 'Another reason'];

/** Opens R1 and the question. */
async function asked(server = new ApprovalCardServer(), name = 'Reject') {
  const opened = open(server);
  await waitFor(() => expect(button(name)).toBeEnabled());
  if (name === 'Reject') await ready();
  await opened.user.click(button(name));
  return { server, ...opened };
}

const reason = (name: string) => screen.getByRole('radio', { name });
const note = () => screen.getByRole('textbox', { name: /Note/ });
const status = (server: ApprovalCardServer) => server.request().status;

async function backWith(text: string) {
  await waitFor(() => expect(location()).toBe('/'));
  expect(await screen.findByText(text, { exact: false })).toBeInTheDocument();
}

describe('RV60: the question', () => {
  it('opens under the actions with five reasons and none chosen, and takes the focus', async () => {
    const { server } = await asked();
    const question = screen.getByText(T[35]);
    const radios = screen.getAllByRole('radio');
    expect(radios.map((r) => (r as HTMLInputElement).labels?.[0]?.textContent?.trim())).toEqual(REASONS);
    for (const radio of radios) expect(radio).not.toBeChecked();
    expect(note()).toHaveValue('');
    expect(button('Reject request')).toBeEnabled();
    expect(button('Cancel')).toBeEnabled();
    await waitFor(() => expect(document.activeElement === question || document.activeElement?.contains(question)).toBe(true));
    expect(document.activeElement).not.toBe(document.body);
    expect(server.rejections()).toEqual([]);
  });

  it('is in Estonian too', async () => {
    const { user } = open(new ApprovalCardServer(), { locale: 'et' });
    await user.click(await screen.findByRole('button', { name: 'Lükka tagasi' }));
    expect(screen.getByText('Miks sa selle tagasi lükkad?')).toBeInTheDocument();
    for (const name of ['See on vale', 'See on juba tehtud', 'Seda pole vaja', 'See tundub kahtlane', 'Muu põhjus']) expect(reason(name)).not.toBeChecked();
    expect(button('Lükka taotlus tagasi')).toBeInTheDocument();
    expect(button('Loobu')).toBeInTheDocument();
  });

  it('does not wait for the effect (decision 19)', async () => {
    const server = new ApprovalCardServer();
    server.hold(/approve\/simulate/);
    const { user } = open(server);
    await user.click(await screen.findByRole('button', { name: 'Reject' }));
    await user.click(reason('It is wrong'));
    await user.click(button('Reject request'));
    await backWith(REJECTED);
    expect(status(server)).toBe('rejected');
  });
});

describe('RV61: what is missing', () => {
  it('no reason', async () => {
    const { server, user } = await asked();
    await user.click(button('Reject request'));
    expect(await screen.findByText(T[36])).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByRole('radio').some((r) => r === document.activeElement || document.activeElement?.contains(r))).toBe(true));
    expect(document.activeElement).not.toBe(document.body);
    expect(server.rejections()).toEqual([]);
    expect(status(server)).toBe('pending');
  });

  it.each([
    ['Another reason without a note', 'Another reason', '', 'Say why in the note.'],
    ['a note that is too long', 'It is wrong', 'x'.repeat(501), 'The note may be at most 500 characters.'],
  ])('%s', async (_name, chosen, text, said) => {
    const { server, user } = await asked();
    await user.click(reason(chosen));
    if (text) {
      await user.click(note());
      await user.paste(text);
    }
    await user.click(button('Reject request'));
    expect(await screen.findByText(said)).toBeInTheDocument();
    // The whole note is kept, never cut to what fits.
    expect(note()).toHaveValue(text);
    expect(reason(chosen)).toBeChecked();
    await waitFor(() => expect(note()).toHaveFocus());
    expect(status(server)).toBe('pending');
    expect(location()).toMatch(/^\/approvals\//);
  });
});

describe('RV62: rejecting', () => {
  it('sends the reason and the note, and goes back to the queue', async () => {
    const { server, user } = await asked();
    await user.click(reason('It was already done'));
    await user.type(note(), 'See SI-7');
    await user.click(button('Reject request'));
    await backWith(REJECTED);
    expect(server.rejections().map((s) => s.body)).toEqual([{ commandId: expect.any(String), approvalId: R1, reason: 'duplicate', note: 'See SI-7' }]);
    expect(server.approveIds().has(server.rejections()[0]!.body!.commandId)).toBe(false);
    expect(server.commits).toEqual([]);
    expect(server.request()).toMatchObject({ status: 'rejected', decidedBy: PEETER, rejectionReason: 'duplicate', note: 'See SI-7' });
    expect(await screen.findByText('Nothing is waiting for you.')).toBeInTheDocument();
  });

  it('a double click sends one rejection', async () => {
    const { server, user } = await asked();
    await user.click(reason('It is wrong'));
    await user.dblClick(button('Reject request'));
    await backWith(REJECTED);
    expect(server.rejections()).toHaveLength(1);
  });
});

it('RV63: one\'s own request is withdrawn with the same command', async () => {
  const server = new ApprovalCardServer();
  server.caller = MARI;
  const { user } = await asked(server, 'Withdraw');
  expect(screen.getByText('Why do you withdraw it?')).toBeInTheDocument();
  noButton('Reject request');
  await user.click(reason('It is not needed'));
  await user.click(button('Withdraw request'));
  await backWith('Withdrawn: Post sales invoice. Nothing was changed.');
  expect(server.rejections().map((s) => s.body?.reason)).toEqual(['not-needed']);
  expect(status(server)).toBe('rejected');
});

it.each(['Cancel', 'Escape'])('RV64: %s closes the question and sends nothing', async (how) => {
  const { server, user } = await asked();
  await user.click(reason('It is wrong'));
  if (how === 'Cancel') await user.click(button('Cancel'));
  else await user.keyboard('{Escape}');
  await waitFor(() => expect(screen.queryByText(T[35])).toBeNull());
  expect(button('Reject')).toHaveFocus();
  expect(server.rejections()).toEqual([]);
  expect(status(server)).toBe('pending');
});

describe('RV65: no answer, or somebody else first', () => {
  const send = async (server: ApprovalCardServer, before: () => void) => {
    const opened = await asked(server);
    await opened.user.click(reason('It is wrong'));
    before();
    await opened.user.click(button('Reject request'));
    return opened;
  };

  it.each<Fault>(['lost', 'error-after'])('%s: it was rejected', async (fault) => {
    const server = new ApprovalCardServer();
    await send(server, () => server.fault(fault));
    await backWith(REJECTED);
    expect(server.rejections()).toHaveLength(1);
  });

  it.each<Fault>(['dropped', 'error'])('%s: it still waits; the same rejection keeps its id', async (fault) => {
    const server = new ApprovalCardServer();
    const { user } = await send(server, () => server.fault(fault));
    expect(await screen.findByText(T[39])).toBeInTheDocument();
    expect(pageText()).not.toContain(T[33]);
    await user.click(button('Reject request'));
    await backWith(REJECTED);
    const [first, second] = server.rejections().map((s) => s.body);
    expect(second).toEqual(first);
  });

  it('a changed rejection has a new id (decision 15)', async () => {
    const server = new ApprovalCardServer();
    const { user } = await send(server, () => server.fault('dropped'));
    await screen.findByText(T[39]);
    await user.type(note(), 'Wrong month');
    await user.click(button('Reject request'));
    await backWith(REJECTED);
    const [first, second] = server.rejections().map((s) => s.body);
    expect(second).toMatchObject({ reason: 'incorrect', note: 'Wrong month' });
    expect(second!.commandId).not.toBe(first!.commandId);
  });

  it('it arrived late, and is sent again: told as rejected, once', async () => {
    const server = new ApprovalCardServer();
    const { user } = await send(server, () => server.fault('late'));
    await screen.findByText(T[39]);
    server.deliverLate();
    await user.click(button('Reject request'));
    await backWith(REJECTED);
    expect(server.request()).toMatchObject({ status: 'rejected', decidedBy: PEETER });
  });

  it('nothing can be read either', async () => {
    const server = new ApprovalCardServer();
    const { user } = await send(server, () => {
      server.fault('lost');
      server.readsFail = true;
    });
    expect(await screen.findByText(T[34])).toBeInTheDocument();
    for (const name of ['Approve', 'Reject', 'Reject request']) {
      const action = screen.queryByRole('button', { name });
      if (action) expect(action).toBeDisabled();
    }
    server.readsFail = false;
    await user.click(button('Try again'));
    await backWith(REJECTED);
  });

  it('Anne had approved it: her name, and it stays approved', async () => {
    const server = new ApprovalCardServer();
    await send(server, () => server.approveAs(ANNE));
    await waitFor(() => expect(pageText()).toContain(T[28]));
    noButton('Reject request');
    noButton('Reject');
    expect(server.request().status).toBe('approved');
    expect(server.commits).toEqual([R1]);
  });
});

describe('RV66: a card opened after the answer', () => {
  it.each([
    ['approved', { status: 'approved', decidedBy: ANNE }, T[28]],
    ['rejected', { status: 'rejected', decidedBy: ANNE, rejectionReason: 'duplicate', note: 'See SI-7' }, 'Anne Aas has rejected this request: It was already done.'],
  ] as const)('%s: who answered, the request, no effect and no actions', async (_name, fields, text) => {
    const server = new ApprovalCardServer(r1(fields));
    open(server);
    await waitFor(() => expect(pageText()).toContain(text));
    expect(pageText()).not.toContain(T[1]);
    expect(part(H.asked)).toHaveTextContent('Monthly fee');
    expect(screen.queryByRole('region', { name: H.effect })).toBeNull();
    for (const name of ['Approve', 'Reject', 'Withdraw']) noButton(name);
    expect(server.simulations()).toEqual([]);
  });
});
