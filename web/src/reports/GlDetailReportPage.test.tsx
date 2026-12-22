import { screen, waitFor, within } from '@testing-library/react';
import { parseJsonExact } from '../api/adapt';
import { adaptGlDetailPage } from '../api/reports';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { GL_EMPTY_JSON, GL_MARCH_JSON, GL_PAGE_1_JSON, GL_PAGE_2_JSON } from '../test/reportFixtures';
import { describedByText } from '../test/fixtures';
import { cellTexts, READER_SCOPES, renderReports, reportsClient, rowOf, sessionWith, userWith } from '../test/reportPages';

// docs/specs/reports-and-navigation-ui.md section 3 (#365): the G/L detail per account with opening balance, lines
// (debit, credit, running balance), totals and closing balance; paged with the server's cursor; every line's amount
// opens the record explain panel on that journal line. Responses: reporting spec R60, R61, R62.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given() {
  const client = reportsClient();
  auth.user = userWith(READER_SCOPES);
  session.value = sessionWith(client);
  return client;
}

/** The part of the page about one account, by its heading. */
const findAccount = async (heading: { name: string }) => (await screen.findByRole('heading', { level: 2, ...heading })).closest('section')!;

const URL_1000S = '/reports/gl-detail?from=2026-03-01&to=2026-04-30&accounts=1000..1999';

