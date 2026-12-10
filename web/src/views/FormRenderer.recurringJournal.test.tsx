import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { trimDecimal } from '../format/decimal';
import { describedByText, fakeClient, refused, result } from '../test/fixtures';
import { recurringJournalView } from '../test/recurringJournalFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';

// Spec docs/specs/recurring-journal-ui.md §4.1, RJ41-RJ46 (#366): the New recurring journal form on the REAL
// journal.create-recurring contract (contracts/ui-metadata.json, generated from the C# record), with the general
// journal's Debit/Credit grid (`debitCredit` on `lines[].amount`, general-journal-ui §3). The command keeps one signed
// amount per line; the server stays the judge of codes, balance and accounts (month-end G20, G21).

type Client = ReturnType<typeof fakeClient>;
type User = ReturnType<typeof renderIn>['user'];

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function createRecurring(): CommandMeta {
  const c = catalog.commands.find((x) => x.name === 'journal.create-recurring');
  if (!c) throw new Error('the real metadata has no command journal.create-recurring');
  return c;
}

const accounts: LookupOption[] = [
  { id: '1020', label: '1020', detail: 'Arvelduskontod' },
  { id: '2000', label: '2000', detail: 'Lühiajalised laenud' },
  { id: '4100', label: '4100', detail: 'Muud tegevuskulud' },
];

function templateClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) =>
    entity === 'posting-account' ? accounts.filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())) : [],
  );
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  return client;
}

const blankLine = { account: '', amount: '', description: '' };

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { client?: Client } = {}, locale: Locale = 'en') {
  const client = props.client ?? templateClient();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1440}
      currency="EUR"
      simulateDelay={0}
      command={createRecurring()}
      view={recurringJournalView}
      initialValues={{ lines: [{ ...blankLine }, { ...blankLine }] }}
      {...props}
      client={client}
    />,
    locale,
  );
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));
const cell = (name: string) => screen.getByLabelText(new RegExp(`^${name}`));
const account = (line: number, locale: Locale = 'en') =>
  screen.getByRole('combobox', { name: new RegExp(`^${locale === 'en' ? 'Account' : 'Konto'}, ${locale === 'en' ? 'Line' : 'Rida'} ${line}`) });
const difference = (name = 'Difference') => screen.getByRole('status', { name });
const create = (name = 'Create recurring journal') => screen.getByRole('button', { name });

async function typeIn(user: User, element: HTMLElement, text: string) {
  await user.clear(element);
  await user.type(element, text);
  await user.tab();
}

async function header(user: User, code = 'RENT', description = 'Office rent', locale: Locale = 'en') {
  await typeIn(user, screen.getByRole('textbox', { name: new RegExp(`^${locale === 'en' ? 'Code' : 'Kood'}`) }), code);
  await typeIn(user, headerDescription(locale), description);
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

/** The header Description (not a line's "Description, Line n" cell). */
function headerDescription(locale: Locale = 'en') {
  return locale === 'en'
    ? screen.getByRole('textbox', { name: /^Description(?!, Line)/ })
    : screen.getByRole('textbox', { name: /^Kirjeldus(?!, Rida)/ });
}

describe('RJ41: the New recurring journal form', () => {
  it('has Code, Description and Reverse next day, and a grid with Account, Debit, Credit and Description per line', () => {
    renderForm();

    expect(screen.getByRole('textbox', { name: /^Code/ })).toBeInTheDocument();
    expect(headerDescription()).toBeInTheDocument();
    expect(screen.getByLabelText(/^Reverse next day/)).toBeInTheDocument();
    expect(cell('Debit, Line 1')).toBeInTheDocument();
    expect(cell('Credit, Line 1')).toBeInTheDocument();
    expect(account(2)).toBeInTheDocument();
    expect(screen.queryByLabelText(/^Amount, Line 1/), 'the signed amount is never typed directly').not.toBeInTheDocument();

    const table = cell('Debit, Line 1').closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    for (const h of ['Account', 'Debit', 'Credit', 'Description']) expect(headers.some((x) => x.startsWith(h)), `${h} in ${headers.join(' | ')}`).toBe(true);
    expect(headers.some((x) => x.startsWith('Amount'))).toBe(false);
  });

  it('asks for no posting date and no reason (journal.create-recurring is not [RequiresReason])', () => {
    renderForm();

    expect(screen.queryByLabelText(/^Posting date/)).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/^Reverse on/)).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /^Reason/ })).not.toBeInTheDocument();
  });
});

