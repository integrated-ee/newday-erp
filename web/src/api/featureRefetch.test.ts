import type { ContractCatalog } from '../contracts/types';
import { HttpApiClient } from './http';

// Spec docs/specs/slice-4/feature-flags.md FF43: the tenant's contract view changes when a feature is switched, so the
// client refetches GET /contracts after a committed feature.* / release-ring.set command, and after a refusal
// feature.not-enabled (the view it holds is stale: another person switched the feature off). Nothing else refetches.

const command = (name: string) => ({
  name,
  module: name.split('.')[0],
  tool: name.replace(/[.-]/g, '_'),
  labels: { en: name },
  hints: {},
  schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' }, feature: { type: 'string' } } },
  fields: [{ path: 'feature', kind: 'text', required: false, nullable: true, labels: { en: 'Feature' }, hints: {} }],
});

const metadata = (names: string[], features: string[]) => ({
  version: `sha256:${names.length.toString().padStart(16, '0')}`,
  languages: ['en'],
  commands: names.map(command),
  events: [],
  features,
  releaseRing: 'general',
});

const before = metadata(['feature.enable', 'feature.disable', 'release-ring.set', 'preview.plain-note', 'toy.deposit'], []);
const after = metadata(['feature.enable', 'feature.disable', 'release-ring.set', 'preview.plain-note', 'toy.deposit', 'preview.note'], ['toy-preview']);

const committed = { committed: true, succeeded: true, steps: [], errors: [] };

function setup(answer: { status: number; body: unknown }) {
  const calls: string[] = [];
  let contracts = 0;
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push(`${init.method ?? 'GET'} ${url}`);
    if (url.endsWith('/contracts')) {
      contracts += 1;
      return new Response(JSON.stringify(contracts === 1 ? before : after), { status: 200 });
    }
    return new Response(JSON.stringify(answer.body), { status: answer.status });
  });
  const changed: ContractCatalog[] = [];
  const api = new HttpApiClient({
    baseUrl: '/api',
    getToken: async () => 'tok',
    fetch: fetch as unknown as typeof globalThis.fetch,
    onContractsChanged: (catalog) => changed.push(catalog),
  });
  return { api, calls, changed };
}

const payload = { commandId: '6f1c2b1e-0000-4000-8000-000000000001', feature: 'toy-preview' };

describe('HttpApiClient refetches the tenant contracts when features change (FF43)', () => {
  it.each(['feature.enable', 'feature.disable', 'release-ring.set'])('after %s commits it GETs /contracts again and hands the new catalog over', async (name) => {
    const { api, calls, changed } = setup({ status: 200, body: committed });
    await api.getContracts();

    const result = await api.execute(name, payload, 'co-1');

    expect(result.status).not.toBe('refused');
    expect(calls).toEqual(['GET /api/contracts', `POST /api/commands/${name}`, 'GET /api/contracts']);
    expect(changed).toHaveLength(1);
    expect(changed[0]!.commands.map((c) => c.name)).toContain('preview.note');
  });

  it('after a feature.not-enabled refusal of any command it refetches, so the stale command disappears', async () => {
    const { api, calls, changed } = setup({
      status: 403,
      body: { errors: [{ code: 'feature.not-enabled', message: 'Not on.', field: null, rule: 'feature-enabled', args: { feature: 'toy-beta', command: 'preview.plain-note' } }] },
    });
    await api.getContracts();

    const result = await api.execute('preview.plain-note', payload, 'co-1');

    expect(result.status).toBe('refused');
    expect(result.errors[0]!.code).toBe('feature.not-enabled');
    expect(calls.filter((c) => c === 'GET /api/contracts')).toHaveLength(2);
    expect(changed).toHaveLength(1);
  });

  it('the client itself uses the new catalog: a command only the new view has can run next', async () => {
    const { api } = setup({ status: 200, body: committed });
    await api.getContracts();
    await api.execute('feature.enable', payload, 'co-1');

    await expect(api.execute('preview.note', payload, 'co-1')).resolves.toMatchObject({ errors: [] });
  });

  it('an ordinary command that commits does not refetch', async () => {
    const { api, calls, changed } = setup({ status: 200, body: committed });
    await api.getContracts();

    await api.execute('toy.deposit', payload, 'co-1');

    expect(calls).toEqual(['GET /api/contracts', 'POST /api/commands/toy.deposit']);
    expect(changed).toHaveLength(0);
  });

  it('simulating feature.enable writes nothing, so it does not refetch', async () => {
    const { api, calls, changed } = setup({ status: 200, body: { committed: false, succeeded: true, steps: [], errors: [] } });
    await api.getContracts();

    await api.simulate('feature.enable', payload, 'co-1');

    expect(calls).toEqual(['GET /api/contracts', 'POST /api/commands/feature.enable/simulate']);
    expect(changed).toHaveLength(0);
  });

  it('a refused feature.enable (another code) changed nothing, so it does not refetch', async () => {
    const { api, calls, changed } = setup({
      status: 422,
      body: { errors: [{ code: 'feature.needs-person', message: 'Only a person.', field: null, rule: 'person-required' }] },
    });
    await api.getContracts();

    await api.execute('feature.enable', payload, 'co-1');

    expect(calls).toEqual(['GET /api/contracts', 'POST /api/commands/feature.enable']);
    expect(changed).toHaveLength(0);
  });
});
