import { parseJsonExact } from './adapt';
import { ApiError, HttpApiClient } from './http';
import { adaptTaxPeriodDetail, adaptTaxPeriodList, VatReturnsRequestError } from './vatReturns';
import { KMD_NOV_FILED_LATE_JSON, KMD_NOV_OPEN_JSON, KMD_NOVEMBER_PREVIEW_CONTENT, KMD_NOVEMBER_PREVIEW_HASH, PERIODS_JSON, VD_NOV_JSON } from '../test/vatReturnFixtures';

// docs/specs/vat-returns-web.md (#373), Model "Navigation and pages": the VatReturnsClient over the hosted routes and the
// adapters of the server's JSON (VR42 pins the member names on the server). Amounts stay exact decimal text.

function client(status: number, body: unknown) {
  const calls: { url: string; init: RequestInit | undefined }[] = [];
  const fetch = vi.fn(async (url: string, init?: RequestInit) => {
    calls.push({ url, init });
    return new Response(typeof body === 'string' ? body : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  return { api, calls };
}

function header(init: RequestInit | undefined, name: string): string | undefined {
  return (init?.headers as Record<string, string> | undefined)?.[name];
}

describe('adaptTaxPeriodList (VR50)', () => {
  it('keeps every row in the server order with its status, due date and last filing', () => {
    const rows = adaptTaxPeriodList(parseJsonExact(PERIODS_JSON));

    expect(rows.map((r) => [r.returnCode, r.start, r.end, r.dueDate, r.status, r.overdue])).toEqual([
      ['KMD', '2027-01-01', '2027-01-31', '2027-02-20', 'open', false],
      ['KMD', '2026-12-01', '2026-12-31', '2027-01-20', 'open', true],
      ['KMD', '2026-11-01', '2026-11-30', '2026-12-20', 'filed', false],
      ['VD', '2026-11-01', '2026-11-30', '2026-12-20', 'amended', false],
      ['KMD', '2026-10-01', '2026-10-31', '2026-11-20', 'filed', false],
    ]);
    expect(rows[2]!.lastFiling).toEqual({ filingNo: 1, kind: 'original', channel: 'manual', status: 'filed-by-hand', reference: null });
    expect(rows[2]!.lateDocuments).toBe(1);
    expect(rows[4]!.filingPending).toBe(true);
    expect(rows[0]!.returnLabels).toEqual({ en: 'VAT return (KMD) with annex INF', et: 'Käibedeklaratsioon (KMD) koos lisaga INF' });
  });
});

describe('adaptTaxPeriodDetail (VR52-VR61)', () => {
  it('keeps amounts as the exact text the server wrote, sources, the file and the layout', () => {
    const detail = adaptTaxPeriodDetail(parseJsonExact(KMD_NOV_OPEN_JSON));

    expect(detail.preview.next).toBe('file');
    const box1 = detail.preview.return.boxes[0]!;
    expect(box1).toEqual({
      code: '1',
      amount: '3700.00',
      sources: [
        { documentKind: 'purchase-invoice', documentNo: 'PI-3', amount: '200.00' },
        { documentKind: 'purchase-invoice', documentNo: 'PI-4', amount: '1000.00' },
        { documentKind: 'purchase-invoice', documentNo: 'PI-5', amount: '100.00' },
        { documentKind: 'sales-credit-memo', documentNo: 'SC-1', amount: '-350.00' },
        { documentKind: 'sales-invoice', documentNo: 'SI-1', amount: '350.00' },
        { documentKind: 'sales-invoice', documentNo: 'SI-2', amount: '1500.00' },
        { documentKind: 'sales-invoice', documentNo: 'SI-3', amount: '900.00' },
      ],
    });
    expect(detail.preview.return.boxes.find((b) => b.code === '13')!.amount).toBe('0.00');
    expect(detail.preview.file).toEqual({ fileName: 'KMD-12345678-2026-11.xml', mediaType: 'application/xml', content: KMD_NOVEMBER_PREVIEW_CONTENT, hash: KMD_NOVEMBER_PREVIEW_HASH });
    expect(detail.layout.boxes).toHaveLength(28);
    expect(detail.layout.boxes.find((b) => b.code === '4')!.formula![0]).toEqual({ box: '1', factor: '0.24' });
    expect(detail.layout.boxes.find((b) => b.code === '12')!.clamp).toBe('positive-part');
    expect(detail.preview.reconciliation[0]).toMatchObject({ code: 'output-vat', declared: '897.00', booked: '897.00', ledger: '897.00', reconciles: true, accounts: ['2410', '2411'] });
    expect(detail.preview.channels.map((c) => c.code)).toEqual(['manual', 'emta']);
    expect(detail.preview.return.annexes[0]!.rows[1]).toMatchObject({ documentNo: 'SI-2', rate: '24', base: '1500.00', codes: ['03'] });
  });

  it('keeps the filings with their files, the late documents and the difference', () => {
    const detail = adaptTaxPeriodDetail(parseJsonExact(KMD_NOV_FILED_LATE_JSON));

    expect(detail.status).toBe('filed');
    expect(detail.filings[0]).toMatchObject({ filingNo: 1, kind: 'original', channel: 'manual', status: 'filed-by-hand', reference: null, problems: [] });
    expect(detail.filings[0]!.file.fileName).toBe('KMD-12345678-2026-11.xml');
    expect(detail.lateDocuments).toEqual([{ kind: 'sales-invoice', no: 'SI-7' }]);
    expect(detail.preview.difference!.boxes[0]).toEqual({ code: '1', before: '3700.00', after: '4200.00', change: '500.00' });
    expect(detail.preview.difference!.annexes[0]!.added[0]).toMatchObject({ documentNo: 'SI-7', base: '500.00' });
  });

  it('keeps a per-party annex with its columns and buyer rows', () => {
    const detail = adaptTaxPeriodDetail(parseJsonExact(VD_NOV_JSON));

    expect(detail.layout.annexes[0]).toMatchObject({ code: 'VD-BUYERS', grouping: 'per-party' });
    expect(detail.layout.annexes[0]!.columns.map((c) => c.code)).toEqual(['GOODS', 'TRIANGULAR', 'SERVICES']);
    expect(detail.preview.return.annexes[0]!.partyRows).toEqual([
      {
        vatNumber: 'SE556677889901',
        partyName: 'Nordic Design AB',
        amounts: [
          { column: 'GOODS', amount: '1000.00', sources: [{ documentKind: 'sales-invoice', documentNo: 'SI-4', amount: '1000.00' }] },
          { column: 'TRIANGULAR', amount: '0.00', sources: [] },
          { column: 'SERVICES', amount: '300.00', sources: [{ documentKind: 'sales-invoice', documentNo: 'SI-4', amount: '300.00' }] },
        ],
      },
    ]);
  });
});

describe('HttpApiClient VAT returns routes', () => {
  it('GETs /vat/periods with the company and the token', async () => {
    const { api, calls } = client(200, PERIODS_JSON);

    const rows = await api.listTaxPeriods('co-7');

    expect(calls).toHaveLength(1);
    expect(calls[0]!.url).toBe('/api/vat/periods');
    expect(calls[0]!.init?.method).toBe('GET');
    expect(header(calls[0]!.init, 'X-Company-Id')).toBe('co-7');
    expect(header(calls[0]!.init, 'Authorization')).toBe('Bearer tok');
    expect(rows).toHaveLength(5);
  });

  it('GETs /vat/periods/{returnCode}/{periodStart} and keeps amounts exact', async () => {
    const { api, calls } = client(200, KMD_NOV_OPEN_JSON);

    const detail = await api.getTaxPeriod('KMD', '2026-11-01', 'co-7');

    expect(calls[0]!.url).toBe('/api/vat/periods/KMD/2026-11-01');
    expect(detail.preview.return.boxes[0]!.amount).toBe('3700.00');
    expect(detail.preview.return.boxes.find((b) => b.code === '5')!.amount).toBe('609.60');
  });

  it.each([
    [403, { errors: [{ code: 'auth.missing-scope', message: 'Missing scope reporting.read.', rule: 'reporting.read' }] }, 'auth.missing-scope'],
    [404, { errors: [{ code: 'vat.return-unknown', message: 'Unknown return.', field: 'returnCode' }] }, 'vat.return-unknown'],
    [400, { errors: [{ code: 'vat.period-start-invalid', message: 'Not a period start.', field: 'periodStart' }] }, 'vat.period-start-invalid'],
    [503, { errors: [{ code: 'read.not-available', message: 'Reading is not available on this server.', rule: 'kernel-installed' }] }, 'read.not-available'],
  ])('a %i rejects with VatReturnsRequestError carrying the status and the errors', async (status, body, code) => {
    const { api } = client(status, body);

    const failure = await api.getTaxPeriod('KMD', '2026-11-01', 'co-7').catch((e: unknown) => e);

    expect(failure).toBeInstanceOf(VatReturnsRequestError);
    expect((failure as VatReturnsRequestError).status).toBe(status);
    expect((failure as VatReturnsRequestError).errors.map((e) => e.code)).toEqual([code]);
  });

  it('a 503 without a reason is a failed read, not a refusal', async () => {
    const { api } = client(503, {});

    const failure = await api.listTaxPeriods('co-7').catch((e: unknown) => e);

    expect(failure).toBeInstanceOf(ApiError);
    expect((failure as ApiError).status).toBe(503);
  });
});
