import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, JournalLine, Locale } from '../contracts/types';
import { trimDecimal } from '../format/decimal';
import { describedByText, fakeClient, refused, result, simulated } from '../test/fixtures';
import { generalJournalView } from '../test/generalJournalFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';

// Spec docs/specs/general-journal-ui.md §3, GJU32-GJU41 (#363): the designed general journal form on the REAL
// journal.post contract (contracts/ui-metadata.json, generated from the C# record). The command has one signed amount per
// line (debit positive, month-end decision 2); the view's hint `debitCredit` on `lines[].amount` shows it as Debit and
// Credit, sends debit − credit, refuses a row with both, and keeps Post disabled until the running difference is 0.00.
// The server stays the judge of balance, accounts and periods (month-end G5-G9).

type Client = ReturnType<typeof fakeClient>;

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function journalPost(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'journal.post');
  if (!c) throw new Error('the real metadata has no command journal.post');
  return c;
}

const accounts: LookupOption[] = [
  { id: '1020', label: '1020', detail: 'Arvelduskontod' },
  { id: '2000', label: '2000', detail: 'Lühiajalised laenud' },
  { id: '4100', label: '4100', detail: 'Muud tegevuskulud' },
];

function journalClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) =>
    entity === 'posting-account' ? accounts.filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())) : [],
  );
  client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'GJ', number: 'GJ-1', preview: false }] }));
  return client;
}

const blankLine = { account: '', amount: '', description: '' };

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { client?: Client } = {}, locale: Locale = 'en') {
  const client = props.client ?? journalClient();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1440}
      currency="EUR"
      simulateDelay={0}
      command={journalPost()}
      view={generalJournalView}
      initialValues={{ postingDate: '2026-11-30', description: 'November rent accrual', lines: [{ ...blankLine }, { ...blankLine }] }}
      {...props}
      client={client}
    />,
    locale,
  );
  return { client, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));
const cell = (name: string) => screen.getByLabelText(new RegExp(`^${name}`));
const account = (line: number, locale: Locale = 'en') =>
  screen.getByRole('combobox', { name: new RegExp(`^${locale === 'en' ? 'Account' : 'Konto'}, ${locale === 'en' ? 'Line' : 'Rida'} ${line}`) });
const difference = (name = 'Difference') => screen.getByRole('status', { name });
const post = (name = 'Post general journal') => screen.getByRole('button', { name });

/**
 * journal.post needs a reason (#368, provenance-and-activity-log section 3; added when #363 and #368 were integrated): the
 * form asks for it last and sends nothing without one, so every post below gives one first.
 */
async function giveReason(user: User, locale: Locale = 'en') {
  await user.type(screen.getByRole('textbox', { name: new RegExp(`^${locale === 'en' ? 'Reason' : 'Põhjus'}`) }), 'Month-end accrual');
}

async function typeIn(user: User, element: HTMLElement, text: string) {
  await user.clear(element);
  await user.type(element, text);
  await user.tab();
}

/** Lines as sent: account, amount by value (500.00 and 500 are the same), description when given. */
function sentLines(payload: Record<string, unknown>) {
  const lines = payload['lines'];
  expect(Array.isArray(lines), `lines must be sent as an array, got ${JSON.stringify(lines)}`).toBe(true);
  return (lines as Record<string, unknown>[]).map((l) => ({
    account: l['account'],
    amount: l['amount'] === null || l['amount'] === undefined ? l['amount'] : trimDecimal(String(l['amount'])),
    ...(l['description'] ? { description: l['description'] } : {}),
  }));
}

