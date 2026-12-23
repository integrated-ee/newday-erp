import { screen, waitFor, within } from '@testing-library/react';
import { AGENT, ApprovalCardServer, CUSTOMER_ID, DEMO_ID, effectStep, invoiceStep, LABELS, R1, r1, refusal, stored } from '../test/approvalCardServer';
import { before, button, cardPath, H, noButton, open, pageText, part, ready, SECOND, T } from '../test/approvalCardPage';

/*
 * Spec docs/specs/approval-review-card.md, increment A2, RV10-RV26 (#116): the queue's link and what the card shows. What
 * the reader may not see is said, and nothing the approval writes is left out without a word.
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

const INNER = 'aaaaaaaa-0000-4000-8000-000000000009';

/** The smallest piece of the page around `label` that has a *Details* of its own. */
function detailsOf(label: HTMLElement): HTMLElement {
  for (let at: HTMLElement | null = label; at; at = at.parentElement) {
    const found = within(at).queryAllByText('Details');
    if (found.length > 0) return found[0]!;
  }
  throw new Error('No Details.');
}

describe('RV10: the queue', () => {
  const notice = { id: 'n-1', title: 'Create customer', command: 'customer.create', actor: { kind: 'agent', name: AGENT.id }, createdAt: '2026-12-22T07:00:00Z', status: 'notice', kind: 'notice', labels: LABELS.createCustomer };
  const problem = { id: 'schedule:rates', title: 'Schedule Rates did not run', command: 'schedule.update', actor: { kind: 'system', name: 'Scheduler' }, createdAt: '2026-12-22T06:00:00Z', status: 'waiting', kind: 'problem', labels: null };
  const queue = () => screen.findByRole('table', { name: /Queue|Töölaud/ });

  it.each([
    ['en', 'Post sales invoice', 'Create customer', 'Notice', 'for Mari Maasikas'],
    ['et', 'Kinnita müügiarve', 'Loo klient', 'Teade', 'Mari Maasikas nimel'],
  ] as const)('links a request to its card and nothing else, in %s', async (locale, title, noticeTitle, status, forWhom) => {
    const server = new ApprovalCardServer();
    server.otherItems = [notice, problem];
    open(server, { at: '/', locale });

    const table = await queue();
    expect(within(table).getByRole('link', { name: title })).toHaveAttribute('href', cardPath());
    expect(within(table).getAllByRole('link')).toHaveLength(1);
    const rows = within(table).getAllByRole('row');
    await waitFor(() => expect(rows[1]).toHaveTextContent('Agent · Billing agent'));
    expect(rows[1]).toHaveTextContent(forWhom);
    expect(rows[2]).toHaveTextContent(noticeTitle);
    expect(within(rows[2]!).getByText(status)).toBeInTheDocument();
    expect(rows[3]).toHaveTextContent('Schedule Rates did not run');
  });
});

