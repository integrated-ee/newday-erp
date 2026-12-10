import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { JournalLine, RecordData } from '../contracts/types';
import { companyToday, formatDate } from '../format/date';
import { trimDecimal } from '../format/decimal';
import { describedByText, fakeClient, refused, result, simulated } from '../test/fixtures';
import { parentRecord, postRecurringJournalView, rentRecord, updateRecurringJournalView } from '../test/recurringJournalFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { RecordActionPage } from './pages';
import type { Session } from './session';

// Spec docs/specs/recurring-journal-ui.md §4.2 and §4.3 (#366), on the REAL generated contracts: the template record's
// Edit opens "Change recurring journal" showing the template AS IT IS (the class of #352: every line, its account, its
// amount in Debit or Credit, its own text and its dimensions), and Post now opens "Post recurring journal" with the
// code and today, simulating the journal before anything posts. The record type and its actions come from
// contracts/ui-metadata.json (generated from the C# records); the values are what GET /records/recurring-journal/RENT
// returns per RJ20 and RJ21.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const today = () => companyToday(company.timeZone);

const accounts: LookupOption[] = [
  { id: '1020', label: '1020', detail: 'Arvelduskontod' },
  { id: '2000', label: '2000', detail: 'Lühiajalised laenud' },
  { id: '4100', label: '4100', detail: 'Muud tegevuskulud' },
];

function open(record: RecordData, command: 'journal.update-recurring' | 'journal.post-recurring') {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  client.lookup.mockImplementation(async (entity, text) =>
    entity === 'posting-account' ? accounts.filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())) : [],
  );
  auth.user = { id: 'u1', name: 'Villem', email: 'villem@dev', tenant: 'dev', scopes: [], accessToken: 'dev:villem@dev' };
  session.value = {
    client,
    catalog,
    views: [updateRecurringJournalView, postRecurringJournalView],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
  };
  const router = createMemoryRouter([{ path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> }], {
    initialEntries: [`/records/recurring-journal/${record.id}/do/${command}`],
  });
  const utils = renderIn(<RouterProvider router={router} />);
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));
const cell = (name: string) => screen.getByLabelText(new RegExp(`^${name}`));
const amountIn = (name: string) => trimDecimal((cell(name) as HTMLInputElement).value);
const button = (name: string) => screen.getByRole('button', { name });

/** The value a locked field shows: an `<output>` with the record's title, or a read-only input. */
function lockedValue(element: HTMLElement): string {
  if (element.tagName === 'OUTPUT') return element.textContent?.trim() ?? '';
  expect(element, 'the record\'s own code is never offered for change').toHaveAttribute('readonly');
  return (element as HTMLInputElement).value;
}

type Line = Record<string, unknown>;

/** The lines as sent, amounts by value (500.00 and 500 are the same). */
function linesOf(payload: Record<string, unknown>): Line[] {
  const lines = payload['lines'];
  expect(Array.isArray(lines), `lines must be sent as an array, got ${JSON.stringify(lines)}`).toBe(true);
  return (lines as Line[]).map((l) => ({ ...l, ...(l['amount'] !== undefined && l['amount'] !== null ? { amount: trimDecimal(String(l['amount'])) } : {}) }));
}

/** Only the members journal.update-recurring's line takes; a record-only member (debit, accountName...) would be refused. */
function expectCommandShape(lines: Line[]) {
  for (const line of lines) {
    expect(Object.keys(line).filter((k) => !['account', 'amount', 'description', 'dimensions'].includes(k)), JSON.stringify(line)).toEqual([]);
  }
}

async function lastSimulation(client: ReturnType<typeof fakeClient>, command: string) {
  await waitFor(() => expect(client.simulate, 'the simulation must run on opening, without a field being touched').toHaveBeenCalled());
  await settle();
  const [name, payload] = client.simulate.mock.calls.at(-1)!;
  expect(name).toBe(command);
  return payload as Record<string, unknown>;
}

