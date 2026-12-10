import { screen, waitFor, within } from '@testing-library/react';
import { parseJsonExact } from '../api/adapt';
import { adaptAgedReport } from '../api/reports';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { AGED_RECEIVABLES_15_45_JSON, AGED_RECEIVABLES_DIFFERENCE_JSON, AGED_RECEIVABLES_USD_JSON } from '../test/reportFixtures';
import { cellTexts, READER_SCOPES, renderReports, reportsClient, rowOf, sessionWith, userWith } from '../test/reportPages';

// docs/specs/reports-and-navigation-ui.md section 4 (#365): aged receivables and payables at an as-of date, buckets as
// columns (captions from the day bounds, in the UI language), parties linking to their records, their documents on
// demand, and the reconciliation of each control account with the ledger. Responses: reporting spec R70, R74-R77.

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

const RECEIVABLES_URL = '/reports/aged/receivables?asOf=2026-11-30';

describe('RN40 aged receivables', () => {
  it('asks once for the as-of date and shows a party per row with an amount per bucket and the total', async () => {
    const client = given();
    renderReports([RECEIVABLES_URL]);

    const table = await screen.findByRole('table', { name: 'Aged receivables' });

    expect(screen.getByRole('heading', { level: 1, name: 'Aged receivables' })).toBeInTheDocument();
    expect(client.agedReport).toHaveBeenCalledTimes(1);
    expect(client.agedReport.mock.calls[0]![0]).toBe('receivables');
    expect(client.agedReport.mock.calls[0]![1]).toEqual({ asOf: '2026-11-30' });
    expect(screen.getByLabelText('As of')).toHaveValue('2026-11-30');
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Customer', 'Not due', '1–30', '31–60', '61–90', 'Over 90', 'Total']);
    expect(cellTexts(rowOf(table, 'Acme OÜ'))).toEqual(['124.00', '234.00', '0.00', '0.00', '0.00', '358.00']);
    expect(cellTexts(rowOf(table, 'Beta AS'))).toEqual(['0.00', '0.00', '0.00', '124.00', '0.00', '124.00']);
    expect(cellTexts(rowOf(table, 'Total'))).toEqual(['124.00', '234.00', '0.00', '124.00', '0.00', '482.00']);
    expect(within(table).getByRole('link', { name: 'Acme OÜ' })).toHaveAttribute('href', '/records/customer/C');
    expect(within(table).getByRole('link', { name: 'Beta AS' })).toHaveAttribute('href', '/records/customer/D');
  });

  it('bucket captions come from the day bounds in the UI language, not the server English label', async () => {
    given();
    renderReports([RECEIVABLES_URL], 'et');

    const table = await screen.findByRole('table', { name: 'Nõuete vanuseline analüüs' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Klient', 'Tähtaeg saabumata', '1–30', '31–60', '61–90', 'Üle 90', 'Kokku']);
    expect(screen.getByLabelText('Seisuga')).toHaveValue('2026-11-30');
    expect(cellTexts(rowOf(table, 'Acme OÜ'))[5]).toBe('358,00');
  });
});

describe('RN41 a party documents on demand', () => {
  it('Show documents expands the party: each item in its bucket column, linking to its open item', async () => {
    given();
    const { user } = renderReports([RECEIVABLES_URL]);
    const table = await screen.findByRole('table', { name: 'Aged receivables' });
    const toggle = within(rowOf(table, 'Acme OÜ')).getByRole('button', { name: 'Show documents' });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(within(table).queryByRole('link', { name: 'SI-1' })).not.toBeInTheDocument();

    await user.click(toggle);

    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    const si1 = within(table).getByRole('link', { name: 'SI-1' });
    expect(si1).toHaveAttribute('href', '/records/open-item/SI-1');
    const si1Row = si1.closest('tr')!;
    expect(si1Row.querySelector('th')!.textContent).toContain('2026-11-19');
    expect(si1Row.querySelector('th')!.textContent).toContain('11');
    expect(cellTexts(si1Row)).toEqual(['', '234.00', '', '', '', '234.00']);
    const si3Row = within(table).getByRole('link', { name: 'SI-3' }).closest('tr')!;
    expect(cellTexts(si3Row)).toEqual(['124.00', '', '', '', '', '124.00']);
    expect(within(table).queryByRole('link', { name: 'SI-2' })).not.toBeInTheDocument();

    await user.click(toggle);
    expect(within(table).queryByRole('link', { name: 'SI-1' })).not.toBeInTheDocument();
  });

  it('an item in another currency also shows its own amount', async () => {
    const client = given();
    client.agedReport.mockResolvedValue(adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_USD_JSON)));
    const { user } = renderReports([RECEIVABLES_URL]);
    const table = await screen.findByRole('table', { name: 'Aged receivables' });

    await user.click(within(rowOf(table, 'Beta AS')).getByRole('button', { name: 'Show documents' }));

    const si4Row = within(table).getByRole('link', { name: 'SI-4' }).closest('tr')!;
    expect(si4Row.querySelector('th')!.textContent).toContain('62.00 USD');
    expect(cellTexts(si4Row)[1]).toBe('57.04');
    const si2Row = within(table).getByRole('link', { name: 'SI-2' }).closest('tr')!;
    expect(si2Row.querySelector('th')!.textContent).not.toContain('EUR');
  });
});