describe('RV11: the card of an invoice an agent asks for', () => {
  it('says who asked, why a person is needed, what was asked and what it does', async () => {
    open(new ApprovalCardServer());
    const approve = await ready();

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Post sales invoice');
    expect(screen.getByText(T[1])).toBeInTheDocument();
    // 08:12 UTC is 10:12 in the company's zone, whatever the browser's.
    await waitFor(() => expect(pageText()).toMatch(/Asked by\s?Agent · Billing agent\s?for Mari Maasikas, 2026-12-22 10:12/));
    expect(part(H.why)).toHaveTextContent('The policy rule “agent-invoices” asks for a person\'s approval.');
    expect(part(H.why)).not.toHaveTextContent(T[4]);

    const reason = part(H.reason);
    expect(reason).toHaveTextContent(T[6]);
    expect(reason).toHaveTextContent('Monthly fee for December');
    expect(reason).toHaveTextContent('Põhja Kohvik');

    const asked = part(H.asked);
    expect(asked).toHaveTextContent('Post sales invoice');
    await waitFor(() => expect(asked).toHaveTextContent('Põhja Kohvik OÜ'));
    expect(asked).not.toHaveTextContent(CUSTOMER_ID);
    expect(within(within(asked).getByRole('table')).getByText('Monthly fee')).toBeInTheDocument();

    const effect = part(H.effect);
    expect(effect).toHaveTextContent(/Worked out at (2026-12-22 )?11:30 from the books as they are now\./);
    expect(effect).toHaveTextContent('Sales invoice posted');
    expect(effect).toHaveTextContent(T[12]);
    expect(effect).toHaveTextContent('Commands: 1. Journal entries: 1.');
    const journal = within(effect).getAllByRole('table').find((t) => within(t).queryByText('1200') !== null)!;
    const line = (account: string) => within(within(journal).getByText(account).closest('tr')!).getAllByRole('cell').map((c) => c.textContent);
    expect(line('1200').slice(-2)).toEqual(['124.00', '']);
    expect(line('3000').slice(-2)).toEqual(['', '100.00']);
    expect(line('2410').slice(-2)).toEqual(['', '24.00']);

    expect(button('Reject')).toBeEnabled();
    // The effect is read first (The card, 7).
    expect(before(effect, approve)).toBe(true);
    expect(pageText()).not.toContain(T[11]);
    expect(pageText()).not.toContain('Requests you approve with this one');
  });

  it('is in Estonian too', async () => {
    open(new ApprovalCardServer(), { locale: 'et' });
    await waitFor(() => expect(button('Kinnita')).toBeEnabled());
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Kinnita müügiarve');
    expect(screen.getByText('Ootab kinnitamist')).toBeInTheDocument();
    expect(part('Miks on vaja inimest')).toHaveTextContent('Poliitika reegel „agent-invoices” nõuab inimese kinnitust.');
    expect(part('Põhjus ja allikad')).toHaveTextContent('Selle kirjutas taotleja. Süsteem ei ole seda kontrollinud.');
    expect(part('Mida taotleti')).toHaveTextContent('Kande kuupäev');
    expect(part('Mis juhtub, kui kinnitad')).toHaveTextContent('Käske: 1. Kandeid: 1.');
    expect(part('Mis juhtub, kui kinnitad')).toHaveTextContent('Dokumendinumbrid võivad erineda: need antakse kinnitamisel.');
    expect(button('Lükka tagasi')).toBeEnabled();
    expect(pageText()).not.toMatch(/heaks kii/i);
  });

  it('asks for the effect as the approval itself, once', async () => {
    const server = new ApprovalCardServer();
    open(server);
    await ready();
    expect(server.simulations()).toHaveLength(1);
    expect(server.simulations()[0]!.body).toEqual({ commandId: expect.stringMatching(/^[0-9a-f-]{36}$/), approvalId: R1 });
    expect(server.approvals()).toEqual([]);
    expect(server.commits).toEqual([]);
  });
});

describe('RV12-RV14: why, and the asker\'s words', () => {
  it('RV12: a consequence class', async () => {
    open(new ApprovalCardServer(r1({ policy: { rule: 'consequence-class', policyVersion: null, consequenceClass: true, followUp: null } })));
    await ready();
    expect(part(H.why)).toHaveTextContent(T[4]);
    expect(part(H.why)).not.toHaveTextContent('The policy rule');
  });

  it('RV13: a command that runs along held it, and is marked', async () => {
    const created = 'cccccccc-0000-4000-8000-000000000007';
    const server = new ApprovalCardServer(
      r1({
        policy: { rule: 'agent-customers', policyVersion: 1, consequenceClass: false, followUp: { command: 'customer.create', commandId: created, followUpOf: 'sales.post-invoice' } },
        followUps: [stored('customer.create', LABELS.createCustomer, { customerId: CUSTOMER_ID, name: 'Acme' }, created)],
      }),
    );
    server.effect = () => [invoiceStep(), effectStep({ command: 'customer.create', commandId: created })];
    open(server);
    await ready();
    expect(part(H.why)).toHaveTextContent('It needs a person because of “Create customer”, which runs along with it.');
    const effect = part(H.effect);
    const mark = within(effect).getAllByText(T[11]);
    expect(mark).toHaveLength(1);
    expect(before(within(effect).getByText('Sales invoice posted'), mark[0]!)).toBe(true);
  });

  it('RV14: no reason and no sources', async () => {
    open(new ApprovalCardServer(r1({ reason: null, sources: [] })));
    await ready();
    expect(part(H.reason)).toHaveTextContent(T[7]);
    expect(within(part(H.reason)).queryByRole('list')).toBeNull();
    expect(part(H.reason)).not.toHaveTextContent('Sources named by the one who asked');
  });
});

