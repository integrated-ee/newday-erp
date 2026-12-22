import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { ApiError } from '../api/http';
import type { VatReconciliationReport } from '../api/vatReconciliation';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import type { Session } from '../shell/session';
import { deferred } from '../test/fixtures';
import { currentLocation, linkTarget, READER_SCOPES, sessionWith, userWith } from '../test/reportPages';
import {
  DISTINCT_FIGURES_JSON,
  KMD_AMENDMENT_PENDING_JSON,
  KMD_FALSE_WITHOUT_REASON_JSON,
  KMD_FILED_DIFFERS_JSON,
  KMD_FROM_MID_NOVEMBER_JSON,
  KMD_NO_PERIOD_JSON,
  KMD_NOV_DEC_JSON,
  KMD_OVER_THE_CAP_JSON,
  KMD_RECONCILES_JSON,
  VD_NO_CHECKS_JSON,
} from '../test/vatReconciliationFixtures';
import { UNAVAILABLE, unavailableServer } from '../test/unavailableServer';
import { KMD_URL, occurrences, PATH, reconciliation, reconciliationClient, refusal, renderReconciliation, rowWith, serverText, tableTexts } from '../test/vatReconciliationPage';
import { captureDownloads } from '../test/vatReturnPages';

// docs/specs/standard-reports.md section 5, increment G (#95): the page /reports/vat-reconciliation (SR70-SR73, SR117 and
// the errata SRG2-SRG10). The page shows the server's figures and the server's verdict; when the verdict is not "reconciles" it
// says why and never looks like success.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(json: string = KMD_NOV_DEC_JSON, scopes: readonly string[] = READER_SCOPES) {
  const client = reconciliationClient(json);
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes);
  return client;
}

const NAME = { en: 'VAT reconciliation', et: 'Käibemaksu võrdlus' };
const ACCOUNTS = { en: 'Movement on the tax accounts', et: 'Liikumine maksukontodel' };
const CONFIRMED = { en: 'The return reconciles with the books.', et: 'Deklaratsioon klapib raamatupidamisega.' };
const NOT_CONFIRMED = { en: 'It is not confirmed that the return reconciles with the books.', et: 'Pole kinnitatud, et deklaratsioon klapib raamatupidamisega.' };

const mainTable = (locale: Locale = 'en') => screen.findByRole('table', { name: NAME[locale] });
const announced = () =>
  screen
    .queryAllByRole('status')
    .map((region) => region.textContent ?? '')
    .join(' ');

const run = () => screen.getByRole('button', { name: 'Run' });

