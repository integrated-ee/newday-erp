import { AR40, AR_FILE_NAME, AR_ON, arFile, arGivens, arListJson, arMappingJson, arNextFiling, arPreviewJson, arUnmapped } from '../test/annualReportFixtures';
import { parseJsonExact } from './adapt';
import { adaptAnnualReportList, adaptAnnualReportMapping, adaptAnnualReportPreview, annualReportFilePath, AnnualReportRequestError, isAnnualReportsClient, type AnnualReportsClient } from './annualReports';
import { ApiError, HttpApiClient } from './http';

// docs/specs/annual-report.md section 7 (#89): the annual report client over the hosted routes and the adapters of the
// server's JSON. Amounts stay exact decimal text; a leg goes back to explain exactly as it came (AR61).

function client(status: number, body: string) {
  const calls: { url: string; init: RequestInit | undefined }[] = [];
  const fetch = vi.fn(async (url: string, init?: RequestInit) => {
    calls.push({ url, init });
    return new Response(body, { status, headers: { 'Content-Type': 'application/json' } });
  });
  const api: unknown = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  if (!isAnnualReportsClient(api)) throw new Error('HttpApiClient must read annual reports.');
  return { api, calls };
}

const header = (init: RequestInit | undefined, name: string) => (init?.headers as Record<string, string> | undefined)?.[name];

describe('the adapters', () => {
  it('keeps the filings, their numbers and the latest hash of each year', () => {
    const world = arGivens();
    const filing = arNextFiling(world, AR_ON)!;
    world.filings.push(filing);

    const list = adaptAnnualReportList(parseJsonExact(arListJson(world)));

    expect(list.definitions).toEqual([{ code: 'T-AR', labels: { en: 'Test annual report', et: 'Test majandusaasta aruanne' }, versions: [{ validFrom: '2020-01-01', taxonomy: 'test-2020' }] }]);
    expect(list.fiscalYears.map((y) => [y.start, y.ended, y.filings.length, y.latestHash])).toEqual([
      ['2027-01-01', false, 0, null],
      ['2026-01-01', true, 1, filing.sha256],
      ['2025-01-01', true, 0, null],
    ]);
    expect(list.fiscalYears[1]!.filings).toEqual([{ definition: 'T-AR', filingNo: 1, on: AR_ON, sha256: filing.sha256 }]);
  });

  it('keeps exact amounts, legs, formulas, checks and the file', () => {
    const world = arGivens();
    world.comparatives = { priorStart: '2025-01-01', amounts: AR40 };

    const preview = adaptAnnualReportPreview(parseJsonExact(arPreviewJson(world)));

    const line = (code: string) => preview.statements.flatMap((s) => s.lines).find((l) => l.code === code)!;
    expect([line('CASH').current!.value, line('CASH').prior!.value, line('RETAINED').current!.value]).toEqual(['2940.00', '900.00', '0.00']);
    expect(line('CASH').current!.legs).toHaveLength(2);
    expect(line('CASH').current!.legs[1]).toMatchObject({ accounts: ['1000'], from: '2026-01-01', to: '2026-12-31', closingEntries: 'exclude', flipSign: false });
    expect([line('ASSETS').formula, line('CASH').formula]).toEqual(['CASH + RECEIVABLES', null]);
    expect(preview.checks).toEqual([
      { code: 'balance-sheet-balances', left: 'ASSETS', right: 'LIAB_EQ' },
      { code: 'result-matches', left: 'RESULT', right: 'PROFIT' },
    ]);
    expect(preview.file).toEqual({ ...arFile(world)! });
    expect(preview.file!.fileName).toBe(AR_FILE_NAME);
    expect(preview.priorYear).toEqual({ start: '2025-01-01', end: '2025-12-31', source: 'entered' });
  });

  it('keeps the errors with their arguments and next command, and no file', () => {
    const preview = adaptAnnualReportPreview(parseJsonExact(arPreviewJson(arUnmapped())));

    expect(preview.file).toBeNull();
    expect(preview.errors).toHaveLength(1);
    expect(preview.errors[0]).toMatchObject({ code: 'annual-report.account-unmapped', args: { account: '1700', amount: '100.00' }, suggestion: { command: 'annual-report.set-mapping' } });
    expect(preview.warnings.map((w) => w.code)).toEqual(['annual-report.no-comparatives', 'annual-report.year-not-closed']);
  });

  it('keeps every account of the mapping with its source and exact amount', () => {
    const world = arUnmapped();
    world.mapping = { '2950': 'CAPITAL' };

    const { accounts } = adaptAnnualReportMapping(parseJsonExact(arMappingJson(world)));

    const of = (no: string) => accounts.find((a) => a.account === no)!;
    expect(of('1700')).toMatchObject({ name: 'Equipment', line: null, source: 'none', current: '100.00', prior: null, unmappedWithAmount: true });
    expect(of('2950')).toMatchObject({ line: 'CAPITAL', source: 'company', companyLine: 'CAPITAL', unmappedWithAmount: false });
    expect(of('1000')).toMatchObject({ line: 'CASH', source: 'default', companyLine: null, current: '2840.00' });
  });
});

