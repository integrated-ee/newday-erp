import { HttpApiClient } from './http';

// docs/specs/slice-1-hardening.md H13/H14 (#232): the server pages every list (100 rows by default) and
// names the next page in the header X-Next-After. The client must send `after` and read the header, or
// every list silently stops at 100 rows.

function client(responses: { body: unknown; next?: string }[]) {
  const calls: { url: string; init: RequestInit }[] = [];
  let i = 0;
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    const r = responses[Math.min(i++, responses.length - 1)]!;
    const headers = new Headers({ 'Content-Type': 'application/json' });
    if (r.next !== undefined) headers.set('X-Next-After', r.next);
    return new Response(JSON.stringify(r.body), { status: 200, headers });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  return { api, calls };
}

const parse = (url: string) => new URL(url, 'http://localhost');

describe('HttpApiClient.queryPage', () => {
  it('the first page: GET /queries/{name} with the filter and no "after"; the header becomes nextAfter', async () => {
    const { api, calls } = client([{ body: [{ id: 'SI-106', number: 'SI-106' }], next: 'c:SI-7' }]);
    const page = await api.queryPage('sales.invoice-list', 'co-1', { customerId: 'cust-1' });

    const url = parse(calls[0]!.url);
    expect(url.pathname).toBe('/api/queries/sales.invoice-list');
    expect(url.searchParams.get('customerId')).toBe('cust-1');
    expect(url.searchParams.has('after')).toBe(false);
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['X-Company-Id']).toBe('co-1');
    expect(headers.Authorization).toBe('Bearer tok');

    expect(page.rows).toEqual([{ id: 'SI-106', number: 'SI-106' }]);
    expect(page.nextAfter).toBe('c:SI-7');
  });

  it('the next page sends after = the cursor exactly (encoded), with the same filter', async () => {
    const cursor = 'v1:2026-11-05|SI-10&x=+/=';
    const { api, calls } = client([{ body: [{ id: 'SI-6' }] }]);
    await api.queryPage('sales.invoice-list', 'co-1', { customerId: 'cust-1' }, cursor);

    const url = parse(calls[0]!.url);
    expect(url.searchParams.get('after')).toBe(cursor);
    expect(url.searchParams.get('customerId')).toBe('cust-1');
    expect(url.searchParams.has('x'), 'the cursor must be encoded, not split into parameters').toBe(false);
  });

  it('the last page has no header: nextAfter is null', async () => {
    const { api } = client([{ body: [{ id: 'cust-101' }] }]);
    const page = await api.queryPage('customer.list', 'co-1', undefined, 'abc');
    expect(page.nextAfter).toBeNull();
    expect(page.rows).toHaveLength(1);
  });

  it('without a filter the URL carries only "after"', async () => {
    const { api, calls } = client([{ body: [] }]);
    await api.queryPage('customer.list', 'co-1', undefined, 'n:101');
    const url = parse(calls[0]!.url);
    expect(url.pathname).toBe('/api/queries/customer.list');
    expect([...url.searchParams.keys()].filter((k) => k !== 'limit')).toEqual(['after']);
  });
});

describe('HttpApiClient.queryPage: abort (spec list-usability LU65)', () => {
  it('passes the signal to fetch so a superseded list request is cancelled', async () => {
    const { api, calls } = client([{ body: [] }]);
    const controller = new AbortController();

    await (api as import('./client').ApiClient).queryPage('sales.invoice-list', 'co-1', { q: 'puit' }, undefined, controller.signal);

    const signal = calls[0]!.init.signal;
    expect(signal).toBeInstanceOf(AbortSignal);
    expect(signal!.aborted).toBe(false);
    controller.abort();
    expect(signal!.aborted).toBe(true);
  });
});
