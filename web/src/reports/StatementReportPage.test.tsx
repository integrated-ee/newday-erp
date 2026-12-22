import { fireEvent, getDefaultNormalizer, screen, waitFor, within } from '@testing-library/react';
import { parseJsonExact } from '../api/adapt';
import { adaptCellExplanation, adaptReportCatalog, adaptReportResult, ReportRequestError } from '../api/reports';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import {
  BS_APRIL_CHECKS_JSON,
  CATALOG_JSON,
  EXPLAIN_TOTAL_DEBIT_TRUNCATED_JSON,
  isQuery,
  OPT_MARCH_JSON,
  READ_INSTANT,
  TB_MARCH_JSON,
  tbQuery,
} from '../test/reportFixtures';
import { cellTexts, currentLocation, DEMO, linkTarget, READER_SCOPES, realCatalog, renderReports, reportsClient, rowOf, sessionWith, userWith } from '../test/reportPages';
import { UNAVAILABLE, unavailableServer } from '../test/unavailableServer';

// docs/specs/reports-and-navigation-ui.md section 2 (#365): a statement (trial balance, balance sheet, income statement,
// a saved definition) at /reports/run/{code}: its period or date in the address, the rows as the server returns them
// (indented account rows, totals, headings), every amount explainable, account rows drilling down to the G/L detail.
// Responses are the server's JSON for reporting spec R20 (TB March), R21 (IS April), R22 (BS 30 Apr).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(scopes: readonly string[] = READER_SCOPES, company = DEMO) {
  const client = reportsClient();
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes, company);
  return client;
}

const TB_MARCH_URL = '/reports/run/TB?from=2026-03-01&to=2026-03-31';

async function tableNamed(name: string) {
  return screen.findByRole('table', { name });
}

afterEach(() => {
  vi.useRealTimers();
});

describe('RN12 a trial balance from the address', () => {
  it('runs once with the address dates and shows the result columns and rows in the server order', async () => {
    const client = given();
    renderReports([TB_MARCH_URL]);

    const table = await tableNamed('Trial balance');

    expect(screen.getByRole('heading', { level: 1, name: 'Trial balance' })).toBeInTheDocument();
    expect(client.runReport).toHaveBeenCalledTimes(1);
    expect(client.runReport.mock.calls[0]![0]).toBe('TB');
    expect(client.runReport.mock.calls[0]![1]).toEqual({ from: '2026-03-01', to: '2026-03-31' });
    expect(client.runReport.mock.calls[0]![2]).toBe('demo');
    expect(screen.getByLabelText('From')).toHaveValue('2026-03-01');
    expect(screen.getByLabelText('To')).toHaveValue('2026-03-31');
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Description', 'Opening balance', 'Debit', 'Credit', 'Net change', 'Closing balance']);
    expect(within(table).getAllByRole('rowheader').map((h) => h.textContent?.trim())).toEqual([
      '1000 Bank',
      '1200 Receivables',
      '2100 Payables',
      '2410 VAT payable',
      '2900 Share capital',
      '3000 Revenue',
      '4000 Purchases',
      'Total',
    ]);
  });

  it('amounts padded to two decimals with grouping, negatives with a minus, exactly the server numbers', async () => {
    given();
    renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');

    expect(cellTexts(rowOf(table, '1000 Bank'))).toEqual(['2,500.00', '0.00', '0.00', '0.00', '2,500.00']);
    expect(cellTexts(rowOf(table, '1200 Receivables'))).toEqual(['0.00', '1,240.00', '0.00', '1,240.00', '1,240.00']);
    expect(cellTexts(rowOf(table, '2100 Payables'))).toEqual(['0.00', '0.00', '300.00', '-300.00', '-300.00']);
    expect(cellTexts(rowOf(table, '2900 Share capital'))).toEqual(['-2,500.00', '0.00', '0.00', '0.00', '-2,500.00']);
    expect(cellTexts(rowOf(table, 'Total'))).toEqual(['0.00', '1,540.00', '1,540.00', '0.00', '0.00']);
  });

  it('an amount the server sends without decimals is padded, one with more is never rounded', async () => {
    const client = given();
    const tb = adaptReportResult(parseJsonExact(TB_MARCH_JSON));
    tb.rows[0]!.cells[0]!.amount = '2500';
    tb.rows[0]!.cells[4]!.amount = '2500.005';
    client.runReport.mockResolvedValue(tb);
    renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');

    expect(cellTexts(rowOf(table, '1000 Bank'))[0]).toBe('2,500.00');
    expect(cellTexts(rowOf(table, '1000 Bank'))[4]).toBe('2,500.005');
  });
});