it('RV15: a plan of three commands is numbered, and its effects keep the order', async () => {
  const [a, b] = ['cccccccc-0000-4000-8000-0000000000a1', 'cccccccc-0000-4000-8000-0000000000a2'];
  const create = (id: string, name: string) => stored('customer.create', LABELS.createCustomer, { customerId: crypto.randomUUID(), name }, id);
  const made = (id: string, name: string) => effectStep({ command: 'customer.create', commandId: id, records: [{ record: `sales.customer/${DEMO_ID}:${id}`, version: 1, data: { name } }] });
  const server = new ApprovalCardServer(r1({ labels: { en: 'Create customer + 2 more', et: 'Loo klient + veel 2' }, steps: [create(a!, 'Alfa'), create(b!, 'Beeta'), r1().steps[0]!] }));
  server.effect = () => [made(a!, 'Alfa'), made(b!, 'Beeta'), invoiceStep()];
  open(server);
  const approve = await ready();

  const items = within(part(H.asked)).getAllByRole('listitem').filter((li) => li.parentElement?.tagName === 'OL');
  expect(items.map((li) => /Alfa|Beeta|Monthly fee/.exec(li.textContent ?? '')?.[0])).toEqual(['Alfa', 'Beeta', 'Monthly fee']);
  const effect = part(H.effect).textContent ?? '';
  const at = ['Alfa', 'Beeta', 'Sales invoice posted'].map((text) => effect.indexOf(text));
  expect(at.every((i) => i >= 0)).toBe(true);
  expect(at).toEqual([...at].sort((x, y) => x - y));
  expect(part(H.effect)).toHaveTextContent('Commands: 3. Journal entries: 1.');
  // One Approve covers all of them.
  expect(screen.getAllByRole('button', { name: 'Approve' })).toEqual([approve]);
});

it('RV16: a warning stands first in the effect and stops nothing', async () => {
  const server = new ApprovalCardServer();
  server.effect = () => [invoiceStep('SI-1', { warnings: [{ code: 'test.over-limit', message: 'The customer is over the credit limit.', field: null, rule: null, suggestion: null, args: null }] })];
  open(server);
  await ready();
  const effect = part(H.effect);
  const warning = within(effect).getByText('The customer is over the credit limit.');
  expect(within(effect).getByText('Warnings')).toBeInTheDocument();
  expect(before(warning, within(effect).getByText('Sales invoice posted'))).toBe(true);
});

it('RV17: a request that posts nothing says so', async () => {
  const id = 'cccccccc-0000-4000-8000-000000000008';
  const server = new ApprovalCardServer(r1({ labels: LABELS.createCustomer, steps: [stored('customer.create', LABELS.createCustomer, { customerId: CUSTOMER_ID, name: 'Acme' }, id)] }));
  server.effect = () => [effectStep({ command: 'customer.create', commandId: id, records: [{ record: `sales.customer/${DEMO_ID}:${CUSTOMER_ID}`, version: 1, data: { name: 'Acme' } }] })];
  open(server);
  await ready();
  expect(part(H.effect)).toHaveTextContent(T[10]);
  expect(part(H.effect)).toHaveTextContent('Commands: 1. Journal entries: 0.');
  expect(within(part(H.effect)).queryByText('Debit')).toBeNull();
});