describe('SR71 the figures of each period and in total', () => {
  it('asks once for the address’s return and range, for the company', async () => {
    const client = given();
    renderReconciliation([`${KMD_URL}&knownAt=2026-12-01T10:00:00Z&dimension=DEPT:ADMIN&foo=1`]);
    await mainTable();

    expect(screen.getByRole('heading', { level: 1, name: 'VAT reconciliation' })).toBeInTheDocument();
    expect(client.vatReconciliation).toHaveBeenCalledTimes(1);
    expect(client.vatReconciliation.mock.calls[0]!.slice(0, 3)).toEqual(['KMD', { from: '2026-11-01', to: '2026-12-31' }, 'demo']);
    expect(screen.getByLabelText('Return')).toHaveValue('KMD');
    expect(screen.getByLabelText('From')).toHaveValue('2026-11-01');
    expect(screen.getByLabelText('To')).toHaveValue('2026-12-31');
    expect(document.title).toBe('VAT reconciliation · New Day');
  });

  it('a row per period and check with its figures and mark, then the totals', async () => {
    given();
    renderReconciliation();

    expect(tableTexts(await mainTable())).toEqual([
      ['Period', 'Status', 'Check', 'Declared', 'Filed', 'Booked', 'Ledger', 'Box difference', 'Ledger difference', 'Allowance', 'Reconciles'],
      ['2026-11-01 – 2026-11-30', 'Filed', 'Output VAT (box 4)', '240.00', '240.00', '240.00', '250.00', '0.00', '10.00', '0.01', 'No'],
      ['2026-11-01 – 2026-11-30', 'Filed', 'Input VAT (box 5)', '120.00', '120.00', '120.00', '120.00', '0.00', '0.00', '0.01', 'Yes'],
      ['2026-12-01 – 2026-12-31', 'Open', 'Output VAT (box 4)', '480.00', '', '480.00', '480.00', '0.00', '0.00', '0.01', 'Yes'],
      ['2026-12-01 – 2026-12-31', 'Open', 'Input VAT (box 5)', '0.00', '', '0.00', '0.00', '0.00', '0.00', '0.00', 'Yes'],
      ['Total', '', 'Output VAT (box 4)', '720.00', '240.00', '720.00', '730.00', '', '', '', ''],
      ['Total', '', 'Input VAT (box 5)', '120.00', '120.00', '120.00', '120.00', '', '', '', ''],
    ]);
  });

  it('the accounts of each check: opening, movement, settlements, closing, ledger and tax date difference', async () => {
    given();
    renderReconciliation();

    expect(tableTexts(await screen.findByRole('table', { name: ACCOUNTS.en }))).toEqual([
      ['Check', 'Accounts', 'Opening balance', 'Movement', 'Settlements', 'Closing balance', 'Ledger', 'Tax date difference'],
      ['Output VAT (box 4)', '2410, 2411', '0.00', '730.00', '-240.00', '490.00', '730.00', '0.00'],
      ['Input VAT (box 5)', '1310', '0.00', '120.00', '-120.00', '0.00', '120.00', '0.00'],
    ]);
  });

  it('in Estonian: captions, names, dates and amounts', async () => {
    given(DISTINCT_FIGURES_JSON);
    renderReconciliation([KMD_URL], 'et');

    const table = await mainTable('et');
    expect(screen.getByRole('heading', { level: 1, name: 'Käibemaksu võrdlus' })).toBeInTheDocument();
    expect(screen.getByLabelText('Deklaratsioon')).toHaveValue('KMD');
    const rows = tableTexts(table);
    expect(rows[0]).toEqual([
      'Periood',
      'Olek',
      'Kontroll',
      'Deklareeritud',
      'Esitatud',
      'Kirjendatud dokumentidega',
      'Pearaamat',
      'Lahtrite vahe',
      'Pearaamatu vahe',
      'Lubatud vahe',
      'Klapib',
    ]);
    expect(rows[1]![0]).toBe('01.11.2026 – 30.11.2026');
    expect(rows[1]!.slice(2)).toEqual(['Käibemaks (lahter 4)', '1 101,01', '1 102,02', '1 103,03', '1 104,04', '-2,15', '1,16', '0,17', 'Ei']);
    expect(rows[3]!.slice(0, 7)).toEqual(['Kokku', '', 'Käibemaks (lahter 4)', '9 301,31', '9 302,32', '9 303,33', '9 304,34']);
    expect(tableTexts(screen.getByRole('table', { name: ACCOUNTS.et }))).toEqual([
      ['Kontroll', 'Kontod', 'Algsaldo', 'Liikumine', 'Tasaarveldused', 'Lõppsaldo', 'Pearaamat', 'Maksukuupäeva vahe'],
      ['Käibemaks (lahter 4)', '2410, 2411', '-401,41', '402,42', '-403,43', '404,44', '405,45', '-406,46'],
    ]);
  });

  it('shows the server’s figures only: each in its own column, padded, never rounded, and totals it did not add up', async () => {
    given(DISTINCT_FIGURES_JSON);
    renderReconciliation();

    const rows = tableTexts(await mainTable());
    expect(rows[1]!.slice(3)).toEqual(['1,101.01', '1,102.02', '1,103.03', '1,104.04', '-2.15', '1.16', '0.17', 'No']);
    expect(rows[2]!.slice(3)).toEqual(['2,201.50', '2,202.12', '2,203.13', '2,204.145', '-1.25', '-3.26', '0.27', 'No']);
    expect(rows[3]!.slice(3)).toEqual(['9,301.31', '9,302.32', '9,303.33', '9,304.34', '', '', '', '']);
  });
});

