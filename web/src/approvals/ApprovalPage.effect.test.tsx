import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { ContractSchema } from '../contracts/types';
import { APPROVED, button, changedRows, COMPANY, H, noButton, open, pageText, part, ready, T } from '../test/approvalCardPage';
import { ANNE, ApprovalCardServer, DEMO_ID, effectStep, INVOICE_COMMAND, invoiceStep, LABELS, MARI, PEETER, R1, r1, stored, type StoredCommand } from '../test/approvalCardServer';
import type { EffectStep } from './compareEffects';

/*
 * Spec docs/specs/approval-review-card.md, errata RVA36, RVA42 to RVA46 and RVA48 (#116), written with the implementation: what the
 * card says of a journal entry besides its accounts and amounts, of a command that nobody described, when a changed effect can
 * be approved and when it has not changed, and what somebody who sees no effect is told when the request cannot be read.
 */

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => holder.session };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

type Entry = EffectStep['journalEntries'][number];

/** The invoice's step with this in its entry, and this in the entry's first line. */
function posted(line: Partial<Entry['lines'][number]> = {}, entry: Partial<Entry> = {}): EffectStep {
  const step = invoiceStep();
  const made = step.journalEntries[0]!;
  return { ...step, journalEntries: [{ ...made, ...entry, lines: [{ ...made.lines[0]!, ...line }, ...made.lines.slice(1)] }] };
}

/** A request whose effect these steps are. */
function doing(steps: EffectStep[], asked: StoredCommand[] = r1().steps): ApprovalCardServer {
  const server = new ApprovalCardServer(r1({ steps: asked }));
  server.effect = () => steps;
  return server;
}

/** What stands beside the accounts of the entry's lines. */
const texts = () => [...screen.getByRole('table', { name: /^(Journal entry|Kanne)/ }).querySelectorAll('tbody tr')].map((row) => row.querySelectorAll('td')[1]!.textContent!.replaceAll(/\s/g, ' '));

describe('RVA42: what a journal line has besides its account, text and amount', () => {
  const line = { description: 'SI-1 receivable', dimensions: { global1: 'SALES', global2: null, global3: 'TLN', dimensionSetId: 7 }, taxDate: '2026-12-21', sourceAmount: 136.4, sourceCurrency: 'USD', ledger: 'IFRS' };

  it('stands under the text of the line, and nothing is said of what is empty', async () => {
    open(doing([posted(line)]));
    await ready();
    expect(texts()).toEqual([
      'SI-1 receivableGlobal dimension 1: SALES · Global dimension 3: TLN · Dimension set: 7 · Tax date: 2026-12-21 · Amount in the transaction currency: 136.40 USD · Ledger: IFRS',
      'Monthly fee',
      '',
    ]);
    expect(within(part(H.effect)).queryByText('Closing entry')).toBeNull();
  });

  it('is said in Estonian', async () => {
    open(doing([posted(line)]), { locale: 'et' });
    await waitFor(() => expect(button('Kinnita')).toBeEnabled());
    expect(texts()[0]).toBe(
      'SI-1 receivableGlobaalne dimensioon 1: SALES · Globaalne dimensioon 3: TLN · Dimensioonide kombinatsioon: 7 · Maksukuupäev: 21.12.2026 · Summa tehingu valuutas: 136,40 USD · Pearaamat: IFRS',
    );
  });

  it('is every member that the contract has', async () => {
    const contracts = JSON.parse(readFileSync(resolve(__dirname, '../../../contracts/openapi.json'), 'utf-8')) as { components: { schemas: { CommandResult: ContractSchema } } };
    const entry = contracts.components.schemas.CommandResult.properties!.steps!.items!.properties!.journalEntries!.items!;
    // A value of its own for each member, and what the card then says.
    const told: Record<string, string> = { amount: '1,234.50', taxDate: '2026-12-21', sourceAmount: '1,357.25', global1: 'G-1', global2: 'G-2', global3: 'G-3', global4: 'G-4', dimensionSetId: '42' };
    const values: Record<string, unknown> = { amount: 1234.5, taxDate: '2026-12-21', sourceAmount: 1357.25, dimensionSetId: 42 };
    const valueOf = (name: string, schema: ContractSchema): unknown =>
      schema.properties ? Object.fromEntries(Object.entries(schema.properties).map(([inner, of]) => [inner, valueOf(inner, of)])) : (values[name] ?? told[name] ?? `the ${name}`);
    const names = (schema: ContractSchema): string[] => Object.entries(schema.properties!).flatMap(([name, of]) => (of.properties ? names(of) : [name]));

    open(doing([posted(valueOf('', entry.properties!.lines!.items!) as Entry['lines'][number], { closing: true })]));
    await ready();
    const row = screen.getByRole('table', { name: /^Journal entry/ }).querySelector('tbody tr')!;
    for (const name of names(entry.properties!.lines!.items!)) expect(row, name).toHaveTextContent(told[name] ?? `the ${name}`);
    expect(names(entry.properties!.lines!.items!)).toHaveLength(13);
  });

  it.each([
    ['en', 'Closing entry'],
    ['et', 'Sulgemiskanne'],
  ] as const)('an entry that closes a year is marked (%s)', async (locale, mark) => {
    open(doing([posted({}, { closing: true })]), { locale });
    expect(await screen.findByText(mark)).toBeInTheDocument();
    expect(screen.getByRole('table', { name: /^(Journal entry|Kanne)/ })).toHaveAccessibleName(expect.stringContaining(mark));
  });

  it('is in the table of what changed', async () => {
    const server = doing([posted({ dimensions: { global1: 'SALES' } }, { closing: false })]);
    const { user } = open(server);
    const approve = await ready();
    server.effect = () => {
      const step = posted({ dimensions: { global1: 'STORE' } }, { closing: true });
      step.journalEntries[0]!.lines.push({ account: '3001', accountName: 'Other sales', amount: 0.5, dimensions: { global2: 'TLN' }, ledger: 'IFRS' });
      return [step];
    };
    await user.click(approve);
    await screen.findByText(T[26]);
    expect(changedRows().map((row) => row.map((cell) => cell.replaceAll(/\s/g, ' ')))).toEqual([
      ['Line 1 · Dimensions · Global dimension 1', 'SALES', 'STORE'],
      ['Line 4', '(empty)', '3001 Other sales, Debit 0.50 EUR, Global dimension 2: TLN, Ledger: IFRS'],
      ['Closing entry', 'No', 'Yes'],
    ]);
  });
});