describe('RJ42: a balanced template is created as signed amounts', () => {
  it('RENT, 4100 debit 500.00 and 1020 credit 500.00 create once with 500.00 and −500.00; the simulation sent the same', async () => {
    // [SCENARIO] RJ42, month-end G20 from the web.
    const { user, client } = renderForm();
    await header(user);
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await user.type(account(2), '1020');
    await user.tab();
    await typeIn(user, cell('Credit, Line 2'), '500.00');
    await settle();

    await waitFor(() => expect(create()).toBeEnabled());
    await user.click(create());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('journal.create-recurring');
    const sent = payload as Record<string, unknown>;
    expect(sent['code']).toBe('RENT');
    expect(sent['description']).toBe('Office rent');
    // An untouched yes/no is sent as false or left out (the contract's default false), never "" or null: the contract's
    // reverseNextDay is a non-nullable bool.
    expect([false, undefined], `reverseNextDay was ${JSON.stringify(sent['reverseNextDay'])}`).toContain(sent['reverseNextDay']);
    expect(sent).not.toHaveProperty('provenance');
    expect(sentLines(sent)).toEqual([
      { account: '4100', amount: '500' },
      { account: '1020', amount: '-500' },
    ]);
    expect(client.simulate, 'the live simulation ran before Create').toHaveBeenCalled();
    const [simulatedName, simulatedPayload] = client.simulate.mock.calls.at(-1)!;
    expect(simulatedName).toBe('journal.create-recurring');
    expect(sentLines(simulatedPayload as Record<string, unknown>), 'simulate and commit run the same payload').toEqual(sentLines(sent));
  });

  it('Reverse next day prefilled yes is sent as true', async () => {
    const { user, client } = renderForm({
      initialValues: { code: 'INS', description: 'Insurance', reverseNextDay: 'true', lines: [{ account: '4100', amount: '80.00' }, { account: '2000', amount: '-80.00' }] },
    });
    await waitFor(() => expect(create()).toBeEnabled());
    await user.click(create());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect([true, 'true']).toContain((client.execute.mock.calls[0]![1] as Record<string, unknown>)['reverseNextDay']);
  });
});

describe('RJ43: the running difference keeps Create disabled until the template balances', () => {
  it('debit 500.00 against credit 499.99: Difference 0.01, Create disabled, Ctrl+Enter sends nothing; 500.00 enables it', async () => {
    // [SCENARIO] RJ43 (open question 8): the same guard as the general journal form.
    const { user, client } = renderForm({ initialValues: { code: 'RENT', description: 'Office rent', lines: [{ ...blankLine }, { ...blankLine }] } });
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await typeIn(user, cell('Credit, Line 2'), '499.99');

    await waitFor(() => expect(difference()).toHaveTextContent('0.01'));
    expect(create()).toBeDisabled();
    await user.click(create());
    cell('Credit, Line 2').focus();
    await user.keyboard('{Control>}{Enter}{/Control}');
    await settle();
    expect(client.execute, 'an unbalanced template is never sent from the form').not.toHaveBeenCalled();

    await typeIn(user, cell('Credit, Line 2'), '500.00');
    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    expect(create()).toBeEnabled();
    expect(screen.getByRole('status', { name: 'Total debit' })).toHaveTextContent('500.00');
    expect(screen.getByRole('status', { name: 'Total credit' })).toHaveTextContent('500.00');
  });

  it('0.10 + 0.20 debit against 0.30 credit is exactly 0.00 (decimal, not binary floating point)', async () => {
    const { user } = renderForm({ initialValues: { code: 'CENTS', description: 'Cents', lines: [{ ...blankLine }, { ...blankLine }, { ...blankLine }] } });
    await typeIn(user, cell('Debit, Line 1'), '0.10');
    await typeIn(user, cell('Debit, Line 2'), '0.20');
    await typeIn(user, cell('Credit, Line 3'), '0.30');

    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    expect(difference().textContent).not.toMatch(/e-|0\.0000/);
    expect(create()).toBeEnabled();
  });
});

describe('RJ44: a row with both a debit and a credit', () => {
  it('is invalid on that row, keeps Create disabled and its amount is never simulated', async () => {
    // [SCENARIO] RJ44
    const { user, client } = renderForm({ initialValues: { code: 'RENT', description: 'Office rent', lines: [{ ...blankLine }, { ...blankLine }] } });
    await user.type(account(1), '4100');
    await user.tab();
    await typeIn(user, cell('Debit, Line 1'), '500.00');
    await settle();
    const before = client.simulate.mock.calls.length;

    await typeIn(user, cell('Credit, Line 1'), '200.00');
    await settle();

    const message = 'Enter a debit or a credit, not both.';
    expect([cell('Debit, Line 1'), cell('Credit, Line 1')].some((c) => c.getAttribute('aria-invalid') === 'true' && describedByText(c).includes(message))).toBe(true);
    expect(create()).toBeDisabled();
    for (const [, payload] of client.simulate.mock.calls.slice(before)) {
      const amounts = sentLines(payload as Record<string, unknown>).filter((l) => l.account === '4100').map((l) => l.amount);
      expect(amounts, 'no guess is simulated for a row with both').toEqual([]);
    }
  });
});