describe('GJU32: the lines grid has Debit and Credit instead of Amount', () => {
  it('shows Account, Debit, Credit and Description per line and no Amount cell', async () => {
    renderForm();

    expect(cell('Debit, Line 1')).toBeInTheDocument();
    expect(cell('Credit, Line 1')).toBeInTheDocument();
    expect(cell('Debit, Line 2')).toBeInTheDocument();
    expect(account(1)).toBeInTheDocument();
    expect(screen.queryByLabelText(/^Amount, Line 1/), 'the signed amount is never typed directly').not.toBeInTheDocument();

    const table = cell('Debit, Line 1').closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    expect(headers.some((h) => h.startsWith('Debit'))).toBe(true);
    expect(headers.some((h) => h.startsWith('Credit'))).toBe(true);
    expect(headers.some((h) => h.startsWith('Amount')), `headers: ${headers.join(' | ')}`).toBe(false);
  });

  it('GJU37: prefilled signed amounts show in Debit when positive and in Credit when negative', async () => {
    renderForm({
      initialValues: { postingDate: '2026-11-30', description: 'Prefilled', lines: [{ account: '4100', amount: '500.00' }, { account: '2000', amount: '-500.00' }] },
    });

    expect(trimDecimal((cell('Debit, Line 1') as HTMLInputElement).value)).toBe('500');
    expect((cell('Credit, Line 1') as HTMLInputElement).value).toBe('');
    expect((cell('Debit, Line 2') as HTMLInputElement).value).toBe('');
    expect(trimDecimal((cell('Credit, Line 2') as HTMLInputElement).value)).toBe('500');
  });
});

describe('GJU33: a balanced journal is simulated and posted as signed amounts', () => {
  it('debit 500.00 on 4100 (picked by name) and credit 500.00 on 2000 (typed number) post 500.00 and −500.00; the simulation sent the same', async () => {
    // [SCENARIO] GJU33, month-end G1 from the web.
    const { user, client } = renderForm();

    await user.type(account(1), 'tegevus');
    await user.click(await screen.findByRole('option', { name: /4100/ }));
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await typeIn(user, screen.getAllByLabelText(/^Description, Line 1/)[0]!, 'Office rent');
    await user.type(account(2), '2000');
    await user.tab();
    await typeIn(user, cell('Credit, Line 2'), '500.00');
    await settle();

    expect(client.lookup).toHaveBeenCalledWith('posting-account', expect.stringMatching(/^teg/), 'co-1');
    await waitFor(() => expect(post()).toBeEnabled());
    await giveReason(user);
    await user.click(post());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('journal.post');
    const lines = sentLines(payload as Record<string, unknown>);
    expect(lines).toEqual([
      { account: '4100', amount: '500', description: 'Office rent' },
      { account: '2000', amount: '-500' },
    ]);
    expect(client.simulate, 'the live simulation ran before Post').toHaveBeenCalled();
    const simulatedPayload = client.simulate.mock.calls.at(-1)![1] as Record<string, unknown>;
    expect(sentLines(simulatedPayload), 'simulate and commit run the same payload').toEqual(lines);
  });
});

describe('GJU34, GJU35: the running difference under the grid', () => {
  it('debit 500.00 and credit 499.99: Difference 0.01, Post disabled, Ctrl+Enter posts nothing; credit 500.00 makes it 0.00 and enables Post', async () => {
    // [SCENARIO] GJU34
    const { user, client } = renderForm();
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await typeIn(user, cell('Credit, Line 2'), '499.99');

    await waitFor(() => expect(difference()).toHaveTextContent('0.01'));
    expect(post()).toBeDisabled();
    await giveReason(user);
    await user.click(post());
    cell('Credit, Line 2').focus();
    await user.keyboard('{Control>}{Enter}{/Control}');
    await settle();
    expect(client.execute, 'an unbalanced journal is never sent from the form').not.toHaveBeenCalled();

    await typeIn(user, cell('Credit, Line 2'), '500.00');
    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    expect(difference()).not.toHaveTextContent('0.01');
    expect(post()).toBeEnabled();
  });

  it('shows Total debit and Total credit beside the difference', async () => {
    const { user } = renderForm();
    await typeIn(user, cell('Debit, Line 1'), '120.50');
    await typeIn(user, cell('Credit, Line 2'), '20.50');

    await waitFor(() => expect(difference()).toHaveTextContent('100.00'));
    expect(screen.getByRole('status', { name: 'Total debit' })).toHaveTextContent('120.50');
    expect(screen.getByRole('status', { name: 'Total credit' })).toHaveTextContent('20.50');
  });

  it('GJU35: 0.10 + 0.20 debit against 0.30 credit is exactly 0.00 and Post is enabled (decimal, not binary floating point)', async () => {
    // [SCENARIO] GJU35: 0.1 + 0.2 − 0.3 in binary floating point is 5.55e-17, not zero.
    const { user } = renderForm({ initialValues: { postingDate: '2026-11-30', description: 'Cents', lines: [{ ...blankLine }, { ...blankLine }, { ...blankLine }] } });
    await typeIn(user, cell('Debit, Line 1'), '0.10');
    await typeIn(user, cell('Debit, Line 2'), '0.20');
    await typeIn(user, cell('Credit, Line 3'), '0.30');

    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    expect(difference().textContent).not.toMatch(/e-|0\.0000/);
    expect(post()).toBeEnabled();
  });
});

