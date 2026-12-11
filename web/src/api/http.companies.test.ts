import { HttpApiClient } from './http';

// docs/specs/company-archive.md section 6 (#699): the web app asks for the company list with includeArchived, so the
// switcher can show the archived ones in their own group (CA29, CA49), and keeps each row's `archived`.

function client(status: number, body: unknown) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  return { api, calls };
}

const rows = [
  { id: 'a', name: 'Alpha OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn', archived: true },
  { id: 'b', name: 'Beta AS', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn', archived: false },
];

describe('HttpApiClient.listCompanies asks for the archived companies too (company-archive section 6, CA29)', () => {
  it('GETs /companies with includeArchived=true, once, without a company header', async () => {
    const { api, calls } = client(200, rows);

    await api.listCompanies();

    expect(calls).toHaveLength(1);
    const url = new URL(calls[0]!.url, 'http://localhost');
    expect(url.pathname).toBe('/api/companies');
    expect(url.searchParams.get('includeArchived')).toBe('true');
    expect(calls[0]!.init.method ?? 'GET').toBe('GET');
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer tok');
    expect(headers['X-Company-Id']).toBeUndefined();
  });

  it('keeps each row\'s archived flag, true and false, so the switcher can split the list', async () => {
    const { api } = client(200, rows);

    const companies = await api.listCompanies();

    expect(companies.map((c) => [c.id, c.archived])).toEqual([
      ['a', true],
      ['b', false],
    ]);
  });
});