it('RV18: text of the request is only text', async () => {
  const nasty = '<b>Pay now</b> https://example.com/approve [Approve](x) \u202Eevoli\u2066\u200B';
  const request = r1({ reason: nasty, sources: [{ kind: 'file', id: 'f-1', label: nasty }] });
  request.steps[0]!.input = { ...request.steps[0]!.input, reference: nasty };
  open(new ApprovalCardServer(request));
  await ready();

  const shown = '<b>Pay now</b> https://example.com/approve [Approve](x) [U+202E]evoli[U+2066][U+200B]';
  for (const name of [H.reason, H.asked]) {
    expect(part(name)).toHaveTextContent(shown);
    expect(within(part(name)).getAllByText(shown, { exact: false })[0]!.closest('bdi, [dir="auto"]')).not.toBeNull();
  }
  expect(document.body.textContent).not.toMatch(/[\u061C\u200B-\u200F\u202A-\u202E\u2066-\u2069\uFEFF]/);
  expect([...document.querySelectorAll('b, strong')].filter((e) => e.textContent === 'Pay now')).toEqual([]);
  expect([...document.querySelectorAll('a')].filter((a) => /example|^x$/.test(a.getAttribute('href') ?? ''))).toEqual([]);
  expect(screen.getAllByRole('button', { name: /Approve/ })).toHaveLength(1);
});

describe('RV19: what is long is cut and says so', () => {
  it('a text of 900 characters', async () => {
    const { user } = open(new ApprovalCardServer(r1({ reason: 'a'.repeat(300) + 'b'.repeat(600) })));
    await ready();
    const reason = part(H.reason);
    expect(reason).toHaveTextContent('a'.repeat(300));
    expect(reason).not.toHaveTextContent('ab');
    await user.click(within(reason).getByRole('button', { name: 'Show all (900)' }));
    expect(reason).toHaveTextContent('b'.repeat(600));
  });

  it('25 commands', async () => {
    const ids = Array.from({ length: 25 }, () => crypto.randomUUID());
    const name = (i: number) => `Customer-${String(i + 1).padStart(2, '0')}`;
    const server = new ApprovalCardServer(r1({ steps: ids.map((id, i) => stored('customer.create', LABELS.createCustomer, { customerId: crypto.randomUUID(), name: name(i) }, id)) }));
    server.effect = () => ids.map((id) => effectStep({ command: 'customer.create', commandId: id }));
    const { user } = open(server);
    await ready();
    const asked = part(H.asked);
    expect(asked).toHaveTextContent('Customer-20');
    expect(asked).not.toHaveTextContent('Customer-21');
    expect(part(H.effect)).toHaveTextContent('Commands: 25.');
    await user.click(within(asked).getByRole('button', { name: 'Show all (25)' }));
    expect(asked).toHaveTextContent('Customer-25');
  });

  it('80 journal lines', async () => {
    const step = invoiceStep();
    step.journalEntries[0]!.lines = Array.from({ length: 80 }, (_, i) => ({ account: String(5001 + i), amount: i % 2 === 0 ? 10 : -10, dimensions: {}, description: null }));
    const server = new ApprovalCardServer();
    server.effect = () => [step];
    const { user } = open(server);
    await ready();
    const effect = part(H.effect);
    expect(within(effect).getByText('5050')).toBeInTheDocument();
    expect(within(effect).queryByText('5051')).toBeNull();
    // Part of the lines never looks like an entry that does not balance.
    expect(within(effect).queryByText('Not balanced')).toBeNull();
    await user.click(within(effect).getByRole('button', { name: 'Show all (80)' }));
    expect(within(effect).getByText('5080')).toBeInTheDocument();
  });
});

it('RV20: a withheld command says that its content may not be seen', async () => {
  const labels = { en: 'Invite person', et: 'Kutsu inimene' };
  const invite = { command: 'identity.invite-person', commandId: crypto.randomUUID(), labels, input: null, withheld: true, redacted: null };
  open(new ApprovalCardServer(r1({ steps: [r1().steps[0]!, invite] })));
  await ready();
  expect(part(H.asked)).toHaveTextContent('Invite person');
  expect(within(part(H.asked)).getAllByText(T[15])).toHaveLength(1);
});