describe("RJ45: the server's errors land on their fields", () => {
  it('recurring-exists on Code, control-account on Account of line 1, amount-invalid on the filled Credit cell of line 2', async () => {
    // [SCENARIO] RJ45
    const client = templateClient();
    client.execute.mockResolvedValue(
      refused(
        { code: 'journal.recurring-exists', message: 'A recurring journal with the code RENT already exists.', field: 'code', rule: 'recurring-code-unique' },
        { code: 'journal.control-account', message: 'Account 1200 is a control account.', field: 'lines[0].account', rule: 'control-account' },
        { code: 'journal.amount-invalid', message: 'The amount must not be zero and has at most 2 decimals.', field: 'lines[1].amount', rule: 'amount' },
      ),
    );
    const { user } = renderForm({
      client,
      initialValues: { code: 'RENT', description: 'Office rent', lines: [{ account: '4100', amount: '500.00' }, { account: '1020', amount: '-500.00' }] },
    });
    await waitFor(() => expect(create()).toBeEnabled());
    await user.click(create());

    const code = screen.getByRole('textbox', { name: /^Code/ });
    await waitFor(() => expect(code).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(code)).toContain('already exists');
    await waitFor(() => expect(account(1)).toHaveAttribute('aria-invalid', 'true'));
    await waitFor(() => expect(cell('Credit, Line 2')).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(cell('Credit, Line 2'))).toContain('at most 2 decimals');
    expect(cell('Debit, Line 2'), 'the error belongs to the filled cell').not.toHaveAttribute('aria-invalid', 'true');
  });
});

describe('RJ46: Estonian', () => {
  it('Kood, Deebet, Kreedit, Vahe; 500,00 sent as 500.00 and −500.00; the button is Loo korduv kanne', async () => {
    // [SCENARIO] RJ46
    const { user, client } = renderForm({ initialValues: { code: 'RENT', description: 'Kontori üür', lines: [{ ...blankLine }, { ...blankLine }] } }, 'et');
    expect(screen.getByRole('textbox', { name: /^Kood/ })).toBeInTheDocument();
    expect(screen.getByLabelText(/^Tühista järgmisel päeval/)).toBeInTheDocument();
    await user.type(account(1, 'et'), '4100');
    await user.tab();
    await typeIn(user, cell('Deebet, Rida 1'), '500,00');
    await user.type(account(2, 'et'), '1020');
    await user.tab();
    await typeIn(user, cell('Kreedit, Rida 2'), '500,00');

    await waitFor(() => expect(difference('Vahe')).toHaveTextContent('0,00'));
    await user.click(create('Loo korduv kanne'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(sentLines(client.execute.mock.calls[0]![1] as Record<string, unknown>).map((l) => l.amount)).toEqual(['500', '-500']);
  });
});

describe('RJ54: Post runs on a fresh simulation of exactly what it sends', () => {
  // The live simulation is debounced; with a long delay it has not run for what the form now holds, so the last
  // simulation (none) is stale when the person clicks Create (review of #366, decision in the spec).
  const balanced = { code: 'RENT', description: 'Office rent', lines: [{ account: '4100', amount: '500.00' }, { account: '1020', amount: '-500.00' }] };

  it('a stale form whose fresh simulation is refused shows the error on its field and executes nothing', async () => {
    const client = templateClient();
    client.simulate.mockResolvedValue(
      refused({ code: 'journal.control-account', message: 'Account 4100 is a control account.', field: 'lines[0].account', rule: 'control-account' }),
    );
    const { user } = renderForm({ client, simulateDelay: 60_000, initialValues: balanced });
    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    const before = client.simulate.mock.calls.length;

    await user.click(create());

    await waitFor(() => expect(client.simulate.mock.calls.length, 'Create simulates the payload first').toBeGreaterThan(before));
    const [name, payload] = client.simulate.mock.calls.at(-1)!;
    expect(name).toBe('journal.create-recurring');
    expect(sentLines(payload as Record<string, unknown>)).toEqual([
      { account: '4100', amount: '500' },
      { account: '1020', amount: '-500' },
    ]);
    await settle();
    expect(client.execute, 'a refused fresh simulation is never followed by an execution').not.toHaveBeenCalled();
    await waitFor(() => expect(account(1)).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(account(1))).toContain('control account');
  });

  it('a stale form whose fresh simulation succeeds executes once, exactly the payload it simulated', async () => {
    const client = templateClient();
    const { user } = renderForm({ client, simulateDelay: 60_000, initialValues: balanced });
    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    await typeIn(user, cell('Debit, Line 1'), '550.00');
    await typeIn(user, cell('Credit, Line 2'), '550.00');
    await waitFor(() => expect(difference()).toHaveTextContent('0.00'));
    const before = client.simulate.mock.calls.length;

    await user.click(create());

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const simulatedAfterClick = client.simulate.mock.calls.slice(before);
    expect(simulatedAfterClick.length, 'the stale preview never stands in for the posted payload').toBeGreaterThan(0);
    const [, simulated] = simulatedAfterClick.at(-1)!;
    const [, executed] = client.execute.mock.calls[0]!;
    expect(sentLines(executed as Record<string, unknown>)).toEqual([
      { account: '4100', amount: '550' },
      { account: '1020', amount: '-550' },
    ]);
    expect(sentLines(simulated as Record<string, unknown>)).toEqual(sentLines(executed as Record<string, unknown>));
    expect((simulated as Record<string, unknown>)['code']).toBe((executed as Record<string, unknown>)['code']);
    expect(client.simulate.mock.invocationCallOrder.at(-1)!).toBeLessThan(client.execute.mock.invocationCallOrder[0]!);
  });
});