describe('RN13, RN14 indentation, totals, headings and empty cells', () => {
  it('expanded account rows are level 2, the row they belong to is a total, account rows are not', async () => {
    given();
    renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');

    const bank = rowOf(table, '1000 Bank');
    const total = rowOf(table, 'Total');
    expect(bank).toHaveAttribute('data-level', '2');
    expect(bank.getAttribute('data-total')).not.toBe('true');
    expect(total).toHaveAttribute('data-level', '1');
    expect(total).toHaveAttribute('data-total', 'true');
  });

  it('a saved definition: a heading across the row with no amounts; formula rows and parents are totals; an empty cell is empty', async () => {
    const client = given();
    client.listReports.mockResolvedValue([...adaptReportCatalog(parseJsonExact(CATALOG_JSON)), { kind: 'statement', code: 'OPT', name: 'Options', translations: [], parameters: 'period' }]);
    client.runReport.mockResolvedValue(adaptReportResult(parseJsonExact(OPT_MARCH_JSON)));
    renderReports(['/reports/run/OPT?from=2026-03-01&to=2026-03-31']);
    const table = await tableNamed('Options');

    const heading = rowOf(table, 'Operations');
    expect(heading).toHaveAttribute('data-heading', 'true');
    expect(heading.querySelectorAll('td')).toHaveLength(0);
    expect(rowOf(table, '3000 Revenue')).toHaveAttribute('data-level', '2');
    expect(rowOf(table, 'Sales')).toHaveAttribute('data-total', 'true');
    expect(rowOf(table, 'Expenses').getAttribute('data-total')).not.toBe('true');
    expect(rowOf(table, 'Net')).toHaveAttribute('data-total', 'true');
    expect(cellTexts(rowOf(table, 'Net'))).toEqual(['700.00']);

    const ratio = rowOf(table, 'Ratio');
    expect(cellTexts(ratio)).toEqual(['']);
    expect(within(ratio).queryByRole('button')).not.toBeInTheDocument();
  });
});

describe('RN15 a balance sheet asks for one date and shows its checks', () => {
  it('As of only; the request has to and no from; the columns are Balance and Prior year; a balanced result shows no warning', async () => {
    const client = given();
    renderReports(['/reports/run/BS?to=2026-04-30']);
    const table = await tableNamed('Balance sheet');

    expect(screen.getByLabelText('As of')).toHaveValue('2026-04-30');
    expect(screen.queryByLabelText('From')).not.toBeInTheDocument();
    expect(client.runReport.mock.calls[0]![1]).toEqual({ to: '2026-04-30' });
    expect(client.runReport.mock.calls[0]![1]).not.toHaveProperty('from', expect.anything());
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Description', 'Balance', 'Prior year']);
    expect(screen.queryByText(/does not balance/)).not.toBeInTheDocument();
    expect(screen.queryByText(/not in the report/)).not.toBeInTheDocument();
  });

  it('unbalanced columns (by their caption), unmapped accounts and accounts counted twice are stated', async () => {
    const client = given();
    client.runReport.mockResolvedValue(adaptReportResult(parseJsonExact(BS_APRIL_CHECKS_JSON)));
    renderReports(['/reports/run/BS?to=2026-04-30']);
    await tableNamed('Balance sheet');

    const statuses = screen.getAllByRole('status').map((s) => s.textContent ?? '').join(' ');
    expect(statuses).toContain('The report does not balance in: Prior year.');
    expect(statuses).toContain('Accounts not in the report: 5000.');
    expect(statuses).toContain('Accounts counted twice: 1200.');
  });

  it('in Estonian the column caption of the check is the translation', async () => {
    const client = given();
    client.runReport.mockResolvedValue(adaptReportResult(parseJsonExact(BS_APRIL_CHECKS_JSON)));
    renderReports(['/reports/run/BS?to=2026-04-30'], 'et');
    await tableNamed('Bilanss');

    expect(screen.getByLabelText('Seisuga')).toHaveValue('2026-04-30');
    const statuses = screen.getAllByRole('status').map((s) => s.textContent ?? '').join(' ');
    expect(statuses).toContain('Aruanne ei ole tasakaalus veergudes: Eelmine aasta.');
    expect(statuses).toContain('Aruandest puuduvad kontod: 5000.');
    expect(statuses).toContain('Kaks korda arvestatud kontod: 1200.');
  });
});