describe('RN42 reconciliation with the ledger', () => {
  it('one row per control account: ledger, aged items, difference; nothing to warn about when it is 0', async () => {
    given();
    renderReports([RECEIVABLES_URL]);

    const table = await screen.findByRole('table', { name: 'Reconciliation with the ledger' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Account', 'Ledger', 'Aged items', 'Difference']);
    expect(cellTexts(rowOf(table, '1200'))).toEqual(['482.00', '482.00', '0.00']);
    expect(within(table).getByRole('link', { name: '1200' })).toHaveAttribute('href', '/records/account/1200');
    expect(screen.queryByText(/differ on/)).not.toBeInTheDocument();
  });

  it('a difference is shown and said, never hidden', async () => {
    const client = given();
    client.agedReport.mockResolvedValue(adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_DIFFERENCE_JSON)));
    renderReports([RECEIVABLES_URL]);

    const table = await screen.findByRole('table', { name: 'Reconciliation with the ledger' });

    expect(cellTexts(rowOf(table, '1200'))).toEqual(['532.00', '482.00', '50.00']);
    expect(screen.getByText('The ledger and the aged items differ on 1200 by 50.00.')).toBeInTheDocument();
  });

  it('in Estonian', async () => {
    const client = given();
    client.agedReport.mockResolvedValue(adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_DIFFERENCE_JSON)));
    renderReports([RECEIVABLES_URL], 'et');

    const table = await screen.findByRole('table', { name: 'Võrdlus pearaamatuga' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Konto', 'Pearaamat', 'Kirjed', 'Vahe']);
    expect(screen.getByText('Pearaamat ja kirjed erinevad kontol 1200 50,00 võrra.')).toBeInTheDocument();
  });
});

describe('RN43 bucket limits', () => {
  it('buckets in the address are sent and shown; the columns follow the answer', async () => {
    const client = given();
    client.agedReport.mockResolvedValue(adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_15_45_JSON)));
    renderReports([`${RECEIVABLES_URL}&buckets=15,45`]);

    const table = await screen.findByRole('table', { name: 'Aged receivables' });

    expect(client.agedReport.mock.calls[0]![1]).toEqual({ asOf: '2026-11-30', buckets: [15, 45] });
    expect(screen.getByLabelText('Bucket limits (days)')).toHaveValue('15,45');
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Customer', 'Not due', '1–15', '16–45', 'Over 45', 'Total']);
  });

  it('without buckets the field shows 30,60,90 and none are sent; a change runs with the new limits', async () => {
    const client = given();
    const { user } = renderReports([RECEIVABLES_URL]);
    await screen.findByRole('table', { name: 'Aged receivables' });
    const field = screen.getByLabelText('Bucket limits (days)');
    expect(field).toHaveValue('30,60,90');
    expect(client.agedReport.mock.calls[0]![1]).not.toHaveProperty('buckets', expect.anything());

    await user.clear(field);
    await user.type(field, '15,45');
    await user.click(screen.getByRole('button', { name: 'Run' }));

    await waitFor(() => expect(client.agedReport).toHaveBeenCalledTimes(2));
    expect(client.agedReport.mock.calls[1]![1]).toEqual({ asOf: '2026-11-30', buckets: [15, 45] });
  });

  it('the field in Estonian', async () => {
    given();
    renderReports([RECEIVABLES_URL], 'et');
    await screen.findByRole('table', { name: 'Nõuete vanuseline analüüs' });

    expect(screen.getByLabelText('Vahemike piirid (päevades)')).toHaveValue('30,60,90');
  });
});

describe('RN44 aged payables', () => {
  it('in Estonian: the vendor column, the vendor link, the amount and the payables control account', async () => {
    const client = given();
    renderReports(['/reports/aged/payables?asOf=2026-11-30'], 'et');

    const table = await screen.findByRole('table', { name: 'Võlgade vanuseline analüüs' });

    expect(client.agedReport.mock.calls[0]![0]).toBe('payables');
    expect(within(table).getAllByRole('columnheader')[0]!.textContent).toBe('Hankija');
    expect(within(table).getByRole('link', { name: 'Tarnija AS' })).toHaveAttribute('href', '/records/vendor/V');
    expect(cellTexts(rowOf(table, 'Tarnija AS'))).toEqual(['0,00', '600,00', '0,00', '0,00', '0,00', '600,00']);
    const reconciliation = screen.getByRole('table', { name: 'Võrdlus pearaamatuga' });
    expect(within(reconciliation).getByRole('link', { name: '2100' })).toHaveAttribute('href', '/records/account/2100');
  });

  it('in English the party column is Vendor', async () => {
    given();
    renderReports(['/reports/aged/payables?asOf=2026-11-30']);

    const table = await screen.findByRole('table', { name: 'Aged payables' });

    expect(within(table).getAllByRole('columnheader')[0]!.textContent).toBe('Vendor');
  });

  it('an unknown kind is not a report', async () => {
    const client = given();
    renderReports(['/reports/aged/everything?asOf=2026-11-30']);

    expect(await screen.findByText('This report does not exist.')).toBeInTheDocument();
    expect(client.agedReport).not.toHaveBeenCalled();
  });
});

describe('RN16 aged reports default to today', () => {
  afterEach(() => vi.useRealTimers());

  it('without asOf it asks for the company today and writes it to the address', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-04-15T10:00:00Z'));
    const client = given();
    renderReports(['/reports/aged/receivables']);

    await screen.findByRole('table', { name: 'Aged receivables' });

    expect(client.agedReport.mock.calls[0]![1]).toEqual({ asOf: '2026-04-15' });
  });
});