describe('SRG4 the verdict', () => {
  it.each(['en', 'et'] as const)('true: says so, with nothing to explain (%s)', async (locale) => {
    given(KMD_RECONCILES_JSON);
    renderReconciliation([KMD_URL], locale);
    await mainTable(locale);

    await waitFor(() => expect(announced()).toContain(CONFIRMED[locale]));
    expect(occurrences(NOT_CONFIRMED[locale])).toBe(0);
    expect(announced()).not.toMatch(/do not reconcile|ei klapi/);
  });

  it.each([
    ['en', 'Checks that do not reconcile: 1.'],
    ['et', 'Kontrolle, mis ei klapi: 1.'],
  ] as const)('a difference: not confirmed, and how many checks do not reconcile (%s)', async (locale, count) => {
    given();
    renderReconciliation([KMD_URL], locale);
    await mainTable(locale);

    await waitFor(() => expect(announced()).toContain(NOT_CONFIRMED[locale]));
    expect(announced()).toContain(count);
    expect(occurrences(CONFIRMED[locale])).toBe(0);
  });

  const reasons = [
    ['the ledger is over the cap (SR72)', KMD_OVER_THE_CAP_JSON, 'vat.reconciliation-unavailable'],
    ['the return has no checks', VD_NO_CHECKS_JSON, 'vat.reconciliation-no-checks'],
    ['no period starts in the range', KMD_NO_PERIOD_JSON, 'vat.reconciliation-no-period'],
  ] as const;

  it.each(reasons.flatMap(([why, json, code]) => (['en', 'et'] as const).map((locale) => [why, locale, json, code] as const)))(
    '%s: not confirmed, and the reason once (%s)',
    async (_why, locale, json, code) => {
      given(json);
      renderReconciliation([KMD_URL], locale);

      await waitFor(() => expect(announced()).toContain(NOT_CONFIRMED[locale]));
      await waitFor(() => expect(occurrences(serverText(code, locale))).toBe(1));
      expect(occurrences(CONFIRMED[locale])).toBe(0);
      // No row failed, so none is counted: the reason is the only explanation.
      expect(announced()).not.toMatch(/Checks that do not reconcile|Kontrolle, mis ei klapi/);
    },
  );

  it.each([
    ['late documents', 'en', KMD_AMENDMENT_PENDING_JSON, '1 document(s) posted after the KMD return for the period from 2026-11-01 was filed are not in an amendment yet.'],
    ['late documents', 'et', KMD_AMENDMENT_PENDING_JSON, '1 dokumenti, mis kirjendati pärast deklaratsiooni KMD esitamist perioodi kohta alates 01.11.2026, ei ole veel parandusdeklaratsioonis.'],
    ['a filed return that differs', 'en', KMD_FILED_DIFFERS_JSON, 'The KMD return filed for the period from 2026-11-01 differs from what the books declare now.'],
    ['a filed return that differs', 'et', KMD_FILED_DIFFERS_JSON, 'Perioodi kohta alates 01.11.2026 esitatud deklaratsioon KMD erineb sellest, mis raamatupidamise järgi praegu deklareeritaks.'],
  ] as const)('%s, though every check reconciles: not confirmed, the reason, and the period marked (%s)', async (_why, locale, json, text) => {
    given(json);
    renderReconciliation([KMD_URL], locale);
    const table = await mainTable(locale);

    await waitFor(() => expect(occurrences(text)).toBe(1));
    expect(announced()).toContain(NOT_CONFIRMED[locale]);
    expect(occurrences(CONFIRMED[locale])).toBe(0);
    const statuses = tableTexts(table).slice(1, 3).map((row) => row[1]);
    expect(statuses).toEqual(Array(2).fill(expect.stringMatching(locale === 'en' ? /^Filed\b.*Amendment due/ : /^Esitatud\b.*Vajab parandamist/)));
  });

  it('only the period a warning names is marked, and the reasons are above the figures', async () => {
    given(KMD_AMENDMENT_PENDING_JSON.replace('"field":"periods[0]"', '"field":"periods[7]"'));
    renderReconciliation();
    const table = await mainTable();

    const reason = await screen.findByText(/posted after the KMD return/);
    expect(reason.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(tableTexts(table)[1]![1]).toBe('Filed');
  });

  it('two reasons are both said, in the server’s order', async () => {
    given(DISTINCT_FIGURES_JSON);
    renderReconciliation();
    await mainTable();

    const first = await screen.findByText(/2 document\(s\) posted after the KMD return for the period from 2026-11-01/);
    const second = screen.getByText(/The KMD return filed for the period from 2026-12-01 differs/);
    expect(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(announced()).toContain('Checks that do not reconcile: 2.');
  });

  it('false for a reason the page does not know is still not success (SRG4b)', async () => {
    given(KMD_FALSE_WITHOUT_REASON_JSON);
    renderReconciliation();
    await mainTable();

    await waitFor(() => expect(announced()).toContain(NOT_CONFIRMED.en));
    expect(occurrences(CONFIRMED.en)).toBe(0);
  });
});

describe('SR72, SRG5 what was not compared', () => {
  it.each([
    ['en', 'Yes, without the ledger'],
    ['et', 'Jah, pearaamatuta'],
  ] as const)('over the cap the unknown figures are empty and no row says a plain yes (%s)', async (locale, mark) => {
    given(KMD_OVER_THE_CAP_JSON);
    renderReconciliation([KMD_URL], locale);

    const rows = tableTexts(await mainTable(locale));
    expect(rows).toHaveLength(7);
    for (const row of rows.slice(1, 5)) {
      expect([row[6], row[8]]).toEqual(['', '']);
      expect(row[10]).toBe(mark);
    }
    expect(rows.slice(5).map((row) => row[6])).toEqual(['', '']);
    const accounts = tableTexts(screen.getByRole('table', { name: ACCOUNTS[locale] }));
    const zero = locale === 'et' ? '0,00' : '0.00';
    expect(accounts[1]!.slice(2)).toEqual([zero, '', '', locale === 'et' ? '490,00' : '490.00', '', '']);
  });

  it('a return without checks: its periods with their status, no mark, no figures and no accounts', async () => {
    given(VD_NO_CHECKS_JSON);
    renderReconciliation([`${PATH}?returnCode=VD&from=2026-11-01&to=2026-12-31`]);

    const rows = tableTexts(await mainTable()).slice(1);
    expect(rows.map((row) => row.slice(0, 2))).toEqual([
      ['2026-11-01 – 2026-11-30', 'Open'],
      ['2026-12-01 – 2026-12-31', 'Open'],
    ]);
    expect(rows.flatMap((row) => row.slice(2)).filter((text) => text !== '')).toEqual([]);
    expect(screen.queryByRole('table', { name: ACCOUNTS.en })).not.toBeInTheDocument();
  });

  it('a range without a period: the reason, and no empty tables', async () => {
    given(KMD_NO_PERIOD_JSON);
    renderReconciliation([`${PATH}?returnCode=KMD&from=2026-11-10&to=2026-11-20`]);

    expect(await screen.findByText(serverText('vat.reconciliation-no-period', 'en'), { exact: false })).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });
});

describe('SR71, SRG6 from a figure to its period and entries', () => {
  it('a period links to its page, on each of its rows', async () => {
    given();
    renderReconciliation();
    const table = await mainTable();

    expect(within(table).getAllByRole('link', { name: '2026-11-01 – 2026-11-30' }).map((a) => a.getAttribute('href'))).toEqual(Array(2).fill('/vat-returns/KMD/2026-11-01'));
    expect(within(table).getAllByRole('link', { name: '2026-12-01 – 2026-12-31' }).map((a) => a.getAttribute('href'))).toEqual(Array(2).fill('/vat-returns/KMD/2026-12-01'));
  });

  it('a check’s accounts link to the G/L detail over the periods', async () => {
    given();
    renderReconciliation();
    const table = await screen.findByRole('table', { name: ACCOUNTS.en });

    expect(within(table).getAllByRole('link').map(linkTarget)).toEqual([
      { path: '/reports/gl-detail', query: { from: ['2026-11-01'], to: ['2026-12-31'], accounts: ['2410,2411'] } },
      { path: '/reports/gl-detail', query: { from: ['2026-11-01'], to: ['2026-12-31'], accounts: ['1310'] } },
    ]);
  });

  it('asked from the middle of a month, they link from the first period, whose opening balance is shown (SRG6b)', async () => {
    given(KMD_FROM_MID_NOVEMBER_JSON);
    renderReconciliation([`${PATH}?returnCode=KMD&from=2026-11-15&to=2026-12-31`]);
    const table = await screen.findByRole('table', { name: ACCOUNTS.en });

    expect(tableTexts(table)[1]![2]).toBe('10.00');
    expect(linkTarget(within(table).getByRole('link', { name: /2410/ })).query).toEqual({ from: ['2026-12-01'], to: ['2026-12-31'], accounts: ['2410,2411'] });
  });

  it('a ledger difference links to the entries of its accounts in its period; a zero is no link', async () => {
    given();
    renderReconciliation();
    const table = await mainTable();

    const difference = within(rowWith(table, 'Output VAT (box 4)', /^2026-11-01/)).getByRole('link', { name: /10\.00/ });
    expect(linkTarget(difference)).toEqual({ path: '/reports/gl-detail', query: { from: ['2026-11-01'], to: ['2026-11-30'], accounts: ['2410,2411'] } });
    expect(within(table).queryAllByRole('link', { name: /(^|\s)0\.00/ })).toEqual([]);
  });

  it('a box difference links to its period, and each period’s differences to their own', async () => {
    given(DISTINCT_FIGURES_JSON);
    renderReconciliation();
    const table = await mainTable();

    expect(within(table).getByRole('link', { name: /-2\.15/ })).toHaveAttribute('href', '/vat-returns/KMD/2026-11-01');
    expect(within(table).getByRole('link', { name: /-1\.25/ })).toHaveAttribute('href', '/vat-returns/KMD/2026-12-01');
    expect(linkTarget(within(table).getByRole('link', { name: /1\.16/ })).query).toMatchObject({ from: ['2026-11-01'], to: ['2026-11-30'] });
    expect(linkTarget(within(table).getByRole('link', { name: /-3\.26/ })).query).toMatchObject({ from: ['2026-12-01'], to: ['2026-12-31'] });
  });

  it('a warning about a period links to that period', async () => {
    given(DISTINCT_FIGURES_JSON);
    renderReconciliation();
    const table = await mainTable();

    const outside = (href: string) => screen.getAllByRole('link').filter((a) => !table.contains(a) && a.getAttribute('href') === href);
    await waitFor(() => expect(outside('/vat-returns/KMD/2026-11-01')).toHaveLength(1));
    expect(outside('/vat-returns/KMD/2026-12-01')).toHaveLength(1);
  });
});

describe('SRG2, SRG3 the parameters', () => {
  afterEach(() => vi.useRealTimers());

  it('offers the company’s returns by name, each once, the first one chosen; runs for the current month and writes the address', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-15T10:00:00Z'));
    const client = given();
    const { user } = renderReconciliation(['/', PATH]);
    await mainTable();

    const options = within(screen.getByLabelText('Return')).getAllByRole('option') as HTMLOptionElement[];
    expect(options.map((o) => [o.value, o.textContent])).toEqual([
      ['KMD', 'VAT return (KMD) with annex INF'],
      ['VD', 'EU sales list (VD)'],
    ]);
    expect(screen.getByLabelText('Return')).toHaveValue('KMD');
    expect(client.vatReconciliation.mock.calls.map((c) => c.slice(0, 2))).toEqual([['KMD', { from: '2026-11-01', to: '2026-11-30' }]]);
    await waitFor(() => expect(currentLocation().pathname + currentLocation().search).toBe(`${PATH}?returnCode=KMD&from=2026-11-01&to=2026-11-30`));

    await user.click(screen.getByRole('button', { name: 'Go back' }));
    await waitFor(() => expect(currentLocation().pathname).toBe('/'));
  });

  it('changing a field asks nothing; Run asks for exactly the new parameters and replaces the address', async () => {
    const client = given();
    const { user } = renderReconciliation(['/', KMD_URL]);
    await mainTable();
    await waitFor(() => expect(within(screen.getByLabelText('Return')).getAllByRole('option')).toHaveLength(2));

    await user.selectOptions(screen.getByLabelText('Return'), 'VD');
    fireEvent.change(screen.getByLabelText('From'), { target: { value: '2026-10-01' } });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-10-31' } });
    expect(client.vatReconciliation).toHaveBeenCalledTimes(1);

    await user.click(run());

    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(2));
    expect(client.vatReconciliation.mock.calls[1]!.slice(0, 3)).toEqual(['VD', { from: '2026-10-01', to: '2026-10-31' }, 'demo']);
    await waitFor(() => expect(currentLocation().pathname + currentLocation().search).toBe(`${PATH}?returnCode=VD&from=2026-10-01&to=2026-10-31`));
    await user.click(screen.getByRole('button', { name: 'Go back' }));
    await waitFor(() => expect(currentLocation().pathname).toBe('/'));
  });

  it('an empty date is refused where it stands and asks nothing', async () => {
    const client = given();
    const { user } = renderReconciliation();
    await mainTable();

    fireEvent.change(screen.getByLabelText('To'), { target: { value: '' } });
    await user.click(run());

    expect(await screen.findByRole('alert')).toHaveTextContent('Enter a valid date.');
    expect(screen.getByLabelText('To')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('To')).toHaveFocus();
    expect(client.vatReconciliation).toHaveBeenCalledTimes(1);
  });

  it('a complete address does not wait for the list of returns, and does not need it', async () => {
    const client = given();
    client.listTaxPeriods.mockRejectedValue(new ApiError('GET /vat/periods failed (500).', 500));
    renderReconciliation();

    expect(tableTexts(await mainTable())).toHaveLength(7);
    expect(screen.getByLabelText('Return')).toHaveValue('KMD');
  });

  it('without a return in the address and without the list: the failure, and nothing is asked', async () => {
    const client = given();
    client.listTaxPeriods.mockRejectedValue(new ApiError('GET /vat/periods failed (500).', 500));
    renderReconciliation([PATH]);

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the report.');
    expect(client.vatReconciliation).not.toHaveBeenCalled();
  });

  it.each(['en', 'et'] as const)('the same when the server cannot read right now: its reason, not only that it failed (%s)', async (locale) => {
    const client = given();
    const server = unavailableServer();
    client.listTaxPeriods.mockImplementation((...args) => server.listTaxPeriods(...args));
    renderReconciliation([PATH], locale);

    expect(await screen.findByRole('alert')).toHaveTextContent(UNAVAILABLE[locale]);
    expect(client.vatReconciliation).not.toHaveBeenCalled();
  });

  it.each([
    ['en', 'No tax periods to file.'],
    ['et', 'Esitamiseks pole maksuperioode.'],
  ] as const)('a company without tax periods is told so, and nothing is asked (%s)', async (locale, text) => {
    const client = given();
    client.listTaxPeriods.mockResolvedValue([]);
    renderReconciliation([PATH], locale);

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(client.vatReconciliation).not.toHaveBeenCalled();
    expect(occurrences(CONFIRMED[locale])).toBe(0);
  });
});