describe('RV21: a request that approves another request', () => {
  const approves = 'cccccccc-0000-4000-8000-000000000009';
  const nested = () => {
    const server = new ApprovalCardServer(r1({ labels: LABELS.approve, requestedBy: { kind: 'person', id: 'p-anne' }, onBehalfOf: null, steps: [stored('approval.approve', LABELS.approve, { approvalId: INNER }, approves)] }));
    server.effect = () => [effectStep({ command: 'approval.approve', commandId: approves, events: [{ stream: `approval/${DEMO_ID}:${INNER}`, type: 'approval.approved', data: { approvalId: INNER } }] }), invoiceStep()];
    return server;
  };

  it('links to the inner card, lists what it runs and counts it above Approve', async () => {
    open(nested());
    const approve = await ready();
    expect(within(part(H.asked)).getByRole('link', { name: T[16] })).toHaveAttribute('href', cardPath(INNER));
    expect(part(H.effect)).toHaveTextContent('Sales invoice posted');
    const count = screen.getByText('Requests you approve with this one: 1.');
    expect(before(count, approve)).toBe(true);
  });
});

describe('RV22, RV23: the effect is slow, or does not come', () => {
  it('RV22: the request is shown at once; it cannot be approved yet, and can be rejected', async () => {
    const server = new ApprovalCardServer();
    const release = server.hold(/approve\/simulate/);
    open(server);
    expect(await screen.findByText(T[17])).toBeInTheDocument();
    expect(part(H.asked)).toHaveTextContent('Monthly fee');
    expect(button('Approve')).toBeDisabled();
    expect(button('Reject')).toBeEnabled();
    release();
    await ready();
    expect(screen.queryByText(T[17])).toBeNull();
  });

  it.each(['no answer', 'a 503'])('RV23: %s', async (how) => {
    const server = new ApprovalCardServer();
    const { fetch } = server;
    let failing = true;
    Object.assign(server, {
      fetch: (async (input, init) => {
        if (failing && String(input).endsWith('/simulate')) {
          if (how === 'no answer') throw new TypeError('Failed to fetch');
          return new Response('', { status: 503 });
        }
        return fetch(input, init);
      }) as typeof globalThis.fetch,
    });
    const { user } = open(server);
    expect(await screen.findByText(T[18])).toBeInTheDocument();
    expect(button('Approve')).toBeDisabled();
    expect(button('Reject')).toBeEnabled();
    failing = false;
    await user.click(within(part(H.effect)).getByRole('button', { name: 'Try again' }));
    await ready();
    expect(screen.queryByText(T[18])).toBeNull();
  });
});

