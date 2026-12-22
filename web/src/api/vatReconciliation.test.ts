import { DISTINCT_FIGURES_JSON, KMD_NOV_DEC_JSON, KMD_OVER_THE_CAP_JSON } from '../test/vatReconciliationFixtures';
import { parseJsonExact } from './adapt';
import { ApiError, HttpApiClient } from './http';
import { ReportRequestError } from './reports';
import { adaptVatReconciliation } from './vatReconciliation';

// docs/specs/standard-reports.md section 5, increment G (#95): the web client of GET /vat/reconciliation/{returnCode}:
// amounts as the server's exact text, unknown figures as null, a verdict that is never assumed, and the busy server's
// Retry-After (SRE11, SRG7).

const adapt = (json: string) => adaptVatReconciliation(parseJsonExact(json));

describe('adaptVatReconciliation', () => {
  it('keeps every figure as the exact text the server wrote', () => {
    const report = adapt(DISTINCT_FIGURES_JSON);

    expect(report.periods[1]!.checks[0]).toEqual({
      code: 'output-vat',
      labels: { en: 'Output VAT (box 4)', et: 'Käibemaks (lahter 4)' },
      declared: '2201.5',
      filed: '2202.12',
      booked: '2203.13',
      ledger: '2204.145',
      boxDifference: '-1.25',
      ledgerDifference: '-3.26',
      allowance: '0.27',
      reconciles: false,
    });
    expect(report.totals).toEqual([{ code: 'output-vat', declared: '9301.31', filed: '9302.32', booked: '9303.33', ledger: '9304.34' }]);
    expect(report.accounts[0]).toMatchObject({
      accounts: ['2410', '2411'],
      opening: '-401.41',
      movement: '402.42',
      settlements: '-403.43',
      closing: '404.44',
      ledger: '405.45',
      taxDateDifference: '-406.46',
    });
  });

  it('keeps the range, the return, the periods and the warnings with their field and args', () => {
    const report = adapt(DISTINCT_FIGURES_JSON);

    expect(report).toMatchObject({ returnCode: 'KMD', from: '2026-11-01', to: '2026-12-31', reconciles: false });
    expect(report.returnLabels.et).toBe('Käibedeklaratsioon (KMD) koos lisaga INF');
    expect(report.periods.map((p) => [p.start, p.end, p.status, p.next])).toEqual([
      ['2026-11-01', '2026-11-30', 'amended', 'amend'],
      ['2026-12-01', '2026-12-31', 'filed', 'amend'],
    ]);
    expect(report.warnings.map((w) => [w.code, w.field, w.args?.periodStart])).toEqual([
      ['vat.amendment-pending', 'periods[0]', '2026-11-01'],
      ['vat.reconciliation-filed-differs', 'periods[1]', '2026-12-01'],
    ]);
  });

  it('an unknown figure stays null and never becomes 0', () => {
    const report = adapt(KMD_OVER_THE_CAP_JSON);

    expect(report.periods[1]!.checks[0]).toMatchObject({ filed: null, ledger: null, ledgerDifference: null, booked: '480.00' });
    expect(report.totals[0]!.ledger).toBeNull();
    expect(report.accounts[0]).toMatchObject({ opening: '0.00', movement: null, settlements: null, closing: '490.00', ledger: null, taxDateDifference: null });
  });

  it.each(['reconciles', 'periods', 'totals', 'accounts', 'warnings'])('refuses a body without %s, so no verdict or figure is assumed', (member) => {
    const body = parseJsonExact(KMD_NOV_DEC_JSON) as Record<string, unknown>;
    expect(adaptVatReconciliation({ ...body }).reconciles).toBe(false);
    delete body[member];

    expect(() => adaptVatReconciliation(body)).toThrow();
  });

  it('refuses a verdict that is not true or false', () => {
    const body = parseJsonExact(KMD_NOV_DEC_JSON) as Record<string, unknown>;
    expect(adaptVatReconciliation({ ...body }).reconciles).toBe(false);

    expect(() => adaptVatReconciliation({ ...body, reconciles: 'false' })).toThrow();
  });
});

function client(status: number, body: string, headers: Record<string, string> = {}) {
  const calls: { url: URL; init: RequestInit }[] = [];
  const fetch = async (url: string, init: RequestInit) => {
    calls.push({ url: new URL(url, 'http://localhost'), init });
    return new Response(body, { status, headers: { 'Content-Type': 'application/json', ...headers } });
  };
  return { calls, api: new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch }) };
}

const RANGE = { from: '2026-11-01', to: '2026-12-31' };

const failure = (status: number, body: string, headers?: Record<string, string>) =>
  client(status, body, headers)
    .api.vatReconciliation('KMD', RANGE, 'co-7')
    .then(
      () => {
        throw new Error('It was not refused.');
      },
      (e: unknown) => e,
    );

const refused = (code: string, field: string | null = null) => JSON.stringify({ errors: [{ code, message: code, field, rule: null, suggestion: null, args: null }] });

describe('HttpApiClient.vatReconciliation', () => {
  it('GETs the return over the range, with the company, the token and the signal', async () => {
    const { api, calls } = client(200, KMD_NOV_DEC_JSON);
    const abort = new AbortController();

    const report = await api.vatReconciliation('A/B', RANGE, 'co-7', abort.signal);

    expect(report.periods[0]!.checks[0]!.ledgerDifference).toBe('10.00');
    expect(calls).toHaveLength(1);
    expect(calls[0]!.url.pathname).toBe('/api/vat/reconciliation/A%2FB');
    expect(Object.fromEntries(calls[0]!.url.searchParams)).toEqual(RANGE);
    expect(calls[0]!.init.method ?? 'GET').toBe('GET');
    const headers = new Headers(calls[0]!.init.headers);
    expect(headers.get('X-Company-Id')).toBe('co-7');
    expect(headers.get('Authorization')).toBe('Bearer tok');
    expect(calls[0]!.init.signal).toBe(abort.signal);
  });

  it.each([
    [400, 'vat.reconciliation-range-too-long'],
    [403, 'auth.missing-scope'],
    [404, 'vat.return-unknown'],
  ])('a typed %i rejects with its status and errors', async (status, code) => {
    const error = await failure(status, refused(code));

    expect(error).toBeInstanceOf(ReportRequestError);
    expect(error).toMatchObject({ status, errors: [{ code }] });
  });

  it('a busy server: the typed error with the seconds of Retry-After', async () => {
    const error = await failure(503, refused('vat.reconciliation-busy'), { 'Retry-After': '10' });

    expect(error).toBeInstanceOf(ReportRequestError);
    expect(error).toMatchObject({ status: 503, errors: [{ code: 'vat.reconciliation-busy' }], retryAfterSeconds: 10 });
  });

  it.each([[undefined], ['Wed, 23 Dec 2026 10:00:00 GMT'], ['']])('a busy server whose Retry-After names no seconds (%s): the error without a time', async (header) => {
    const error = await failure(503, refused('vat.reconciliation-busy'), header === undefined ? {} : { 'Retry-After': header });

    expect(error).toBeInstanceOf(ReportRequestError);
    expect((error as ReportRequestError).errors[0]!.code).toBe('vat.reconciliation-busy');
    expect((error as ReportRequestError).retryAfterSeconds).toBeUndefined();
  });

  it('a server without the route (404 without a typed error) rejects with that status', async () => {
    const error = await failure(404, '');

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(404);
  });
});