describe('RN30 the G/L detail', () => {
  it('asks once with the address and a page of 200, and shows the fields', async () => {
    const client = given();
    renderReports([URL_1000S]);

    await findAccount({ name: '1000 Bank' });

    expect(screen.getByRole('heading', { level: 1, name: 'G/L detail' })).toBeInTheDocument();
    expect(client.glDetail).toHaveBeenCalledTimes(1);
    expect(client.glDetail.mock.calls[0]![0]).toEqual({ from: '2026-03-01', to: '2026-04-30', accounts: '1000..1999', limit: 200 });
    expect(client.glDetail.mock.calls[0]![1]).toBe('demo');
    expect(screen.getByLabelText('From')).toHaveValue('2026-03-01');
    expect(screen.getByLabelText('To')).toHaveValue('2026-04-30');
    const accounts = screen.getByLabelText('Accounts');
    expect(accounts).toHaveValue('1000..1999');
    expect(describedByText(accounts)).toContain('e.g. 1200, 1000..1999 or 12*');
  });

  it('one region per account: opening, lines with debit, credit and running balance, totals and closing', async () => {
    given();
    renderReports([URL_1000S]);

    const bank = await findAccount({ name: '1000 Bank' });

    expect(within(bank).getByRole('link', { name: '1000 Bank' })).toHaveAttribute('href', '/records/account/1000');
    expect(within(bank).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Date', 'Document', 'Description', 'Debit', 'Credit', 'Balance']);
    expect(cellTexts(rowOf(bank, 'Opening balance'))).toContain('2,500.00');
    expect(cellTexts(rowOf(bank, '2026-04-02'))).toEqual(['PAY-1', 'PAY-1', '1,240.00', '', '3,740.00']);
    expect(cellTexts(rowOf(bank, '2026-04-15'))).toEqual(['SAL-1', 'SAL-1', '', '800.00', '2,940.00']);
    const total = cellTexts(rowOf(bank, 'Total'));
    expect(total).toContain('1,240.00');
    expect(total).toContain('800.00');
    expect(cellTexts(rowOf(bank, 'Closing balance'))).toContain('2,940.00');

    const receivables = screen.getByRole('region', { name: '1200 Receivables' });
    const invoice = cellTexts(rowOf(receivables, '2026-03-10'));
    expect([invoice[0], invoice[2], invoice[3], invoice[4]]).toEqual(['INV-1', '1,240.00', '', '1,240.00']);
    expect(within(rowOf(receivables, '2026-03-10')).getByRole('link', { name: 'Customer' })).toHaveAttribute('href', '/records/customer/C');
    expect(screen.getAllByRole('region').map((r) => within(r).getAllByRole('heading')[0]!.textContent)).toEqual(['1000 Bank', '1200 Receivables']);
  });

  it('in Estonian', async () => {
    given();
    renderReports([URL_1000S], 'et');

    const bank = await findAccount({ name: '1000 Bank' });

    expect(screen.getByRole('heading', { level: 1, name: 'Pearaamatu kanded' })).toBeInTheDocument();
    expect(screen.getByLabelText('Kontod')).toHaveValue('1000..1999');
    expect(describedByText(screen.getByLabelText('Kontod'))).toContain('nt 1200, 1000..1999 või 12*');
    expect(within(bank).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Kuupäev', 'Dokument', 'Selgitus', 'Deebet', 'Kreedit', 'Saldo']);
    expect(cellTexts(rowOf(bank, 'Algsaldo'))).toContain('2 500,00');
    expect(cellTexts(rowOf(bank, 'Lõppsaldo'))).toContain('2 940,00');
    expect(rowOf(bank, 'Kokku')).toBeTruthy();
    expect(within(rowOf(screen.getByRole('region', { name: '1200 Receivables' }), '10.03.2026')).getByRole('link', { name: 'Klient' })).toBeInTheDocument();
  });
});

describe('RN31 Show more continues the same accounts', () => {
  it('asks with the cursor and the same parameters; lines continue under the same account; the totals stay', async () => {
    const client = given();
    client.glDetail.mockResolvedValueOnce(adaptGlDetailPage(parseJsonExact(GL_PAGE_1_JSON))).mockResolvedValueOnce(adaptGlDetailPage(parseJsonExact(GL_PAGE_2_JSON)));
    const { user } = renderReports([URL_1000S]);
    const first = await findAccount({ name: '1000 Bank' });
    expect(() => rowOf(first, '2026-04-15')).toThrow();

    await user.click(screen.getByRole('button', { name: 'Show more' }));

    await waitFor(() => expect(client.glDetail).toHaveBeenCalledTimes(2));
    expect(client.glDetail.mock.calls[1]![0]).toEqual({ from: '2026-03-01', to: '2026-04-30', accounts: '1000..1999', limit: 200, after: 'cursor-1' });
    await findAccount({ name: '1200 Receivables' });
    expect(screen.getAllByRole('heading', { name: '1000 Bank' })).toHaveLength(1);
    const bank = await findAccount({ name: '1000 Bank' });
    expect(cellTexts(rowOf(bank, '2026-04-02'))).toContain('3,740.00');
    expect(cellTexts(rowOf(bank, '2026-04-15'))).toContain('2,940.00');
    expect(within(bank).getAllByText('Opening balance')).toHaveLength(1);
    expect(within(bank).getAllByText('Closing balance')).toHaveLength(1);
    const total = cellTexts(rowOf(bank, 'Total'));
    expect(total).toContain('1,240.00');
    expect(total).toContain('800.00');
    expect(screen.getAllByText('Opening balance')).toHaveLength(2);
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('a last page has no Show more', async () => {
    given();
    renderReports([URL_1000S]);
    await findAccount({ name: '1000 Bank' });

    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });
});

describe('RN32 accounts without lines, and nothing at all', () => {
  it('an account with a balance and no lines says so between its opening and closing', async () => {
    const client = given();
    client.glDetail.mockResolvedValue(adaptGlDetailPage(parseJsonExact(GL_MARCH_JSON)));
    renderReports(['/reports/gl-detail?from=2026-03-01&to=2026-03-31']);

    const bank = await findAccount({ name: '1000 Bank' });

    expect(within(bank).getByText('No entries in the period.')).toBeInTheDocument();
    expect(cellTexts(rowOf(bank, 'Opening balance'))).toContain('2,500.00');
    expect(cellTexts(rowOf(bank, 'Closing balance'))).toContain('2,500.00');
    expect(client.glDetail.mock.calls[0]![0]).toEqual({ from: '2026-03-01', to: '2026-03-31', limit: 200 });
  });

  it('no accounts: one sentence, no regions; in Estonian too', async () => {
    const client = given();
    client.glDetail.mockResolvedValue(adaptGlDetailPage(parseJsonExact(GL_EMPTY_JSON)));
    const { unmount } = renderReports(['/reports/gl-detail?from=2026-03-01&to=2026-03-31']);

    expect(await screen.findByText('No accounts with entries or balances in the period.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 2 })).not.toBeInTheDocument();
    unmount();

    renderReports(['/reports/gl-detail?from=2026-03-01&to=2026-03-31'], 'et');
    expect(await screen.findByText('Perioodis pole kandeid ega saldosid.')).toBeInTheDocument();
  });
});

describe('RN33 a line amount explains the journal line', () => {
  it('opens the record explain panel on that line', async () => {
    const client = given();
    const { user } = renderReports([URL_1000S]);
    const bank = await findAccount({ name: '1000 Bank' });

    await user.click(within(rowOf(bank, '2026-04-15')).getByRole('button', { name: /800\.00/ }));

    await waitFor(() => expect(client.explain).toHaveBeenCalled());
    expect(client.explain.mock.calls[0]![0]).toEqual({ kind: 'line', sequence: '5', line: 1 });
  });
});

describe('RN16 the G/L detail defaults to the current month', () => {
  afterEach(() => vi.useRealTimers());

  it('without dates it asks for this month and writes it to the address', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-04-15T10:00:00Z'));
    const client = given();
    renderReports(['/reports/gl-detail']);

    await findAccount({ name: '1000 Bank' });

    expect(client.glDetail.mock.calls[0]![0]).toEqual({ from: '2026-04-01', to: '2026-04-30', limit: 200 });
  });
});