describe('GJU36: a row with both a debit and a credit', () => {
  it('is invalid on that row, keeps Post disabled, and its amount is never sent', async () => {
    // [SCENARIO] GJU36
    const { user, client } = renderForm();
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await settle();
    const callsBefore = client.simulate.mock.calls.length;

    await typeIn(user, cell('Credit, Line 1'), '200.00');
    await settle();

    const message = 'Enter a debit or a credit, not both.';
    const marked = [cell('Debit, Line 1'), cell('Credit, Line 1')].filter(
      (c) => c.getAttribute('aria-invalid') === 'true' && describedByText(c).includes(message),
    );
    expect(marked.length, 'the Debit or the Credit cell of line 1 carries the message').toBeGreaterThan(0);
    expect(post()).toBeDisabled();
    await giveReason(user);
    await user.keyboard('{Control>}{Enter}{/Control}');
    await settle();
    expect(client.execute).not.toHaveBeenCalled();
    for (const [, payload] of client.simulate.mock.calls.slice(callsBefore)) {
      const amounts = sentLines(payload as Record<string, unknown>).filter((l) => l.account === '4100').map((l) => l.amount);
      expect(amounts, 'no guess is simulated for a row with both').toEqual([]);
    }
  });

  it('Estonian: "Sisesta kas deebet või kreedit, mitte mõlemad."', async () => {
    const { user } = renderForm({}, 'et');
    await typeIn(user, cell('Deebet, Rida 1'), '500,00');
    await typeIn(user, cell('Kreedit, Rida 1'), '200,00');

    const message = 'Sisesta kas deebet või kreedit, mitte mõlemad.';
    await waitFor(() => expect([cell('Deebet, Rida 1'), cell('Kreedit, Rida 1')].some((c) => describedByText(c).includes(message))).toBe(true));
  });
});

describe('GJU37: amount = debit − credit, negative numbers included', () => {
  it('Debit −100.00 is sent as −100.00 and Credit −100.00 as +100.00', async () => {
    // [SCENARIO] GJU37: BC accepts a negative number in either column.
    const { user, client } = renderForm();
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '-100.00');
    await user.type(account(2), '2000');
    await user.tab();
    await typeIn(user, cell('Credit, Line 2'), '-100.00');

    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    await giveReason(user);
    await user.click(post());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(sentLines(client.execute.mock.calls[0]![1] as Record<string, unknown>).map((l) => [l.account, l.amount])).toEqual([
      ['4100', '-100'],
      ['2000', '100'],
    ]);
  });
});