describe('HttpApiClient', () => {
  const reads: { name: string; url: string; body: string; read: (api: AnnualReportsClient) => Promise<unknown> }[] = [
    { name: 'the list', url: '/api/annual-reports', body: arListJson(arGivens()), read: (api) => api.listAnnualReports('demo') },
    { name: 'a report', url: '/api/annual-reports/T-AR/2026-01-01?on=2027-03-15', body: arPreviewJson(arGivens()), read: (api) => api.getAnnualReport('T-AR', '2026-01-01', '2027-03-15', 'demo') },
    { name: 'the mapping', url: '/api/annual-reports/T-AR/mapping?fiscalYearStart=2026-01-01', body: arMappingJson(arGivens()), read: (api) => api.getAnnualReportMapping('T-AR', '2026-01-01', 'demo') },
  ];

  it.each(reads)('reads $name in the company with the token', async ({ url, body, read }) => {
    const { api, calls } = client(200, body);

    await read(api);

    expect(calls.map((c) => c.url)).toEqual([url]);
    expect([header(calls[0]!.init, 'Authorization'), header(calls[0]!.init, 'X-Company-Id')]).toEqual(['Bearer tok', 'demo']);
  });

  it('rejects a refusal with its typed errors and status', async () => {
    const { api } = client(404, JSON.stringify({ errors: [{ code: 'annual-report.fiscal-year-not-found', message: 'No fiscal year.', field: 'fiscalYearStart', rule: 'fiscal-year-exists', args: { start: '2026-02-01' } }] }));

    const refused = await api.getAnnualReport('T-AR', '2026-02-01', AR_ON, 'demo').catch((e: unknown) => e);

    expect(refused).toBeInstanceOf(AnnualReportRequestError);
    expect(refused).toMatchObject({ status: 404, errors: [{ code: 'annual-report.fiscal-year-not-found', args: { start: '2026-02-01' } }] });
  });

  it.each(reads)('rejects a typed 503 with its reason, and any other 503 as a failed request: $name', async ({ read }) => {
    const typed = client(503, JSON.stringify({ errors: [{ code: 'read.not-available', message: 'Reading is not available on this server.', field: null, rule: 'kernel-installed' }] }));
    const untyped = client(503, 'Service Unavailable');

    const refused = await read(typed.api).catch((e: unknown) => e);
    const failed = await read(untyped.api).catch((e: unknown) => e);

    expect(refused).toBeInstanceOf(AnnualReportRequestError);
    expect(refused).toMatchObject({ status: 503, errors: [{ code: 'read.not-available' }] });
    expect(failed).toBeInstanceOf(ApiError);
  });

  it('names the download route with the filing date', () => {
    expect(annualReportFilePath('T-AR', '2026-01-01', '2027-03-15')).toBe('/annual-reports/T-AR/2026-01-01/file?on=2027-03-15');
  });
});
