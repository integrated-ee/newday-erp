import { parseJsonExact } from './adapt';
import { HttpApiClient } from './http';
import {
  adaptAgedReport,
  adaptCellExplanation,
  adaptGlDetailPage,
  adaptReportCatalog,
  adaptReportResult,
  isReportsClient,
  ReportRequestError,
  type ReportCellQuery,
} from './reports';
import {
  AGED_RECEIVABLES_JSON,
  CATALOG_JSON,
  EXPLAIN_1200_CLOSING_JSON,
  GL_MARCH_APRIL_JSON,
  IS_APRIL_JSON,
  OPT_MARCH_JSON,
  READ_INSTANT,
  TB_MARCH_JSON,
  tbQuery,
} from '../test/reportFixtures';

// docs/specs/reports-and-navigation-ui.md, Model (#365): the web app reads the reporting routes' JSON exactly. Amounts
// stay their exact text (money is decimal, never double: 2500.00 must not become 2500), sequences and positions stay
// text (longs), small integers become numbers, and a cell's query goes back to the server unchanged (RN20).

describe('adapting the report wire (exact decimals, RN12)', () => {
  it('a trial balance keeps every amount as exact text and every row in the server order', () => {
    const tb = adaptReportResult(parseJsonExact(TB_MARCH_JSON));

    expect(tb.code).toBe('TB');
    expect(tb.rows.map((r) => r.code)).toEqual(['ACCOUNTS:1000', 'ACCOUNTS:1200', 'ACCOUNTS:2100', 'ACCOUNTS:2410', 'ACCOUNTS:2900', 'ACCOUNTS:3000', 'ACCOUNTS:4000', 'ACCOUNTS']);
    expect(tb.rows[0]!.cells.map((c) => c.amount)).toEqual(['2500.00', '0.00', '0.00', '0.00', '2500.00']);
    expect(tb.rows[2]!.cells.map((c) => c.amount)).toEqual(['0.00', '0.00', '300.00', '-300.00', '-300.00']);
    expect(tb.journalPosition).toBe('5');
    expect(tb.definitionVersion).toBe('0');
    expect(tb.knownAt).toBe(READ_INSTANT);
    expect(tb.translations).toEqual([{ language: 'et', text: 'Proovibilanss' }]);
    expect(tb.columns.map((c) => c.translations[0]?.text)).toEqual(['Algsaldo', 'Deebet', 'Kreedit', 'Muutus', 'Lõppsaldo']);
    expect(tb.rows[0]).toMatchObject({ account: '1000', parent: 'ACCOUNTS', label: 'Bank', type: 'accounts', translations: [] });
    expect(tb.rows[7]).toMatchObject({ account: null, parent: null, label: 'Total' });
  });

  it('a result from an older server without translations reads them as empty lists', () => {
    const raw = parseJsonExact(TB_MARCH_JSON) as Record<string, unknown>;
    delete raw.translations;
    for (const c of raw.columns as Record<string, unknown>[]) delete c.translations;
    for (const r of raw.rows as Record<string, unknown>[]) delete r.translations;

    const tb = adaptReportResult(raw);

    expect(tb.translations).toEqual([]);
    expect(tb.columns.every((c) => Array.isArray(c.translations) && c.translations.length === 0)).toBe(true);
    expect(tb.rows.every((r) => Array.isArray(r.translations) && r.translations.length === 0)).toBe(true);
  });

  it('an empty formula cell stays null and a heading has no cells (RN13, RN14)', () => {
    const opt = adaptReportResult(parseJsonExact(OPT_MARCH_JSON));

    expect(opt.rows.find((r) => r.code === 'H1')).toMatchObject({ type: 'heading', cells: [] });
    expect(opt.rows.find((r) => r.code === 'RAW')!.cells[0]!.amount).toBeNull();
    expect(opt.rows.find((r) => r.code === 'NET')!.cells[0]!.amount).toBe('700.00');
  });

  it('a formula cell keeps its measure and operands (RN21)', () => {
    const is = adaptReportResult(parseJsonExact(IS_APRIL_JSON));
    const result = is.rows.find((r) => r.code === 'RESULT')!.cells.find((c) => c.column === 'YTD')!;

    expect(result.amount).toBe('-100.00');
    expect(result.query.measure).toBe('formula');
    expect(result.query.operands).toEqual([
      { row: 'INCOME', column: 'YTD' },
      { row: 'EXPENSES', column: 'YTD' },
    ]);
  });

  it('the catalogue: kinds, codes, names, translations and parameters (RN1)', () => {
    const catalog = adaptReportCatalog(parseJsonExact(CATALOG_JSON));

    expect(catalog.map((e) => `${e.kind}:${e.code ?? ''}:${e.parameters}`)).toEqual([
      'statement:TB:period',
      'statement:BS:as-of',
      'statement:IS:period',
      'gl-detail::period',
      'aged-receivables::as-of',
      'aged-payables::as-of',
      'vat-reconciliation::period',
      'statement:PL:period',
    ]);
    expect(catalog[3]!.code).toBeNull();
    expect(catalog[7]!.translations).toEqual([]);
  });

  it('a G/L detail page: amounts and balances exact, sequences as text, the line index a number', () => {
    const page = adaptGlDetailPage(parseJsonExact(GL_MARCH_APRIL_JSON));

    expect(page.accounts.map((a) => a.account)).toEqual(['1000', '1200']);
    expect(page.accounts[0]).toMatchObject({ name: 'Bank', opening: '2500.00', debit: '1240.00', credit: '800.00', closing: '2940.00' });
    expect(page.accounts[0]!.lines[1]).toEqual({ sequence: '5', index: 1, postingDate: '2026-04-15', documentNo: 'SAL-1', description: 'SAL-1', amount: '-800.00', balance: '2940.00', party: null, closing: false });
    expect(page.accounts[1]!.lines[0]!.party).toEqual({ kind: 'customer', id: 'C' });
    expect(page.next).toBeNull();
    expect(page.journalPosition).toBe('5');
  });

  it('an aged report: buckets with day bounds as numbers, amounts exact, items with their bucket index', () => {
    const aged = adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_JSON));

    expect(aged.kind).toBe('receivables');
    expect(aged.buckets.map((b) => [b.fromDays, b.toDays])).toEqual([[null, null], [1, 30], [31, 60], [61, 90], [91, null]]);
    expect(aged.parties[0]).toMatchObject({ name: 'Acme OÜ', party: { kind: 'customer', id: 'C' }, amounts: ['124.00', '234.00', '0.00', '0.00', '0.00'], total: '358.00' });
    expect(aged.parties[0]!.items[0]).toMatchObject({ documentNo: 'SI-1', daysOverdue: 11, bucket: 1, remainingAccounting: '234.00' });
    expect(aged.totals).toEqual(['124.00', '234.00', '0.00', '124.00', '0.00']);
    expect(aged.controlAccounts).toEqual([{ account: '1200', ledger: '482.00', aged: '482.00', difference: '0.00' }]);
  });

  it('an explanation: the amount, the account totals and the lines exact', () => {
    const explanation = adaptCellExplanation(parseJsonExact(EXPLAIN_1200_CLOSING_JSON));

    expect(explanation.amount).toBe('1240.00');
    expect(explanation.accounts).toEqual([{ account: '1200', name: 'Receivables', amount: '1240.00' }]);
    expect(explanation.lines).toEqual([{ sequence: '2', index: 0, postingDate: '2026-03-10', documentNo: 'INV-1', description: 'INV-1', account: '1200', amount: '1240.00', party: { kind: 'customer', id: 'C' }, closing: false }]);
    expect(explanation.truncated).toBe(false);
  });

  it('a body that is not a report is refused, never shown half-read', () => {
    expect(() => adaptReportResult({ code: 'TB' })).toThrow();
    expect(() => adaptGlDetailPage([])).toThrow();
    expect(() => adaptAgedReport(null)).toThrow();
  });
});