describe('GJU38: Estonian', () => {
  it('500,00 in Deebet and Kreedit is sent as 500.00 and −500.00; Vahe shows 0,00; the button is Kirjenda pearaamatu kanne', async () => {
    // [SCENARIO] GJU38
    const { user, client } = renderForm({}, 'et');
    await user.type(account(1, 'et'), '4100');
    await user.tab();
    await typeIn(user, cell('Deebet, Rida 1'), '500,00');
    await user.type(account(2, 'et'), '2000');
    await user.tab();
    await typeIn(user, cell('Kreedit, Rida 2'), '500,00');

    await waitFor(() => expect(difference('Vahe')).toHaveTextContent('0,00'));
    expect(screen.getByRole('status', { name: 'Deebet kokku' })).toHaveTextContent('500,00');
    expect(screen.getByRole('status', { name: 'Kreedit kokku' })).toHaveTextContent('500,00');
    await giveReason(user, 'et');
    await user.click(post('Kirjenda pearaamatu kanne'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(sentLines(client.execute.mock.calls[0]![1] as Record<string, unknown>).map((l) => l.amount)).toEqual(['500', '-500']);
  });
});

describe('GJU39: the server\'s line errors land on the right cells', () => {
  it('an amount error on the filled Debit cell of line 1, an account error on Account of line 2', async () => {
    // [SCENARIO] GJU39: there is no Amount cell, so lines[0].amount must not get lost.
    const client = journalClient();
    client.execute.mockResolvedValue(
      refused(
        { code: 'journal.amount-invalid', message: 'The amount must not be zero and has at most 2 decimals.', field: 'lines[0].amount', rule: 'amount' },
        { code: 'journal.control-account', message: 'Account 1200 is a control account.', field: 'lines[1].account', rule: 'control-account' },
      ),
    );
    const { user } = renderForm({ client });
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await user.type(account(2), '2000');
    await user.tab();
    await typeIn(user, cell('Credit, Line 2'), '500.00');
    await waitFor(() => expect(post()).toBeEnabled());
    await giveReason(user);
    await user.click(post());

    await waitFor(() => expect(cell('Debit, Line 1')).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(cell('Debit, Line 1')).trim()).not.toBe('');
    expect(describedByText(cell('Debit, Line 1'))).not.toContain('Required.');
    expect(cell('Credit, Line 1'), 'the error belongs to the filled cell').not.toHaveAttribute('aria-invalid', 'true');
    await waitFor(() => expect(account(2)).toHaveAttribute('aria-invalid', 'true'));
  });

  it('a line with an account but neither a debit nor a credit is marked Required. on Debit when posted', async () => {
    // [SCENARIO] GJU41 second half, form-usability F30. A real server refuses lines without amounts, so the form stays;
    // the refusal is on another field, so the "Required." on Debit is the form's own mark (as the F30 tests do).
    const client = journalClient();
    client.execute.mockResolvedValue(
      refused({ code: 'journal.unbalanced', message: 'The lines do not balance.', field: 'lines', rule: 'balanced' }),
    );
    const { user } = renderForm({ client });
    await user.type(account(1), '4100');
    await user.tab();
    await user.type(account(2), '2000');
    await user.tab();
    await giveReason(user);
    await user.click(post());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(cell('Debit, Line 1')).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(cell('Debit, Line 1'))).toContain('Required.');
  });
});

describe('GJU40: the simulation shows the entry before anything is posted', () => {
  it('shows the simulated lines with account names and the GJ-1 preview number', async () => {
    // [SCENARIO] GJU40, month-end G2.
    const client = journalClient();
    const lines: JournalLine[] = [
      { account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', currency: 'EUR' },
      { account: '2000', accountName: 'Lühiajalised laenud', description: 'November rent accrual', debit: '0.00', credit: '500.00', currency: 'EUR' },
    ];
    client.simulate.mockResolvedValue(simulated(lines, [{ series: 'GJ', number: 'GJ-1', preview: true }]));
    renderForm({
      client,
      simulateOnOpen: true,
      initialValues: { postingDate: '2026-11-30', description: 'November rent accrual', lines: [{ account: '4100', amount: '500.00', description: 'Office rent' }, { account: '2000', amount: '-500.00' }] },
    });

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    const preview = screen.getByRole('complementary', { name: /Simulation/ });
    await waitFor(() => expect(within(preview).getByText('Muud tegevuskulud')).toBeInTheDocument());
    expect(within(preview).getByText('Lühiajalised laenud')).toBeInTheDocument();
    expect(within(preview).getByText(/GJ-1/)).toBeInTheDocument();
    expect(sentLines(client.simulate.mock.calls.at(-1)![1] as Record<string, unknown>).map((l) => l.amount)).toEqual(['500', '-500']);
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('GJU41: a blank line changes nothing', () => {
  it('two balanced lines and a blank third: Difference 0.00 and only two lines are posted', async () => {
    // [SCENARIO] GJU41, form-usability decision 9.
    const { user, client } = renderForm({ initialValues: { postingDate: '2026-11-30', description: 'Rent', lines: [{ ...blankLine }, { ...blankLine }, { ...blankLine }] } });
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '75.00');
    await user.type(account(2), '1020');
    await user.tab();
    await typeIn(user, cell('Credit, Line 2'), '75.00');

    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    await giveReason(user);
    await user.click(post());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(sentLines(client.execute.mock.calls[0]![1] as Record<string, unknown>).map((l) => [l.account, l.amount])).toEqual([
      ['4100', '75'],
      ['1020', '-75'],
    ]);
  });
});