describe('RN16 defaults in the company time zone, written to the address', () => {
  // 15 Apr 02:00 UTC is still 14 Apr in New York: the company's today, not the browser's or UTC's.
  const newYork = { ...DEMO, timeZone: 'America/New_York' };

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-04-15T02:00:00Z'));
  });

  it('a period report runs for the current month and the address says so', async () => {
    const client = given(READER_SCOPES, newYork);
    renderReports(['/reports/run/TB']);
    await tableNamed('Trial balance');

    expect(client.runReport.mock.calls[0]![1]).toEqual({ from: '2026-04-01', to: '2026-04-30' });
    await waitFor(() => expect(currentLocation().pathname + currentLocation().search).toBe('/reports/run/TB?from=2026-04-01&to=2026-04-30'));
  });

  it('an as-of report runs for today', async () => {
    const client = given(READER_SCOPES, newYork);
    renderReports(['/reports/run/BS']);
    await tableNamed('Balance sheet');

    expect(client.runReport.mock.calls[0]![1]).toEqual({ to: '2026-04-14' });
    await waitFor(() => expect(currentLocation().search).toBe('?to=2026-04-14'));
  });

  it('the defaults replace the address entry: Back leaves the report', async () => {
    given(READER_SCOPES, newYork);
    const { user } = renderReports(['/', '/reports/run/TB']);
    await tableNamed('Trial balance');
    await waitFor(() => expect(currentLocation().search).toBe('?from=2026-04-01&to=2026-04-30'));

    await user.click(screen.getByRole('button', { name: 'Go back' }));

    await waitFor(() => expect(currentLocation().pathname).toBe('/'));
  });
});

describe('RN17 Run with new dates', () => {
  it('changing a field asks nothing; Run asks once with exactly the new dates and replaces the address', async () => {
    const client = given();
    const { user } = renderReports(['/', TB_MARCH_URL]);
    await tableNamed('Trial balance');

    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-04-01' } });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-04-30' } });
    expect(client.runReport).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Run' }));

    await waitFor(() => expect(client.runReport).toHaveBeenCalledTimes(2));
    expect(client.runReport.mock.calls[1]![1]).toEqual({ from: '2026-04-01', to: '2026-04-30' });
    await waitFor(() => expect(currentLocation().pathname + currentLocation().search).toBe('/reports/run/TB?from=2026-04-01&to=2026-04-30'));

    await user.click(screen.getByRole('button', { name: 'Go back' }));
    await waitFor(() => expect(currentLocation().pathname).toBe('/'));
  });

  it('Enter in a field runs it too', async () => {
    const client = given();
    const { user } = renderReports([TB_MARCH_URL]);
    await tableNamed('Trial balance');

    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-03-15' } });
    await user.type(screen.getByLabelText('To'), '{Enter}');

    await waitFor(() => expect(client.runReport).toHaveBeenCalledTimes(2));
    expect(client.runReport.mock.calls[1]![1]).toEqual({ from: '2026-03-01', to: '2026-03-15' });
  });
});

