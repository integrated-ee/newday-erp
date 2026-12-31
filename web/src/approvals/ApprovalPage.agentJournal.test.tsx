import { screen, waitFor, within } from '@testing-library/react';
import { agentJournal, ApprovalCardServer, journalStep, LABELS, MARI, PEETER, R1, r1, refusal, stored } from '../test/approvalCardServer';
import { before, button, H, location, noButton, open, pageText, part, ready, T } from '../test/approvalCardPage';
import { givenPhone } from '../test/phone';

/*
 * Spec docs/specs/agent-journals.md, AJ30 and AJ31 (#1105): the card of a general journal the reader's own agent prepared. Mari is
 * the person the agent acts for. The layout itself at 320 px is no matter of jsdom; here the app has its phone layout.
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
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const PREPARED = {
  en: 'Your agent prepared this. Check the lines: it is posted when you approve.',
  et: 'Selle koostas sinu agent. Kontrolli ridu: kanne postitatakse, kui sa selle kinnitad.',
} as const;

const OWN_ET = 'See on sinu enda või sinu agendi taotlus. Selle peab kinnitama teine inimene; tema näeb siin, mis juhtub.';

const WORDS = {
  en: { approve: 'Approve', withdraw: 'Withdraw', reject: 'Reject', asked: H.asked, effect: H.effect, own: T[20], done: 'Approved: Post general journal.' },
  et: { approve: 'Kinnita', withdraw: 'Võta tagasi', reject: 'Lükka tagasi', asked: 'Mida taotleti', effect: 'Mis juhtub, kui kinnitad', own: OWN_ET, done: 'Kinnitatud: Kirjenda pearaamatu kanne.' },
} as const;

const mine = (request = agentJournal()) => {
  const server = new ApprovalCardServer(request);
  server.caller = MARI;
  server.effect = () => [journalStep()];
  return server;
};

describe('AJ30: a journal my agent prepared', () => {
  it.each([
    ['en', false],
    ['en', true],
    ['et', false],
    ['et', true],
  ] as const)('shows the lines and the effect, and is approved by me, in %s (phone: %s)', async (locale, phone) => {
    if (phone) givenPhone();
    const words = WORDS[locale];
    const server = mine();
    const { user } = open(server, { locale });
    await waitFor(() => expect(button(words.approve)).toBeEnabled());

    // The text stands above the actions, and the one that sends her to somebody else is gone.
    const text = screen.getByText(PREPARED[locale]);
    expect(before(text, button(words.approve))).toBe(true);
    expect(before(text, button(words.withdraw))).toBe(true);
    expect(pageText()).not.toContain(words.own);

    // What the agent asked for, and what it does.
    const asked = part(words.asked);
    for (const cell of ['4100', '2000', 'Office rent', 'Rent owed']) expect(asked).toHaveTextContent(cell);
    const effect = part(words.effect);
    for (const cell of ['4100', '2000', '500']) expect(effect).toHaveTextContent(cell);
    expect(effect).toHaveTextContent('GJ-1');
    expect(before(effect, button(words.approve))).toBe(true);

    // It is her own request, so it is withdrawn, not rejected.
    expect(button(words.withdraw)).toBeEnabled();
    noButton(words.reject);
    expect(server.commits).toEqual([]);

    await user.click(button(words.approve));
    await waitFor(() => expect(location()).toBe('/'));
    expect(await screen.findByText(words.done, { exact: false })).toBeInTheDocument();
    expect(server.approvals().map((s) => s.body)).toEqual([{ commandId: expect.any(String), approvalId: R1 }]);
    expect(server.commits).toEqual([R1]);
    expect(server.request().decidedBy).toEqual(MARI);
  });

  it('can be withdrawn, and nothing is posted', async () => {
    const server = mine();
    const { user } = open(server);
    await ready();
    await user.click(button('Withdraw'));
    await user.click(await screen.findByRole('radio', { name: 'It is not needed' }));
    await user.click(button('Withdraw request'));
    await waitFor(() => expect(location()).toBe('/'));
    expect(server.rejections().map((s) => s.body?.reason)).toEqual(['not-needed']);
    expect(server.commits).toEqual([]);
  });

  it('AJ6: says to sign in again when my sign-in is not known, and after a new one shows the effect', async () => {
    const server = mine();
    server.refused = refusal(422, 'kernel.signed-in-person-required');
    const { unmount } = open(server);
    expect(await screen.findByText(T[23])).toBeInTheDocument();
    expect(part(H.effect)).toHaveTextContent('Only a person who is signed in can do this.');
    // Another person is not what helps (decision 4).
    expect(pageText()).not.toContain(T[20]);
    noButton('Approve');
    expect(button('Withdraw')).toBeEnabled();
    expect(server.commits).toEqual([]);
    unmount();

    server.refused = null;
    open(server);
    await ready();
    expect(pageText()).not.toContain(T[23]);
  });

  it.each(['en', 'et'] as const)('AJ10: does not promise that it is posted when its period was closed meanwhile, in %s', async (locale) => {
    const words = WORDS[locale];
    const server = mine();
    server.refused = refusal(422, 'period.closed', { from: '2026-11-01', to: '2026-11-30', date: '2026-11-30' }, { command: 'period.reopen', reason: 'Reopen the period.' });
    open(server, { locale });
    // The refusal has arrived.
    expect(await screen.findByRole('button', { name: locale === 'en' ? 'Try again' : 'Proovi uuesti' })).toBeInTheDocument();

    expect(pageText()).not.toContain(PREPARED[locale]);
    // Another person is not what helps either.
    expect(pageText()).not.toContain(words.own);
    noButton(words.approve);
    noButton(words.reject);
    expect(button(words.withdraw)).toBeEnabled();
    expect(server.commits).toEqual([]);
  });

  it('is for another person a request like any other: no such text, and Reject', async () => {
    const server = mine();
    server.caller = PEETER;
    open(server);
    await ready();
    expect(pageText()).not.toContain(PREPARED.en);
    expect(button('Reject')).toBeEnabled();
    noButton('Withdraw');
  });
});

describe('AJ31: my agent\'s request that another person has to approve', () => {
  const vendor = () =>
    r1({
      labels: LABELS.createVendor,
      steps: [stored('vendor.create', LABELS.createVendor, { vendorId: crypto.randomUUID(), name: 'Näidis Tarnija OÜ', postingGroup: 'DOMESTIC', bankAccounts: [{ iban: 'EE367700771000000001', bic: null }] })],
      policy: { rule: 'consequence-class', policyVersion: null, consequenceClass: true, followUp: null },
    });

  it.each([
    ['a vendor with a bank account', vendor],
    ['a journal a rule holds', () => agentJournal({ ownPersonMayApprove: false })],
  ])('has no effect and no Approve for me, and can be withdrawn: %s', async (_, request) => {
    const server = mine(request());
    open(server);
    expect(await screen.findByText(T[20])).toBeInTheDocument();
    expect(within(part(H.effect)).getByText(T[20])).toBeInTheDocument();
    expect(pageText()).not.toContain(PREPARED.en);
    noButton('Approve');
    noButton('Reject');
    expect(button('Withdraw')).toBeEnabled();
    expect(server.simulations()).toEqual([]);
  });
});