describe('RV43 with the open item of the invoice (RVA45), and with a number that no key can hold as it is (RVA46)', () => {
  /** What posting an invoice does, with the item it opens: its payment reference is made from its number. */
  const invoiced = (no: string, paymentReference: string, dueDate = '2027-01-05'): EffectStep => {
    const step = invoiceStep(no, { dueDate });
    const key = `${DEMO_ID}:${encodeURIComponent(no)}`;
    const item = { stream: `payments.open-item/${key}`, type: 'payments.item-opened', data: { documentNo: no, kind: 'sales-invoice', amount: 124, currency: 'EUR', paymentReference } };
    return { ...step, events: [{ ...step.events[0]!, stream: `sales.invoice/${key}` }, item] };
  };
  /** Opens the card with the first effect; then the second is what would happen, and *Approve* is pressed. */
  const pressed = async (shown: EffectStep, now: EffectStep) => {
    const server = doing([shown]);
    const { user } = open(server);
    const approve = await ready();
    server.effect = () => [now];
    await user.click(approve);
    return server;
  };

  it.each([
    ['en', 'Document numbers and their payment references may differ: they are given when you approve.'],
    ['et', 'Dokumendinumbrid ja nende viitenumbrid võivad erineda: need antakse kinnitamisel.'],
  ] as const)('the card says that both may be other ones (T60, %s)', async (locale, told) => {
    open(doing([invoiced('SI-1', '13')]), { locale });
    expect(await screen.findByText(told)).toBeInTheDocument();
    expect(pageText()).not.toContain(T[12]);
  });

  it.each([
    [invoiced('SI-1', '13'), invoiced('SI-2', '26')],
    [invoiced('2026/7', '202674'), invoiced('2026/8', '202687')],
  ])('one press approves when another invoice took the number', async (shown, now) => {
    const server = await pressed(shown, now);
    expect(await screen.findByText(APPROVED, { exact: false })).toBeInTheDocument();
    expect(server.commits).toEqual([R1]);
    expect(server.approvals()).toHaveLength(1);
  });

  it.each([
    ['what else changed is told, and the reference is not', invoiced('SI-2', '26', '2027-01-21'), [['Due date', '2027-01-05', '2027-01-21']]],
    ['another reference for the same number is told', invoiced('SI-1', 'RF82SI1'), [['Payment reference', '13', 'RF82SI1']]],
  ])('%s', async (_, now, rows) => {
    const server = await pressed(invoiced('SI-1', '13'), now);
    await screen.findByText(T[26]);
    expect(changedRows()).toEqual(rows);
    expect(server.approvals()).toEqual([]);
  });

  it('a document that is not there yet has its number as it is written, and is no link', async () => {
    const step = invoiced('2026/7', '202674');
    open(doing([{ ...step, records: [{ record: `acme.text/${DEMO_ID}:sales-invoice:2026%2F7`, version: 1, data: {} }] }]));
    await ready();
    expect(part(H.effect)).toHaveTextContent('Sales invoice posted Sales invoice 2026/7');
    expect(part(H.effect)).toHaveTextContent('Open item opened Open item 2026/7');
    expect(part(H.effect)).toHaveTextContent('acme.text sales-invoice:2026/7');
    expect(within(part(H.effect)).queryAllByRole('link')).toEqual([]);
  });

  it('RVA48: every other key is shown as it is written, for its kind may escape nothing', async () => {
    const saved = (record: string) => ({ record, version: 1, data: {} });
    const step = invoiced('2026/7', '202674');
    const now = invoiced('2026/8', '202687');
    const server = doing([{ ...step, records: [saved('acme.address/tenant:a%2Fb@example.com'), saved(`inventory.item/${DEMO_ID}:A%2F1`), saved(`acme.text/${DEMO_ID}:x2026%2F7`)] }]);
    const { user } = open(server);
    const approve = await ready();
    for (const written of ['tenant:a%2Fb@example.com', 'A%2F1', 'x2026%2F7']) expect(part(H.effect)).toHaveTextContent(written);

    // So it is in the table of what changed.
    server.effect = () => [{ ...now, records: [saved('acme.address/tenant:c%2Fd@example.com'), saved(`inventory.item/${DEMO_ID}:A%2F2`)] }];
    await user.click(approve);
    await screen.findByText(T[26]);
    const told = JSON.stringify(changedRows());
    for (const written of ['tenant:a%2Fb@example.com', 'tenant:c%2Fd@example.com', 'A%2F1', 'A%2F2', 'x2026%2F7']) expect(told).toContain(written);
  });
});

