import { HttpApiClient } from './http';
import { EXPLAIN_1200_CLOSING_JSON, READ_INSTANT, TB_MARCH_JSON } from '../test/reportFixtures';

// Review of #365 (minor 6), spec reports-and-navigation-ui RN20: over HTTP, a cell's query goes back to POST
// /reports/explain exactly as GET /reports/run/{code} sent it: the same keys in the same order and the same values,
// including a read instant with seven fraction digits (.NET's DateTimeOffset), which a Date round trip would cut.

const PRECISE = '2026-05-01T10:00:00.1234567+00:00';

describe('a cell query round trip over HTTP', () => {
  it('the posted query equals the raw JSON query: key set, order and the 7-digit knownAt', async () => {
    const tbJson = TB_MARCH_JSON.split(READ_INSTANT).join(PRECISE);
    const bodies = [tbJson, EXPLAIN_1200_CLOSING_JSON];
    const calls: { url: string; init: RequestInit }[] = [];
    const fetch = vi.fn(async (url: string, init: RequestInit) => {
      calls.push({ url, init });
      return new Response(bodies.shift()!, { status: 200, headers: { 'Content-Type': 'application/json' } });
    });
    const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });

    const tb = await api.runReport('TB', { from: '2026-03-01', to: '2026-03-31' }, 'co-7');
    const cell = tb.rows.find((r) => r.code === 'ACCOUNTS:1200')!.cells.find((c) => c.column === 'CLOSING')!;
    await api.explainReportCell(cell.query, 'co-7', 200);

    const raw = (JSON.parse(tbJson) as { rows: { code: string; cells: { column: string; query: Record<string, unknown> }[] }[] }).rows
      .find((r) => r.code === 'ACCOUNTS:1200')!
      .cells.find((c) => c.column === 'CLOSING')!.query;
    const posted = (JSON.parse(calls[1]!.init.body as string) as { query: Record<string, unknown> }).query;

    expect(posted).toEqual(raw);
    expect(Object.keys(posted)).toEqual(Object.keys(raw));
    expect(posted.knownAt).toBe(PRECISE);
    expect(calls[1]!.init.body as string).toContain(`"knownAt":"${PRECISE}"`);
  });
});