describe('RN18 refusals', () => {
  it('a typed refusal shows its message in the UI language and never the previous rows', async () => {
    const client = given();
    const { user } = renderReports([TB_MARCH_URL]);
    await tableNamed('Trial balance');
    client.runReport.mockRejectedValueOnce(new ReportRequestError('Refused', 400, [{ code: 'report.period-invalid', message: "The period's start must not be after its end.", field: 'from' }]));

    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-04-01' } });
    await user.click(screen.getByRole('button', { name: 'Run' }));

    expect(await screen.findByText("The period's start must not be after its end.")).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(screen.queryByText('2,500.00')).not.toBeInTheDocument();
  });

  it('in Estonian the refusal is the contract message in Estonian', async () => {
    const client = given();
    client.runReport.mockRejectedValue(new ReportRequestError('Refused', 400, [{ code: 'report.period-invalid', message: "The period's start must not be after its end.", field: 'from' }]));
    renderReports(['/reports/run/TB?from=2026-04-01&to=2026-03-31'], 'et');

    const estonian = realCatalog.messages!.errors['report.period-invalid']!.message.et!;
    expect(estonian).toBeTruthy();
    expect(await screen.findByText(estonian)).toBeInTheDocument();
  });

  it.each([
    ['en', 'Trial balance', 'Run'],
    ['et', 'Proovibilanss', 'Käivita'],
  ] as const)('a server that cannot read right now says so and nothing more, and no figures stay (#95, %s)', async (locale, title, run) => {
    const client = given();
    const { user } = renderReports([TB_MARCH_URL], locale);
    await tableNamed(title);
    const server = unavailableServer();
    client.runReport.mockImplementation((...args) => server.runReport(...args));

    await user.click(screen.getByRole('button', { name: run }));

    // The whole text: no next step and no time to wait, though the answer names one.
    expect((await screen.findByRole('alert')).textContent).toBe(UNAVAILABLE[locale]);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it('an unknown report says so and links back to Reports', async () => {
    given();
    renderReports(['/reports/run/NOPE?from=2026-03-01&to=2026-03-31']);

    expect(await screen.findByText('This report does not exist.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to Reports' })).toHaveAttribute('href', '/reports');
  });

  it('the same in Estonian', async () => {
    given();
    renderReports(['/reports/run/NOPE?from=2026-03-01&to=2026-03-31'], 'et');

    expect(await screen.findByText('Seda aruannet pole olemas.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Tagasi aruannete juurde' })).toHaveAttribute('href', '/reports');
  });
});