describe('RJ48: Edit opens "Change recurring journal" with the template as it is', () => {
  it('shows the code locked, the description, and each line with its account and its amount in Debit or Credit', async () => {
    // [SCENARIO] RJ48
    open(rentRecord(3), 'journal.update-recurring');
    await screen.findByRole('heading', { name: 'Change recurring journal' });

    expect(lockedValue(screen.getByLabelText(/^Code/))).toBe('RENT');
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));
    expect(screen.getByRole('textbox', { name: /^Description(?!, Line)/ })).toHaveValue('Office rent');
    expect((cell('Credit, Line 1') as HTMLInputElement).value).toBe('');
    expect((cell('Debit, Line 2') as HTMLInputElement).value).toBe('');
    expect(amountIn('Credit, Line 2')).toBe('500');
    expect((screen.getByRole('combobox', { name: /^Account, Line 1/ }) as HTMLInputElement).value).toMatch(/4100/);
    expect((screen.getByRole('combobox', { name: /^Account, Line 2/ }) as HTMLInputElement).value).toMatch(/1020/);
    expect(screen.queryByLabelText(/^Debit, Line 3/), 'exactly the template\'s two lines').not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('status', { name: 'Difference' })).toHaveTextContent('0.00'));
  });

  it('simulates on opening with the code, description, reversal flag, version and the lines in the command\'s shape', async () => {
    // [SCENARIO] RJ48: `lines` is not left out (that keeps nothing to check) and carries only command members.
    const { client } = open(rentRecord(3), 'journal.update-recurring');

    const payload = await lastSimulation(client, 'journal.update-recurring');

    expect(payload['code']).toBe('RENT');
    expect(payload['description']).toBe('Office rent');
    expect(payload['reverseNextDay']).toBe(false);
    expect(payload['expectedVersion'], 'the version on screen, so a concurrent change is refused (RJ52)').toBe(3);
    const lines = linesOf(payload);
    expectCommandShape(lines);
    expect(lines.map((l) => [l['account'], l['amount']])).toEqual([
      ['4100', '500'],
      ['1020', '-500'],
    ]);
    expect(lines.every((l) => !l['description']), 'a line without its own text is sent without one (never the template\'s text)').toBe(true);
  });

  it('PARENT: line 1 keeps its text and its DEPT=SALES dimension though the grid does not show dimensions', async () => {
    // [SCENARIO] RJ49
    const { client } = open(parentRecord(1), 'journal.update-recurring');
    await screen.findByRole('heading', { name: 'Change recurring journal' });
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('300'));
    expect(screen.getByRole('textbox', { name: /^Description, Line 1/ })).toHaveValue('Management fee');
    expect(amountIn('Debit, Line 2')).toBe('200');
    expect(screen.getByRole('textbox', { name: /^Description, Line 2/ })).toHaveValue('IT services');
    expect(amountIn('Credit, Line 3')).toBe('500');
    expect(screen.getByRole('textbox', { name: /^Description, Line 3/ })).toHaveValue('');

    const lines = linesOf(await lastSimulation(client, 'journal.update-recurring'));

    expectCommandShape(lines);
    expect(lines).toHaveLength(3);
    expect(lines[0]).toMatchObject({ account: '4100', amount: '300', description: 'Management fee', dimensions: [{ dimension: 'DEPT', value: 'SALES' }] });
    expect(lines[1]).toMatchObject({ account: '4100', amount: '200', description: 'IT services' });
    expect(lines[1]!['dimensions'] ?? null).toBeNull();
    expect(lines[2]).toMatchObject({ account: '2000', amount: '-500' });
    expect(lines[2]!['description'] ?? null).toBeNull();
  });
});