describe('RVA43: an effect that has just changed', () => {
  afterEach(() => vi.useRealTimers());
  /** Lets the time pass, and everything answer that waits for no more than that. */
  const pass = (ms: number) =>
    act(async () => {
      await vi.advanceTimersByTimeAsync(ms);
      for (let turn = 0; turn < 20; turn++) await vi.advanceTimersByTimeAsync(0);
    });

  it('cannot be approved for a moment, so that a second press is not taken for a decision on it', async () => {
    const server = doing([invoiceStep()]);
    open(server);
    const approve = await ready();
    server.effect = () => [invoiceStep('SI-1', { dueDate: '2027-01-21' })];
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    fireEvent.click(approve);
    await pass(0);
    expect(pageText()).toContain(T[26]);

    for (const ms of [0, 900]) {
      await pass(ms);
      expect(approve).toBeDisabled();
      fireEvent.click(approve);
    }
    await pass(0);
    expect(server.simulations()).toHaveLength(2);

    await pass(100);
    expect(approve).toBeEnabled();
    fireEvent.click(approve);
    await pass(0);
    expect(server.simulations()).toHaveLength(3);
    expect(server.approvals()).toHaveLength(1);
  });
});

describe('a command that is not described', () => {
  it.each([
    ['a text', 'just a text', 'just a text'],
    ['a list', ['one', 'two'], 'onetwo'],
  ])('is shown as it is stored when it is %s', async (_, input, shown) => {
    open(doing([invoiceStep()], [{ ...stored('acme.pack', { en: 'Pack', et: 'Paki' }, {}, INVOICE_COMMAND), input: input as never }]));
    await ready();
    expect(part(H.asked)).toHaveTextContent(`Pack${shown}`);
  });
});

it('RVA36: commands of one name whose content is not shown are each asked for once, in their order', async () => {
  const hidden = (): StoredCommand => ({ ...stored('person.invite', { en: 'Invite person', et: 'Kutsu inimene' }, {}), commandId: undefined, input: null, withheld: true });
  const customer = stored('customer.create', LABELS.createCustomer, { name: 'Kask OÜ' }, 'cccccccc-0000-4000-8000-000000000002');
  const step = (command: string, commandId?: string) => effectStep({ command, ...(commandId ? { commandId } : {}) });
  open(
    doing(
      // Another one was added before the second that was asked for, and one after it.
      [step('person.invite'), step('person.invite'), step('customer.create', customer.commandId), step('person.invite'), step('person.invite')],
      [hidden(), customer, hidden()],
    ),
  );
  await ready();
  const marks = within(part(H.effect))
    .getAllByRole('heading', { level: 3 })
    .map((heading) => heading.textContent!.includes(T[11]));
  expect(marks).toEqual([false, true, false, false, true]);
});

it('the record of the company itself has its name', async () => {
  open(doing([effectStep({ command: 'company.set-logo', commandId: INVOICE_COMMAND, records: [{ record: `documents.company-logo/${COMPANY.id}`, version: 2, data: { width: 200 } }] })]));
  await ready();
  expect(part(H.effect)).toHaveTextContent(`documents.company-logo ${COMPANY.name}`);
  expect(part(H.effect)).not.toHaveTextContent(COMPANY.id);
});

it.each([
  ['on their own request', MARI, [], 'Withdraw'],
  ['who may only reject', PEETER, ['approval.approve'], 'Reject'],
] as const)('RVA44: somebody %s is refused, as another person has answered: told so also when the request cannot be read at once', async (_, caller, notPermitted, press) => {
  const server = new ApprovalCardServer();
  server.caller = caller;
  const { user } = open(server, { notPermitted });
  await user.click(await screen.findByRole('button', { name: press }));
  await user.click(screen.getByRole('radio', { name: 'It was already done' }));
  server.approveAs(ANNE);
  server.readsFail = true;
  await user.click(button(`${press} request`));

  await waitFor(() => expect(document.activeElement).toHaveTextContent(T[34]));
  for (const name of [press, `${press} request`]) expect(button(name)).toBeDisabled();

  server.readsFail = false;
  await user.click(button('Try again'));
  await waitFor(() => expect(pageText()).toContain(T[28]));
  expect(pageText()).not.toContain(T[34]);
  noButton(press);
  expect(server.rejections()).toHaveLength(1);
});
