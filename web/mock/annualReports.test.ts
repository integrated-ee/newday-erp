import { AR40, AR_ON, arGivens, arPreviewJson, arUnmapped, type ArWorld } from '../src/test/annualReportFixtures.ts';
import { MockServer } from './handlers.ts';

// The annual report's fixtures and mock (docs/specs/annual-report.md, Givens, AR1, AR30, AR41, AR42, AR65, AR68, AR72):
// they must answer the spec's own numbers, because the page tests and the e2e run trust them.

interface Amount {
  value: number;
}
interface Preview {
  statements: { lines: { code: string; current: Amount; prior: Amount | null }[] }[];
  errors: { code: string; args: Record<string, string> }[];
  file: { content: string; sha256: string } | null;
}

const read = (world: ArWorld) => JSON.parse(arPreviewJson(world)) as Preview;
const amounts = (preview: Preview, column: 'current' | 'prior') => Object.fromEntries(preview.statements.flatMap((s) => s.lines).map((l) => [l.code, l[column]?.value ?? null]));

describe('the T-AR fixtures', () => {
  it("answer AR1's amounts, with a file and no error", () => {
    const preview = read(arGivens());

    expect(amounts(preview, 'current')).toEqual({
      CASH: 2940, RECEIVABLES: 620, ASSETS: 3560, PAYABLES: 660, CAPITAL: 2500, RETAINED: 0, RESULT: 400, EQUITY: 2900, LIAB_EQ: 3560,
      REVENUE: 1500, OTHER_INCOME: 0, MATERIALS: -300, STAFF: -800, PROFIT: 400,
    });
    expect(preview.errors).toEqual([]);
    expect(preview.file).not.toBeNull();
  });

  it("answer AR30's one error and no file", () => {
    const preview = read(arUnmapped());

    expect(preview.errors.map((e) => [e.code, e.args])).toEqual([['annual-report.account-unmapped', { account: '1700', name: 'Equipment', amount: '100.00', column: 'current' }]]);
    expect([amounts(preview, 'current').CASH, amounts(preview, 'current').ASSETS]).toEqual([2840, 3460]);
    expect(preview.file).toBeNull();
  });

  it("answer AR41's prior column, and AR42's failed check", () => {
    const entered = read({ ...arGivens(), comparatives: { priorStart: '2025-01-01', amounts: AR40 } });
    expect(amounts(entered, 'prior')).toMatchObject({ CASH: 900, RECEIVABLES: 0, ASSETS: 900, PAYABLES: 200, EQUITY: 700, LIAB_EQ: 900, PROFIT: 100 });
    expect(entered.errors).toEqual([]);

    const unbalanced = read({ ...arGivens(), comparatives: { priorStart: '2025-01-01', amounts: { ...AR40, RETAINED: -200000 } } });
    expect(unbalanced.errors.map((e) => e.args)).toEqual([{ check: 'balance-sheet-balances', column: 'prior', left: '900.00', right: '800.00', difference: '100.00' }]);
    expect(unbalanced.file).toBeNull();
  });
});

describe('the annual report mock', () => {
  const headers = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo' };
  const REPORT = `/annual-reports/T-AR/2026-01-01`;

  it('maps the account, serves the file as text, files it once per command id and refuses an old hash', () => {
    const server = new MockServer();
    const get = (url: string) => server.handle({ method: 'GET', url, headers, body: '' });
    const post = (name: string, body: unknown) => server.handle({ method: 'POST', url: `/commands/${name}`, headers, body: JSON.stringify(body) });
    const preview = () => get(`${REPORT}?on=${AR_ON}`).body as Preview;
    expect(get(`${REPORT}/file?on=${AR_ON}`).status).toBe(400);

    expect(post('annual-report.set-mapping', { commandId: 'm-1', definition: 'T-AR', rows: [{ account: '1700', line: 'RECEIVABLES' }] }).status).toBe(200);
    const { file } = preview();
    const download = get(`${REPORT}/file?on=${AR_ON}`);
    expect(download.text).toBe(file!.content);
    expect(download.headers?.['Content-Disposition']).toBe('attachment; filename="t-TEST-0001-2026.xbrl"');

    const filing = { commandId: 'f-1', definition: 'T-AR', fiscalYearStart: '2026-01-01', on: AR_ON, expectedHash: file!.sha256 };
    expect(post('annual-report.record-filing/simulate', filing).status).toBe(200);
    expect(post('annual-report.record-filing', filing).status).toBe(200);
    expect(post('annual-report.record-filing', filing).status).toBe(200);
    server.handle({ method: 'POST', url: '/__annual-report/late-posting', headers, body: '' });
    const refused = post('annual-report.record-filing', { ...filing, commandId: 'f-2' });

    expect(refused.status).toBe(422);
    expect((refused.body as { errors: { code: string }[] }).errors.map((e) => e.code)).toEqual(['annual-report.file-changed']);
    const list = get('/annual-reports').body as { fiscalYears: { start: string; filings: unknown[] }[] };
    expect(list.fiscalYears.find((y) => y.start === '2026-01-01')!.filings).toEqual([{ definition: 'T-AR', filingNo: 1, on: AR_ON, sha256: file!.sha256 }]);
    expect(preview().file!.sha256).not.toBe(file!.sha256);
  });
});