describe('RJ50: changing amounts on Edit', () => {
  it('550.00 in Debit, Line 1 and Credit, Line 2 sends 550.00 and −550.00 with everything else as on the record', async () => {
    // [SCENARIO] RJ50
    const { user, client } = open(rentRecord(3), 'journal.update-recurring');
    client.execute.mockResolvedValue(result({ status: 'committed' }));
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));

    for (const name of ['Debit, Line 1', 'Credit, Line 2']) {
      await user.clear(cell(name));
      await user.type(cell(name), '550.00');
      await user.tab();
    }
    await waitFor(() => expect(screen.getByRole('status', { name: 'Difference' })).toHaveTextContent('0.00'));
    await user.click(button('Change recurring journal'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    const sent = payload as Record<string, unknown>;
    expect(name).toBe('journal.update-recurring');
    expect(sent['code']).toBe('RENT');
    expect(sent['description']).toBe('Office rent');
    expect(sent['reverseNextDay']).toBe(false);
    expect(sent['expectedVersion']).toBe(3);
    expect(linesOf(sent).map((l) => [l['account'], l['amount']])).toEqual([
      ['4100', '550'],
      ['1020', '-550'],
    ]);
    const simulatedLines = linesOf(client.simulate.mock.calls.at(-1)![1] as Record<string, unknown>);
    expect(simulatedLines, 'simulate and commit run the same payload').toEqual(linesOf(sent));
  });

  it('submitted unchanged it sends exactly the record\'s lines (so the server saves nothing, RJ51)', async () => {
    const { user, client } = open(rentRecord(3), 'journal.update-recurring');
    client.execute.mockResolvedValue(result({ status: 'committed' }));
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));
    await waitFor(() => expect(button('Change recurring journal')).toBeEnabled());

    await user.click(button('Change recurring journal'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const sent = client.execute.mock.calls[0]![1] as Record<string, unknown>;
    expect(linesOf(sent).map((l) => [l['account'], l['amount'], l['description'] ?? null])).toEqual([
      ['4100', '500', null],
      ['1020', '-500', null],
    ]);
    expect(sent['description']).toBe('Office rent');
  });

  it('Add line adds a line 3 after the two, which keep their values', async () => {
    const { user } = open(rentRecord(3), 'journal.update-recurring');
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));
    await user.click(screen.getByRole('button', { name: 'Add line' }));

    expect((cell('Debit, Line 3') as HTMLInputElement).value).toBe('');
    expect(amountIn('Debit, Line 1')).toBe('500');
    expect(amountIn('Credit, Line 2')).toBe('500');
  });

  it('on a template that reverses next day, choosing No sends reverseNextDay false', async () => {
    // [SCENARIO] RJ50: a left-out member would keep the stored yes.
    const ins = rentRecord(2);
    ins.values = { ...ins.values, reverseNextDay: true };
    const { user, client } = open(ins, 'journal.update-recurring');
    client.execute.mockResolvedValue(result({ status: 'committed' }));
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));
    expect((await lastSimulation(client, 'journal.update-recurring'))['reverseNextDay']).toBe(true);

    const field = screen.getByLabelText(/^Reverse next day/) as HTMLInputElement;
    await user.clear(field);
    await user.type(field, 'No');
    await user.keyboard('{Enter}');
    await user.tab();
    await user.click(button('Change recurring journal'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect([false, 'false']).toContain((client.execute.mock.calls[0]![1] as Record<string, unknown>)['reverseNextDay']);
  });

  it('an unbalanced change keeps Change recurring journal disabled', async () => {
    const { user, client } = open(rentRecord(3), 'journal.update-recurring');
    await waitFor(() => expect(amountIn('Debit, Line 1')).toBe('500'));

    await user.clear(cell('Debit, Line 1'));
    await user.type(cell('Debit, Line 1'), '550.00');
    await user.tab();

    await waitFor(() => expect(screen.getByRole('status', { name: 'Difference' })).toHaveTextContent('50.00'));
    expect(button('Change recurring journal')).toBeDisabled();
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('RJ60-RJ65: Post now', () => {
  const lines: JournalLine[] = [
    { account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', currency: 'EUR' },
    { account: '1020', accountName: 'Arvelduskontod', description: 'Office rent', debit: '0.00', credit: '500.00', currency: 'EUR' },
  ];

  it('opens Post recurring journal with the code locked and today, and shows the simulated journal before posting', async () => {
    // [SCENARIO] RJ60, month-end G2.
    const { client } = open(rentRecord(1), 'journal.post-recurring');
    client.simulate.mockResolvedValue(simulated(lines, [{ series: 'GJ', number: 'GJ-1', preview: true }]));

    await screen.findByRole('heading', { name: 'Post recurring journal' });
    expect(lockedValue(screen.getByLabelText(/^Code/))).toBe('RENT');
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate(today(), 'en'));

    const payload = await lastSimulation(client, 'journal.post-recurring');
    expect(payload['code']).toBe('RENT');
    expect(payload['postingDate']).toBe(today());
    const preview = screen.getByRole('complementary', { name: /Simulation/ });
    await waitFor(() => expect(within(preview).getByText('Muud tegevuskulud')).toBeInTheDocument());
    expect(within(preview).getByText('Arvelduskontod')).toBeInTheDocument();
    expect(within(preview).getByText(/GJ-1/)).toBeInTheDocument();
    expect(client.execute, 'nothing posts before Post recurring journal').not.toHaveBeenCalled();
  });

  it('Post recurring journal executes once with the code and the date the simulation had, and asks for no reason', async () => {
    // [SCENARIO] RJ61, RJ65
    const { user, client } = open(rentRecord(1), 'journal.post-recurring');
    client.simulate.mockResolvedValue(simulated(lines, [{ series: 'GJ', number: 'GJ-1', preview: true }]));
    client.execute.mockResolvedValue(
      result({
        status: 'committed',
        events: [{ type: 'ledger.journal-posted', stream: 'ledger.journal/c1:GJ-1', data: { no: 'GJ-1', recurringCode: 'RENT' } }],
        numbers: [{ series: 'GJ', number: 'GJ-1', preview: false }],
        journalLines: lines,
      }),
    );
    const simulatedPayload = await lastSimulation(client, 'journal.post-recurring');

    expect(screen.queryByRole('textbox', { name: /^Reason/ })).not.toBeInTheDocument();
    await user.click(button('Post recurring journal'));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    const sent = payload as Record<string, unknown>;
    expect(name).toBe('journal.post-recurring');
    expect(sent['code']).toBe('RENT');
    expect(sent['postingDate']).toBe(today());
    expect([sent['code'], sent['postingDate']]).toEqual([simulatedPayload['code'], simulatedPayload['postingDate']]);
    expect(sent).not.toHaveProperty('provenance');
    expect(sent).not.toHaveProperty('reason');
  });

  it('already posted for the date: the message shows on Posting date', async () => {
    // [SCENARIO] RJ62 (month-end G24)
    const { user, client } = open(rentRecord(1), 'journal.post-recurring');
    client.execute.mockResolvedValue(
      refused({ code: 'journal.recurring-already-posted', message: 'Recurring journal RENT was already posted for 2026-11-30 as GJ-1.', field: 'postingDate', rule: 'recurring-once-per-date' }),
    );
    await lastSimulation(client, 'journal.post-recurring');

    await user.click(button('Post recurring journal'));

    const date = screen.getByLabelText(/^Posting date/);
    await waitFor(() => expect(date).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(date)).toContain('GJ-1');
  });

  it('a blocked account (an error on a field the form does not have) shows in the form\'s errors', async () => {
    // [SCENARIO] RJ64 (month-end G26)
    const { user, client } = open(rentRecord(1), 'journal.post-recurring');
    client.execute.mockResolvedValue(refused({ code: 'account.blocked', message: 'Account 4100 is blocked.', field: 'lines[0].account', rule: 'account-open' }));
    await lastSimulation(client, 'journal.post-recurring');

    await user.click(button('Post recurring journal'));

    await waitFor(() => expect(screen.getByText(/Account 4100 is blocked\./)).toBeInTheDocument());
    expect(screen.getByText('account.blocked')).toBeInTheDocument();
  });
});
