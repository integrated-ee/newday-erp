import { screen, waitFor } from '@testing-library/react';
import { AGENT, agentJournal, ApprovalCardServer, journalStep, LABELS, MARI, PEETER, R1, r1, stored } from '../test/approvalCardServer';
import { before, button, cardPath, H, location, noButton, open, pageText, part, T } from '../test/approvalCardPage';
import { givenPhone } from '../test/phone';

/*
 * Spec docs/specs/second-person-setting.md decision 9, SP20 (#1107): the card of the reader's own or their agent's request in a
 * company that needs no second person. The layout itself at 320 px is no matter of jsdom; here the app has its phone layout.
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

const WORDS = {
  en: {
    check: "This is your own request, or your agent's. Check it: nobody else has to approve it.",
    another: T[20],
    nested: "This request approves one of your own, or your agent's. Another person has to approve it.",
    prepared: 'Your agent prepared this. Check the lines: it is posted when you approve.',
    refused: 'You cannot approve your own request.',
    approve: 'Approve',
    withdraw: 'Withdraw',
    reject: 'Reject',
    effect: H.effect as string,
    done: 'Approved: Post sales invoice.',
  },
  et: {
    check: 'See on sinu enda või sinu agendi taotlus. Kontrolli see üle: teine inimene seda kinnitama ei pea.',
    another: 'See on sinu enda või sinu agendi taotlus. Selle peab kinnitama teine inimene; tema näeb siin, mis juhtub.',
    nested: 'See taotlus kinnitab sinu enda või sinu agendi taotluse. Selle peab kinnitama teine inimene.',
    prepared: 'Selle koostas sinu agent. Kontrolli ridu: kanne postitatakse, kui sa selle kinnitad.',
    refused: 'Oma taotlust ei saa ise kinnitada.',
    approve: 'Kinnita',
    withdraw: 'Võta tagasi',
    reject: 'Lükka tagasi',
    effect: 'Mis juhtub, kui kinnitad',
    done: 'Kinnitatud: Kinnita müügiarve.',
  },
} as const;

/** Mari reads; the company needs no second person. */
function off(...requests: Parameters<typeof r1>[0][]) {
  const server = new ApprovalCardServer(...requests.map((fields) => r1(fields)));
  server.caller = MARI;
  server.secondPersonRequired = false;
  return server;
}

describe('SP20: my own request in a company that needs no second person', () => {
  it.each([
    ['en', false],
    ['en', true],
    ['et', false],
    ['et', true],
  ] as const)('shows the text and the effect, and is approved by me, in %s (phone: %s)', async (locale, phone) => {
    if (phone) givenPhone();
    const words = WORDS[locale];
    const server = off();
    const { user } = open(server, { locale });
    await waitFor(() => expect(button(words.approve)).toBeEnabled());

    const text = screen.getByText(words.check);
    expect(before(text, button(words.approve))).toBe(true);
    expect(pageText()).not.toContain(words.another);
    expect(pageText()).not.toContain(words.prepared);
    expect(part(words.effect)).toHaveTextContent('SI-1');
    expect(button(words.withdraw)).toBeEnabled();
    noButton(words.reject);
    expect(server.commits).toEqual([]);

    await user.click(button(words.approve));
    await waitFor(() => expect(location()).toBe('/'));
    expect(await screen.findByText(words.done, { exact: false })).toBeInTheDocument();
    expect(server.commits).toEqual([R1]);
    expect(server.request().decidedBy).toEqual(MARI);
  });

  it('is the same for what I asked for myself', async () => {
    const server = off({ requestedBy: MARI, onBehalfOf: null });
    open(server);
    expect(await screen.findByText(WORDS.en.check)).toBeInTheDocument();
    await waitFor(() => expect(button('Approve')).toBeEnabled());
  });

  it.each(['en', 'et'] as const)('shows the refusal, and the request waits, when a second person is needed again meanwhile, in %s', async (locale) => {
    const words = WORDS[locale];
    const server = off();
    const { user } = open(server, { locale });
    await waitFor(() => expect(button(words.approve)).toBeEnabled());

    server.secondPersonRequired = true;
    await user.click(button(words.approve));

    // Either the refusal itself, or the text of the request read again, says that another person has to.
    await waitFor(() => expect([words.refused, words.another].some((text) => pageText().includes(text))).toBe(true));
    expect(server.commits).toEqual([]);
    expect(server.request().status).toBe('pending');
    expect(location()).toBe(cardPath());
  });

  it.each(['en', 'et'] as const)('keeps the text of an agent\'s journal, in %s', async (locale) => {
    const server = new ApprovalCardServer(agentJournal());
    server.caller = MARI;
    server.secondPersonRequired = false;
    server.effect = () => [journalStep()];
    open(server, { locale });
    expect(await screen.findByText(WORDS[locale].prepared)).toBeInTheDocument();
    expect(pageText()).not.toContain(WORDS[locale].check);
  });

  it.each(['en', 'et'] as const)('does not say of a request around mine that another person has to approve it (T55), in %s', async (locale) => {
    const words = WORDS[locale];
    const R2 = 'aaaaaaaa-0000-4000-8000-000000000002';
    const server = off({}, { id: R2, requestedBy: PEETER, onBehalfOf: null, labels: LABELS.approve, steps: [stored('approval.approve', LABELS.approve, { approvalId: R1 })] });
    open(server, { locale, at: cardPath(R2) });
    await waitFor(() => expect(button(words.approve)).toBeEnabled());
    expect(pageText()).not.toContain(words.nested);
  });

  it('is for another person a request like any other', async () => {
    const server = off();
    server.caller = PEETER;
    open(server);
    await waitFor(() => expect(button('Approve')).toBeEnabled());
    expect(pageText()).not.toContain(WORDS.en.check);
    expect(button('Reject')).toBeEnabled();
    noButton('Withdraw');
  });

  it('gives an agent no Approve', async () => {
    const server = off();
    server.caller = AGENT;
    open(server);
    expect(await screen.findByText(T[20])).toBeInTheDocument();
    noButton('Approve');
  });

  it('says that another person has to approve it while a second person is needed', async () => {
    const server = off();
    server.secondPersonRequired = true;
    open(server);
    expect(await screen.findByText(T[20])).toBeInTheDocument();
    expect(pageText()).not.toContain(WORDS.en.check);
    noButton('Approve');
  });
});