describe('SRG7 a busy server', () => {
  it.each([
    ['en', 'Try again in 10 seconds.', 'Run'],
    ['et', 'Proovi uuesti 10 sekundi pärast.', 'Käivita'],
  ] as const)('says it is busy and when to try again, keeps no figures, and Run asks again (%s)', async (locale, when, runName) => {
    const client = given();
    const { user } = renderReconciliation([KMD_URL], locale);
    await mainTable(locale);
    client.vatReconciliation.mockRejectedValueOnce(refusal(503, { code: 'vat.reconciliation-busy' }, 10));

    await user.click(screen.getByRole('button', { name: runName }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(serverText('vat.reconciliation-busy', locale));
    expect(alert).toHaveTextContent(when);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(occurrences(NOT_CONFIRMED[locale]) + occurrences(CONFIRMED[locale])).toBe(0);

    await user.click(screen.getByRole('button', { name: runName }));

    await mainTable(locale);
    expect(client.vatReconciliation).toHaveBeenCalledTimes(3);
    expect(client.vatReconciliation.mock.calls[2]!.slice(0, 2)).toEqual(['KMD', { from: '2026-11-01', to: '2026-12-31' }]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it.each(['en', 'et'] as const)('without a time it says the text’s own next step (%s)', async (locale) => {
    const client = given();
    client.vatReconciliation.mockRejectedValue(refusal(503, { code: 'vat.reconciliation-busy' }));
    renderReconciliation([KMD_URL], locale);

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(serverText('vat.reconciliation-busy', locale));
    expect(alert).toHaveTextContent(serverText('vat.reconciliation-busy', locale, 'nextStep'));
    expect(alert.textContent).not.toMatch(/undefined|NaN|\{/);
  });

  it('does not ask again by itself', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const client = given();
      client.vatReconciliation.mockRejectedValue(refusal(503, { code: 'vat.reconciliation-busy' }, 10));
      renderReconciliation();
      await screen.findByRole('alert');

      await vi.advanceTimersByTimeAsync(60_000);

      expect(client.vatReconciliation).toHaveBeenCalledTimes(1);
      expect(screen.getByRole('alert')).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('refusals', () => {
  it.each(['en', 'et'] as const)('without reporting.read nothing is asked and the page says so (%s)', async (locale) => {
    const client = given(KMD_NOV_DEC_JSON, ['customer.write', 'sales.post']);
    renderReconciliation([KMD_URL], locale);

    expect(await screen.findByText(locale === 'en' ? 'You do not have permission to read reports.' : 'Sul pole õigust aruandeid vaadata.')).toBeInTheDocument();
    expect(client.vatReconciliation).not.toHaveBeenCalled();
    expect(client.listTaxPeriods).not.toHaveBeenCalled();
    expect(client.listReports).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: /Run|Käivita/ })).not.toBeInTheDocument();
  });

  it('a 403 from the server shows the same text and no figures', async () => {
    const client = given();
    client.vatReconciliation.mockRejectedValue(refusal(403, { code: 'auth.missing-scope', rule: 'reporting.read' }));
    renderReconciliation();

    expect(await screen.findByText('You do not have permission to read reports.')).toBeInTheDocument();
    expect(screen.queryByText(/auth\.missing-scope/)).not.toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
  });

  it.each([
    ['en', 'The range has more than 24 periods.'],
    ['et', 'Vahemikus on rohkem kui 24 perioodi.'],
  ] as const)('a range that is too long: the refusal in the UI language, never the earlier figures (%s)', async (locale, text) => {
    const client = given();
    const { user } = renderReconciliation([KMD_URL], locale);
    await mainTable(locale);
    client.vatReconciliation.mockRejectedValueOnce(refusal(400, { code: 'vat.reconciliation-range-too-long', field: 'to', args: { max: '24' } }));

    fireEvent.change(screen.getByLabelText(locale === 'en' ? 'To' : 'Kuni'), { target: { value: '2029-12-31' } });
    await user.click(screen.getByRole('button', { name: locale === 'en' ? 'Run' : 'Käivita' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(text);
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(occurrences(NOT_CONFIRMED[locale])).toBe(0);
  });

  it('a server that fails: says the report could not be loaded, with no verdict', async () => {
    const client = given();
    client.vatReconciliation.mockRejectedValue(new ApiError('failed (500)', 500));
    renderReconciliation();

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the report.');
    expect(occurrences(CONFIRMED.en) + occurrences(NOT_CONFIRMED.en)).toBe(0);
  });

  it.each([
    ['en', 'This report does not exist.', 'Back to Reports'],
    ['et', 'Seda aruannet pole olemas.', 'Tagasi aruannete juurde'],
  ] as const)('SR73 without the tax-returns module the page says the report is not available (%s)', async (locale, text, back) => {
    const client = given();
    const missing = () => Promise.reject(new ApiError('failed (404)', 404));
    client.listTaxPeriods.mockImplementation(missing);
    client.vatReconciliation.mockImplementation(missing);
    client.listReports.mockResolvedValue([]);

    for (const address of [PATH, KMD_URL]) {
      const page = renderReconciliation([address], locale);
      expect(await screen.findByText(text), address).toBeInTheDocument();
      expect(screen.getByRole('link', { name: back })).toHaveAttribute('href', '/reports');
      page.unmount();
    }
  });

  it('a return the company is not offered is a refusal, not a missing report: another return can be chosen', async () => {
    const client = given();
    client.vatReconciliation.mockRejectedValueOnce(refusal(404, { code: 'vat.return-unknown', field: 'returnCode' }));
    const { user } = renderReconciliation([`${PATH}?returnCode=NOPE&from=2026-11-01&to=2026-12-31`]);

    expect(await screen.findByRole('alert')).toHaveTextContent(serverText('vat.return-unknown', 'en'));
    expect(screen.queryByText('This report does not exist.')).not.toBeInTheDocument();
    await waitFor(() => expect(within(screen.getByLabelText('Return')).getByRole('option', { name: 'VAT return (KMD) with annex INF' })).toBeInTheDocument());
    await user.selectOptions(screen.getByLabelText('Return'), 'KMD');
    await user.click(run());

    await mainTable();
    expect(client.vatReconciliation.mock.calls[1]![0]).toBe('KMD');
  });
});

describe('SRG8 a long read', () => {
  it.each([
    ['en', 'Loading…', 'Run', /Print|Download CSV/],
    ['et', 'Laadimine…', 'Käivita', /Prindi|Laadi alla CSV/],
  ] as const)('says it is loading and shows nothing of the earlier answer (%s)', async (locale, loading, runName, actions) => {
    const client = given(KMD_RECONCILES_JSON);
    const { user } = renderReconciliation([KMD_URL], locale);
    await mainTable(locale);
    const reading = deferred<VatReconciliationReport>();
    client.vatReconciliation.mockReturnValueOnce(reading.promise);

    await user.click(screen.getByRole('button', { name: runName }));

    await waitFor(() => expect(announced()).toContain(loading));
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    expect(occurrences(CONFIRMED[locale])).toBe(0);
    expect(screen.queryByRole('button', { name: actions })).not.toBeInTheDocument();

    reading.resolve(reconciliation(KMD_NOV_DEC_JSON));

    await mainTable(locale);
    expect(occurrences(loading)).toBe(0);
    await waitFor(() => expect(announced()).toContain(NOT_CONFIRMED[locale]));
  });

  it('leaving the page cancels it, without a failure', async () => {
    const client = given();
    client.vatReconciliation.mockReturnValue(new Promise(() => {}));
    const { user } = renderReconciliation(['/', KMD_URL]);
    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(1));
    const signal = client.vatReconciliation.mock.calls[0]![3]!;
    expect(signal.aborted).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Go back' }));

    await waitFor(() => expect(currentLocation().pathname).toBe('/'));
    expect(signal.aborted).toBe(true);
  });

  it('a new Run cancels it, and its late answer is not shown', async () => {
    const client = given(KMD_NOV_DEC_JSON);
    const late = deferred<VatReconciliationReport>();
    client.vatReconciliation.mockReturnValueOnce(late.promise);
    const { user } = renderReconciliation();
    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(1));

    await user.click(run());
    await mainTable();
    expect(client.vatReconciliation.mock.calls[0]![3]!.aborted).toBe(true);
    late.resolve(reconciliation(KMD_RECONCILES_JSON));
    await late.promise;
    await new Promise((r) => setTimeout(r, 0));

    expect(tableTexts(await mainTable())[1]![6]).toBe('250.00');
    expect(occurrences(CONFIRMED.en)).toBe(0);
  });

  it('a cancelled read that rejects shows no failure', async () => {
    const client = given();
    client.vatReconciliation.mockImplementationOnce(
      (_code, _range, _company, signal) => new Promise((_resolve, reject) => signal!.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')))),
    );
    const { user } = renderReconciliation();
    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(1));

    await user.click(run());

    await mainTable();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('keyboard, focus and screen reader names', () => {
  it('Tab goes from the return to the dates and Run', async () => {
    given();
    const { user } = renderReconciliation();
    await mainTable();
    const form = screen.getByRole('form', { name: 'Report parameters' });

    screen.getByLabelText('Return').focus();
    const reached = [];
    for (let i = 0; i < 3; i++) {
      await user.tab();
      reached.push(document.activeElement);
    }

    expect(reached).toEqual([screen.getByLabelText('From'), screen.getByLabelText('To'), run()]);
    expect(reached.every((element) => form.contains(element))).toBe(true);
  });

  it('Run by keyboard keeps the focus on Run, through the wait and with the answer', async () => {
    const client = given();
    const { user } = renderReconciliation();
    await mainTable();
    const reading = deferred<VatReconciliationReport>();
    client.vatReconciliation.mockReturnValueOnce(reading.promise);
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-11-30' } });
    run().focus();

    await user.keyboard('{Enter}');
    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(2));
    expect(run()).toHaveFocus();
    reading.resolve(reconciliation(KMD_NOV_DEC_JSON));
    await mainTable();

    expect(run()).toHaveFocus();
  });

  it('Enter in a date runs it and keeps the focus in that field', async () => {
    const client = given();
    const { user } = renderReconciliation();
    await mainTable();
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-11-30' } });

    await user.type(screen.getByLabelText('To'), '{Enter}');

    await waitFor(() => expect(client.vatReconciliation).toHaveBeenCalledTimes(2));
    expect(client.vatReconciliation.mock.calls[1]![1]).toEqual({ from: '2026-11-01', to: '2026-11-30' });
    await mainTable();
    expect(screen.getByLabelText('To')).toHaveFocus();
    expect(screen.getByLabelText('To')).toHaveValue('2026-11-30');
  });

  it('every figure has its column’s caption and its row’s period as headers', async () => {
    given();
    renderReconciliation();
    const table = await mainTable();

    expect(within(table).getAllByRole('columnheader')).toHaveLength(11);
    const bodyRows = within(table).getAllByRole('row').slice(1);
    expect(bodyRows.map((row) => within(row).getAllByRole('rowheader')[0]!.textContent?.trim())).toEqual([
      '2026-11-01 – 2026-11-30',
      '2026-11-01 – 2026-11-30',
      '2026-12-01 – 2026-12-31',
      '2026-12-01 – 2026-12-31',
      'Total',
      'Total',
    ]);
    const accounts = screen.getByRole('table', { name: ACCOUNTS.en });
    expect(within(accounts).getAllByRole('columnheader')).toHaveLength(8);
    expect(within(accounts).getAllByRole('rowheader').map((h) => h.textContent?.trim())).toEqual(['Output VAT (box 4)', 'Input VAT (box 5)']);
  });
});

describe('SR117, SRG10 print and CSV', () => {
  it.each([
    ['en', 'VAT return (KMD) with annex INF', '2026-11-01 – 2026-12-31'],
    ['et', 'Käibedeklaratsioon (KMD) koos lisaga INF', '01.11.2026 – 31.12.2026'],
  ] as const)('the page states the return and the range outside the form, which is not printed (%s)', async (locale, name, range) => {
    given();
    renderReconciliation([KMD_URL], locale);
    await mainTable(locale);

    const outsideTheForm = document.body.cloneNode(true) as HTMLElement;
    outsideTheForm.querySelectorAll('form').forEach((form) => form.remove());
    expect(outsideTheForm.textContent).toContain(name);
    expect(outsideTheForm.textContent).toContain(range);
  });

  it.each([
    ['en', 'Print'],
    ['et', 'Prindi'],
  ] as const)('Print prints (%s)', async (locale, name) => {
    given();
    const print = vi.spyOn(window, 'print').mockImplementation(() => {});
    try {
      const { user } = renderReconciliation([KMD_URL], locale);
      await mainTable(locale);

      await user.click(screen.getByRole('button', { name }));

      expect(print).toHaveBeenCalledTimes(1);
    } finally {
      print.mockRestore();
    }
  });

  it.each([
    ['en', 'Download CSV', '2026-11-01 – 2026-11-30,Filed,Output VAT (box 4),240.00,240.00,240.00,250.00,0.00,10.00,0.01,No'],
    ['et', 'Laadi alla CSV', '2026-11-01 – 2026-11-30;Esitatud;Käibemaks (lahter 4);240,00;240,00;240,00;250,00;0,00;10,00;0,01;Ei'],
  ] as const)('Download CSV saves the shown answer in the UI language, without asking again (%s)', async (locale, name, line) => {
    const client = given();
    const downloads = captureDownloads();
    try {
      const { user } = renderReconciliation([KMD_URL], locale);
      await mainTable(locale);

      await user.click(screen.getByRole('button', { name }));

      expect(downloads.saved.map((d) => d.name)).toEqual(['vat-reconciliation-KMD-2026-11-01-2026-12-31.csv']);
      expect(downloads.saved[0]!.blob.type).toMatch(/^text\/csv/);
      expect((await downloads.saved[0]!.blob.text()).split('\r\n')).toContain(line);
      expect(client.vatReconciliation).toHaveBeenCalledTimes(1);
    } finally {
      downloads.restore();
    }
  });

  it('the file is of the answer shown, not of dates typed since', async () => {
    given();
    const downloads = captureDownloads();
    try {
      const { user } = renderReconciliation();
      await mainTable();
      fireEvent.change(screen.getByLabelText('To'), { target: { value: '2027-03-31' } });

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));

      expect(downloads.saved.map((d) => d.name)).toEqual(['vat-reconciliation-KMD-2026-11-01-2026-12-31.csv']);
    } finally {
      downloads.restore();
    }
  });
});