describe('RN19 knownAt and dimension pass through', () => {
  it('are sent, shown and kept by Run; unknown parameters are not sent', async () => {
    const client = given();
    const { user } = renderReports([`${TB_MARCH_URL}&knownAt=2026-05-01T10:00:00Z&dimension=DEPT:ADMIN&foo=1`]);
    await tableNamed('Trial balance');

    expect(client.runReport.mock.calls[0]![1]).toEqual({ from: '2026-03-01', to: '2026-03-31', knownAt: '2026-05-01T10:00:00Z', dimensions: [{ dimension: 'DEPT', value: 'ADMIN' }] });
    expect(screen.getByText(/^As known at /)).toBeInTheDocument();
    expect(screen.getByText('Dimension DEPT: ADMIN')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Run' }));
    await waitFor(() => expect(client.runReport).toHaveBeenCalledTimes(2));

    expect(client.runReport.mock.calls[1]![1]).toEqual(client.runReport.mock.calls[0]![1]);
    expect(currentLocation().searchParams.get('knownAt')).toBe('2026-05-01T10:00:00Z');
    expect(currentLocation().searchParams.getAll('dimension')).toEqual(['DEPT:ADMIN']);
  });

  it('in Estonian', async () => {
    given();
    renderReports([`${TB_MARCH_URL}&knownAt=2026-05-01T10:00:00Z&dimension=DEPT:ADMIN`], 'et');
    await tableNamed('Proovibilanss');

    expect(screen.getByText(/^Teadaolev seis /)).toBeInTheDocument();
    expect(screen.getByText('Dimensioon DEPT: ADMIN')).toBeInTheDocument();
  });
});

describe('RN20 explain an amount', () => {
  it('sends the cell query back unchanged and shows the amount, the account totals and the journal lines', async () => {
    const client = given();
    const { user } = renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');
    const closing = within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button');

    await user.click(closing);

    const dialog = await screen.findByRole('dialog', { name: '1200 Receivables · Closing balance' });
    expect(client.explainReportCell).toHaveBeenCalledTimes(1);
    expect(client.explainReportCell.mock.calls[0]![0]).toEqual(tbQuery('ACCOUNTS:1200', 'CLOSING'));
    expect(client.explainReportCell.mock.calls[0]![0].knownAt).toBe(READ_INSTANT);
    expect(client.explainReportCell.mock.calls[0]![1]).toBe('demo');
    expect(client.explainReportCell.mock.calls[0]![2]).toBe(200);
    await waitFor(() => expect(within(dialog).getByText(/1,240\.00 EUR/)).toBeInTheDocument());
    expect(within(dialog).getByRole('heading', { name: 'By account' })).toBeInTheDocument();
    expect(within(dialog).getByRole('heading', { name: 'Journal lines' })).toBeInTheDocument();
    const line = rowOf(dialog, /2026-03-10/);
    expect(line.textContent).toContain('INV-1');
    expect(line.textContent).toContain('1200');
    expect(line.textContent).toContain('1,240.00');
    expect(within(line).getByRole('link', { name: 'Customer' })).toHaveAttribute('href', '/records/customer/C');
    expect(within(dialog).queryByText(/Not every line is shown/)).not.toBeInTheDocument();
  });

  it('a truncated explanation says how many lines are listed', async () => {
    const client = given();
    client.explainReportCell.mockResolvedValue(adaptCellExplanation(parseJsonExact(EXPLAIN_TOTAL_DEBIT_TRUNCATED_JSON)));
    const { user } = renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');

    await user.click(within(rowOf(table, 'Total').querySelectorAll('td')[1] as HTMLElement).getByRole('button'));

    const dialog = await screen.findByRole('dialog', { name: 'Total · Debit' });
    expect(await within(dialog).findByText('Not every line is shown: the first 1 are listed.')).toBeInTheDocument();
  });

  it('Escape closes it and the focus returns to the amount', async () => {
    given();
    const { user } = renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');
    const closing = within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button');

    await user.click(closing);
    await screen.findByRole('dialog');
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(closing).toHaveFocus();
  });

  it('in Estonian: the headings and the amount', async () => {
    given();
    const { user } = renderReports([TB_MARCH_URL], 'et');
    const table = await tableNamed('Proovibilanss');

    await user.click(within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button'));

    const dialog = await screen.findByRole('dialog', { name: '1200 Receivables · Lõppsaldo' });
    expect(await within(dialog).findByRole('heading', { name: 'Kontode kaupa' })).toBeInTheDocument();
    expect(within(dialog).getByRole('heading', { name: 'Kanderead' })).toBeInTheDocument();
    // RN24: Estonian groups with a no-break space (U+00A0); keep it, do not let the normalizer turn it into a space.
    expect(within(dialog).getByText(new RegExp(`1${String.fromCharCode(0xa0)}240,00 EUR`), { normalizer: getDefaultNormalizer({ collapseWhitespace: false }) })).toBeInTheDocument();
  });
});

describe('RN21 a formula cell explains to its operands', () => {
  it('lists the operand cells of the same result without asking the server, and explains one when picked', async () => {
    const client = given();
    const { user } = renderReports(['/reports/run/IS?from=2026-04-01&to=2026-04-30']);
    const table = await tableNamed('Income statement');
    const ytd = within(rowOf(table, 'Result for the period').querySelectorAll('td')[1] as HTMLElement).getByRole('button');
    expect(ytd).toHaveTextContent('-100.00');

    await user.click(ytd);

    const dialog = await screen.findByRole('dialog', { name: 'Result for the period · Year to date' });
    expect(within(dialog).getByRole('heading', { name: 'Computed from' })).toBeInTheDocument();
    expect(client.explainReportCell).not.toHaveBeenCalled();
    const income = within(dialog).getByRole('button', { name: /Income · Year to date/ });
    const expenses = within(dialog).getByRole('button', { name: /Expenses · Year to date/ });
    expect(income).toHaveTextContent('1,000.00');
    expect(expenses).toHaveTextContent('1,100.00');

    await user.click(income);

    await waitFor(() => expect(client.explainReportCell).toHaveBeenCalledTimes(1));
    expect(client.explainReportCell.mock.calls[0]![0]).toEqual(isQuery('INCOME', 'YTD'));
  });
});

describe('RN22 account rows drill down to the G/L detail', () => {
  it('the label links to the G/L detail of that account for the result period, without the run read instant', async () => {
    given();
    renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');

    const link = within(table).getByRole('link', { name: '1200 Receivables' });

    expect(linkTarget(link)).toEqual({ path: '/reports/gl-detail', query: { from: ['2026-03-01'], to: ['2026-03-31'], accounts: ['1200'] } });
    expect(within(table).queryByRole('link', { name: 'Total' })).not.toBeInTheDocument();
  });

  it('a balance sheet account links with the resolved from (the fiscal year start) and its to', async () => {
    given();
    renderReports(['/reports/run/BS?to=2026-04-30']);
    const table = await tableNamed('Balance sheet');

    expect(linkTarget(within(table).getByRole('link', { name: '1000 Bank' }))).toEqual({
      path: '/reports/gl-detail',
      query: { from: ['2026-01-01'], to: ['2026-04-30'], accounts: ['1000'] },
    });
    expect(within(table).queryByRole('link', { name: 'Result' })).not.toBeInTheDocument();
    expect(within(table).queryByRole('link', { name: 'Liabilities and equity' })).not.toBeInTheDocument();
  });

  it('a knownAt and dimension of the address are carried', async () => {
    given();
    renderReports([`${TB_MARCH_URL}&knownAt=2026-05-01T09:00:00Z&dimension=DEPT:ADMIN`]);
    const table = await tableNamed('Trial balance');

    expect(linkTarget(within(table).getByRole('link', { name: '4000 Purchases' }))).toEqual({
      path: '/reports/gl-detail',
      query: { from: ['2026-03-01'], to: ['2026-03-31'], accounts: ['4000'], knownAt: ['2026-05-01T09:00:00Z'], dimension: ['DEPT:ADMIN'] },
    });
  });
});

describe('RN23 a journal line drills into the record explain panel', () => {
  it('the line amount opens the explain panel on that journal line', async () => {
    const client = given();
    const { user } = renderReports([TB_MARCH_URL]);
    const table = await tableNamed('Trial balance');
    await user.click(within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button'));
    const dialog = await screen.findByRole('dialog', { name: '1200 Receivables · Closing balance' });
    const line = await waitFor(() => rowOf(dialog, /2026-03-10/));

    await user.click(within(line).getByRole('button', { name: /1,240\.00/ }));

    await waitFor(() => expect(client.explain).toHaveBeenCalled());
    expect(client.explain.mock.calls[0]![0]).toEqual({ kind: 'line', sequence: '2', line: 0 });
    expect(client.explain.mock.calls[0]![1]).toBe('demo');
  });
});

describe('RN24 Estonian', () => {
  it('the page, the fields, the button and the result captions are Estonian; amounts in Estonian format', async () => {
    given();
    renderReports([TB_MARCH_URL], 'et');
    const table = await tableNamed('Proovibilanss');

    expect(screen.getByRole('heading', { level: 1, name: 'Proovibilanss' })).toBeInTheDocument();
    expect(screen.getByLabelText('Alates')).toHaveValue('2026-03-01');
    expect(screen.getByLabelText('Kuni')).toHaveValue('2026-03-31');
    expect(screen.getByRole('button', { name: 'Käivita' })).toBeInTheDocument();
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Nimetus', 'Algsaldo', 'Deebet', 'Kreedit', 'Muutus', 'Lõppsaldo']);
    expect(rowOf(table, 'Kokku')).toBeTruthy();
    expect(cellTexts(rowOf(table, '1000 Bank'))[0]).toBe('2 500,00');
  });
});

describe('RN50, RN51 print and CSV', () => {
  it('Print prints', async () => {
    given();
    const print = vi.spyOn(window, 'print').mockImplementation(() => {});
    const { user } = renderReports([TB_MARCH_URL]);
    await tableNamed('Trial balance');

    await user.click(screen.getByRole('button', { name: 'Print' }));

    expect(print).toHaveBeenCalledTimes(1);
    print.mockRestore();
  });

  it('Download CSV saves TB-2026-03-01-2026-03-31.csv as a CSV blob', async () => {
    given();
    const created: Blob[] = [];
    const downloads: string[] = [];
    const urlApi = URL as unknown as { createObjectURL?: (b: Blob) => string; revokeObjectURL?: (u: string) => void };
    const originalCreate = urlApi.createObjectURL;
    const originalRevoke = urlApi.revokeObjectURL;
    urlApi.createObjectURL = (blob: Blob) => {
      created.push(blob);
      return 'blob:csv';
    };
    urlApi.revokeObjectURL = () => {};
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      downloads.push(this.download);
    });
    try {
      const { user } = renderReports([TB_MARCH_URL]);
      await tableNamed('Trial balance');

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));

      expect(downloads).toEqual(['TB-2026-03-01-2026-03-31.csv']);
      expect(created).toHaveLength(1);
      expect(created[0]!.type).toMatch(/^text\/csv/);
    } finally {
      click.mockRestore();
      urlApi.createObjectURL = originalCreate;
      urlApi.revokeObjectURL = originalRevoke;
    }
  });

  it('the buttons are Estonian in Estonian', async () => {
    given();
    renderReports([TB_MARCH_URL], 'et');
    await tableNamed('Proovibilanss');

    expect(screen.getByRole('button', { name: 'Prindi' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Laadi alla CSV' })).toBeInTheDocument();
  });
});