function client(status: number, body: string) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    return new Response(body, { status, headers: { 'Content-Type': 'application/json' } });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  const url = (i = 0) => new URL(calls[i]!.url, 'http://localhost');
  const headers = (i = 0) => new Headers(calls[i]!.init.headers as HeadersInit);
  return { api, calls, url, headers };
}

describe('HttpApiClient reports (the report routes, R81-R84)', () => {
  it('is a ReportsClient', () => {
    const { api } = client(200, '[]');
    expect(isReportsClient(api)).toBe(true);
    expect(isReportsClient({ runReport: () => null })).toBe(false);
  });

  it('GET /reports with the company and the token (RN3)', async () => {
    const { api, url, headers } = client(200, CATALOG_JSON);

    const catalog = await api.listReports('co-7');

    expect(catalog).toHaveLength(8);
    expect(url().pathname).toBe('/api/reports');
    expect(headers().get('X-Company-Id')).toBe('co-7');
    expect(headers().get('Authorization')).toBe('Bearer tok');
  });

  it('runs a report at /reports/run/{code} with from, to, knownAt and repeatable dimension, and reads amounts exactly', async () => {
    const { api, url, calls } = client(200, TB_MARCH_JSON);

    const tb = await api.runReport('TB', { from: '2026-03-01', to: '2026-03-31', knownAt: '2026-05-01T10:00:00Z', dimensions: [{ dimension: 'DEPT', value: 'ADMIN' }, { dimension: 'PROJ', value: 'P1' }] }, 'co-7');

    expect(url().pathname).toBe('/api/reports/run/TB');
    expect(url().searchParams.get('from')).toBe('2026-03-01');
    expect(url().searchParams.get('to')).toBe('2026-03-31');
    expect(url().searchParams.get('knownAt')).toBe('2026-05-01T10:00:00Z');
    expect(url().searchParams.getAll('dimension')).toEqual(['DEPT:ADMIN', 'PROJ:P1']);
    expect(calls[0]!.init.method ?? 'GET').toBe('GET');
    expect(tb.rows[0]!.cells[0]!.amount).toBe('2500.00');
  });

  it('an as-of statement sends no from; a code is path-encoded', async () => {
    const { api, url } = client(200, TB_MARCH_JSON);

    await api.runReport('A/B C', { to: '2026-04-30' }, 'co-7');

    expect(url().pathname).toBe('/api/reports/run/A%2FB%20C');
    expect(url().searchParams.has('from')).toBe(false);
    expect([...url().searchParams.keys()]).toEqual(['to']);
  });

  it('G/L detail with accounts, limit and the cursor', async () => {
    const { api, url } = client(200, GL_MARCH_APRIL_JSON);

    await api.glDetail({ from: '2026-03-01', to: '2026-04-30', accounts: '1000..1999', limit: 200, after: 'cursor-1' }, 'co-7');

    expect(url().pathname).toBe('/api/reports/gl-detail');
    expect(Object.fromEntries(url().searchParams)).toEqual({ from: '2026-03-01', to: '2026-04-30', accounts: '1000..1999', limit: '200', after: 'cursor-1' });
  });

  it('aged reports at /reports/aged/{kind} with asOf and comma-separated buckets', async () => {
    const { api, url } = client(200, AGED_RECEIVABLES_JSON);

    await api.agedReport('receivables', { asOf: '2026-11-30', buckets: [15, 45] }, 'co-7');

    expect(url().pathname).toBe('/api/reports/aged/receivables');
    expect(Object.fromEntries(url().searchParams)).toEqual({ asOf: '2026-11-30', buckets: '15,45' });
  });

  it('explain POSTs { query, maxLines } with the cell query exactly as the result carried it (RN20)', async () => {
    const { api, url, calls, headers } = client(200, EXPLAIN_1200_CLOSING_JSON);
    const query = tbQuery('ACCOUNTS:1200', 'CLOSING') as unknown as ReportCellQuery;

    const explanation = await api.explainReportCell(query, 'co-7', 200);

    expect(url().pathname).toBe('/api/reports/explain');
    expect(calls[0]!.init.method).toBe('POST');
    expect(headers().get('Content-Type')).toMatch(/application\/json/);
    expect(JSON.parse(calls[0]!.init.body as string)).toEqual({ query: tbQuery('ACCOUNTS:1200', 'CLOSING'), maxLines: 200 });
    expect(explanation.amount).toBe('1240.00');
  });

  it('a typed 400 rejects with ReportRequestError carrying the errors; 404 and 403 too (RN11, RN18)', async () => {
    const refusal = JSON.stringify({ errors: [{ code: 'report.period-invalid', message: "The period's start must not be after its end.", field: 'from', rule: null }] });
    await expect(client(400, refusal).api.runReport('TB', { from: '2026-04-01', to: '2026-03-31' }, 'co-7')).rejects.toSatisfy(
      (e: unknown) => e instanceof ReportRequestError && e.status === 400 && e.errors[0]!.code === 'report.period-invalid' && e.errors[0]!.field === 'from',
    );

    const notFound = JSON.stringify({ errors: [{ code: 'report.not-found', message: 'No report NOPE.', field: 'code' }] });
    await expect(client(404, notFound).api.runReport('NOPE', { to: '2026-03-31' }, 'co-7')).rejects.toMatchObject({ status: 404, errors: [{ code: 'report.not-found' }] });

    const forbidden = JSON.stringify({ errors: [{ code: 'auth.missing-scope', message: 'Reading reports needs the scope reporting.read.', field: null, rule: 'reporting.read' }] });
    await expect(client(403, forbidden).api.listReports('co-7')).rejects.toMatchObject({ status: 403, errors: [{ code: 'auth.missing-scope', rule: 'reporting.read' }] });
  });
});
