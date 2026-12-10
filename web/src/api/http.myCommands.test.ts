import { HttpApiClient } from './http';

// docs/specs/ui-permissions.md U65, U66 (#244): the web app reads what the person may run in a company from
// GET /me/commands, with the company header, and takes the names from `{ commands: [...] }`.

function client(status: number, body: unknown) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  return { api, calls };
}

describe('HttpApiClient.getMyCommands', () => {
  it('GETs /me/commands with the company and the token, and answers the names', async () => {
    const { api, calls } = client(200, { commands: ['customer.create', 'sales.post-invoice'] });

    const names = await api.getMyCommands('co-7');

    expect(names).toEqual(['customer.create', 'sales.post-invoice']);
    expect(calls).toHaveLength(1);
    const url = new URL(calls[0]!.url, 'http://localhost');
    expect(url.pathname).toBe('/api/me/commands');
    expect(calls[0]!.init.method ?? 'GET').toBe('GET');
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['X-Company-Id']).toBe('co-7');
    expect(headers.Authorization).toBe('Bearer tok');
  });

  it('keeps only text names', async () => {
    const { api } = client(200, { commands: ['sales.post-invoice', 7, null, 'customer.create'] });
    expect(await api.getMyCommands('co-7')).toEqual(['sales.post-invoice', 'customer.create']);
  });

  it('a failed read rejects (the session then falls back to the scope rule), never answers an empty list', async () => {
    const { api } = client(404, { code: 'mock.not-found', message: 'No route.' });
    await expect(api.getMyCommands('co-7')).rejects.toMatchObject({ status: 404 });
  });

  it('U81: a 503 rejects with its status, so the session can tell it from an older server', async () => {
    const { api } = client(503, { code: 'read.not-available', message: 'Unavailable.' });
    await expect(api.getMyCommands('co-7')).rejects.toMatchObject({ status: 503 });
  });
});