describe('RV24: no such request here', () => {
  const gone = async () => {
    expect(await screen.findByText(T[19])).toBeInTheDocument();
    expect(screen.getByRole('link', { name: T[30] }).getAttribute('href')).toMatch(/^\/(#queue)?$/);
    noButton('Approve');
    noButton('Reject');
  };

  it.each(['aaaaaaaa-0000-4000-8000-00000000ffff', 'abc'])('an unknown id: %s', async (id) => {
    const server = new ApprovalCardServer();
    open(server, { at: cardPath(id) });
    await gone();
    expect(server.simulations()).toEqual([]);
  });

  it('the company is switched on an open card', async () => {
    const { switchTo } = open(new ApprovalCardServer());
    await ready();
    switchTo(SECOND);
    await gone();
    expect(pageText()).not.toMatch(/Monthly fee|agent-invoices|Sales invoice posted|Billing agent/);
  });

  it('an answer for the first company that comes after the switch shows nothing', async () => {
    const server = new ApprovalCardServer();
    const release = server.hold(/^\/approvals\//);
    const { switchTo } = open(server);
    switchTo(SECOND);
    await gone();
    release();
    await new Promise((resolve) => setTimeout(resolve, 50));
    await gone();
    expect(pageText()).not.toMatch(/Monthly fee|agent-invoices/);
  });
});

describe('RV25: nothing that the approval clears is left out', () => {
  /** What stands beside a label under What was asked. */
  const valueOf = (label: string) => {
    const at = within(part(H.asked)).getByText(label);
    const row = at.closest('tr, li, div')!;
    return (row.textContent ?? '').replace(label, '').trim();
  };

  it('a cleared value, zero and no', async () => {
    const input = { customerId: CUSTOMER_ID, name: null, paymentTermsDays: 0, vatNumber: null, blocked: false };
    open(new ApprovalCardServer(r1({ labels: LABELS.updateCustomer, steps: [stored('customer.update', LABELS.updateCustomer, input)] })));
    await ready();
    expect(valueOf('VAT number')).toBe(T[40]);
    expect(valueOf('Payment terms (days)')).toBe('0');
    expect(valueOf('Blocked')).toBe('No');
    // `name` cannot be cleared: its null changes nothing.
    expect(within(part(H.asked)).queryByText('Name')).toBeNull();
  });

  it('an empty list', async () => {
    const labels = { en: 'Update calendar', et: 'Muuda kalendrit' };
    const input = { code: 'EE', name: null, workingDays: null, hoursPerDay: null, holidaySet: null, nonWorkingDays: [], expectedVersion: null };
    open(new ApprovalCardServer(r1({ labels, steps: [stored('calendar.update', labels, input)] })));
    await ready();
    expect(valueOf('Non-working days')).toBe(T[40]);
    expect(valueOf('Holiday set')).toBe(T[40]);
    expect(within(part(H.asked)).queryByText('Hours per day')).toBeNull();
  });

  it('a field without a label shows its contract name (decision 7)', async () => {
    const labels = { en: 'partner.do-thing', et: 'partner.do-thing' };
    open(new ApprovalCardServer(r1({ labels, steps: [stored('partner.do-thing', labels, { secretFee: '12.50' })] })));
    await ready();
    expect(valueOf('secretFee')).toBe('12.50');
  });
});

it('RV26: the fields of an event are behind Details, closed at first, opened by keyboard', async () => {
  const { user } = open(new ApprovalCardServer());
  await ready();
  const effect = part(H.effect);
  const details = detailsOf(within(effect).getByText('Sales invoice posted'));
  const due = () => within(effect).queryAllByText('Due date').find((e) => e.checkVisibility?.() ?? isShown(e));
  const isShown = (e: HTMLElement) => {
    for (let at = e.parentElement; at; at = at.parentElement) if (at.tagName === 'DETAILS' && !(at as HTMLDetailsElement).open) return false;
    return !e.closest('[hidden]');
  };
  expect(due()).toBeUndefined();

  const control = details.closest('summary, button') as HTMLElement;
  control.focus();
  expect(control).toHaveFocus();
  await user.keyboard('{Enter}');
  // jsdom opens a <details> only on a click, which a browser sends for Enter.
  if (control.tagName === 'SUMMARY' && !(control.parentElement as HTMLDetailsElement).open) await user.click(control);

  await waitFor(() => expect(due()).toBeDefined());
  expect(due()!.closest('tr, li, div')).toHaveTextContent('2027-01-05');
  expect(within(effect).getAllByText('Põhja Kohvik OÜ').length).toBeGreaterThan(0);
  expect(within(effect).getAllByText('Unit price').length).toBeGreaterThan(0);
});

it('a refusal of the simulation is not taken for an effect', async () => {
  const server = new ApprovalCardServer();
  server.refused = refusal(422, 'period.closed', { from: '2026-12-01', to: '2026-12-31', date: '2026-12-22' });
  open(server);
  expect(await screen.findByText(T[27])).toBeInTheDocument();
  expect(pageText()).not.toContain('Worked out at');
});
