import { HttpApiClient } from './http';
import { adaptSystemModules, isSystemClient } from './system';
import { fakeClient } from '../test/fixtures';
import { SYSTEM_DE_JSON, SYSTEM_EE_JSON, SYSTEM_EE_NEEDS_CONFIRMATION_JSON, SYSTEM_EE_REFUSED_JSON } from '../test/systemFixtures';

// docs/specs/system-modules.md SM34 (#408): the System and modules client over `GET /system/modules` and the adapter of
// the server's JSON. The adapted answer keeps the server's order; a body that is not the record is refused.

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

describe('adaptSystemModules (SM34)', () => {
  it('keeps the core, the modules, the points and the packs in the server order', () => {
    const answer = adaptSystemModules(JSON.parse(SYSTEM_EE_JSON));

    expect(answer.core).toEqual({ version: '1.4.0', commit: '3f2a9c1', kernelSchemaVersion: 9, contractVersion: 'sha256:1595b36d17ce1239' });
    expect(answer.modules.map((m) => m.code)).toEqual(['finance', 'tax-returns', 'payments', 'bank', 'e-invoicing', 'localization.eu', 'localization.ee', 'identity', 'system']);
    const ee = answer.modules.find((m) => m.code === 'localization.ee')!;
    expect(ee).toMatchObject({ kind: 'localization', version: '2.3.0', title: { en: 'Localization EE', et: 'Lokaliseering EE' }, countryPacks: ['EE'] });
    expect(ee.provides.map((p) => p.point)).toEqual([
      'finance.setup-pack', 'finance.public-holidays', 'payments.reference', 'tax-returns.vat-return', 'tax-returns.filing-channel', 'e-invoicing.format',
    ]);
    expect(answer.extensionPoints.map((p) => [p.code, p.module])).toEqual([
      ['finance.setup-pack', 'finance'],
      ['finance.public-holidays', 'finance'],
      ['finance.exchange-rates', 'finance'],
      ['tax-returns.vat-return', 'tax-returns'],
      ['tax-returns.filing-channel', 'tax-returns'],
      ['payments.reference', 'payments'],
      ['bank.file-format', 'bank'],
      ['e-invoicing.format', 'e-invoicing'],
    ]);
    expect(answer.company!.country).toBe('EE');
    expect(answer.company!.localizations).toEqual(['localization.eu', 'localization.ee']);
    expect(answer.company!.packs.map((p) => [p.code, p.appliedVersion, p.latestVersion, p.updateAvailable, p.forCountry])).toEqual([
      ['EU', 1, 1, false, false],
      ['EE', 11, 11, false, true],
    ]);
    const einvoice = answer.company!.extensionPoints.find((p) => p.point === 'e-invoicing.format')!;
    expect(einvoice.status).toBe('provided');
    expect(einvoice.providers.map((p) => p.module)).toEqual(['localization.eu', 'localization.ee']);
  });

  it('keeps a null commit and a missing point with no providers', () => {
    const raw = JSON.parse(SYSTEM_DE_JSON) as { core: Record<string, unknown> };
    raw.core.commit = null;

    const answer = adaptSystemModules(raw);

    expect(answer.core.commit).toBeNull();
    expect(answer.company!.packs).toEqual([]);
    expect(answer.company!.extensionPoints.find((p) => p.point === 'tax-returns.vat-return')).toEqual({ point: 'tax-returns.vat-return', status: 'missing', providers: [] });
  });

  it('keeps a null company', () => {
    const raw = JSON.parse(SYSTEM_EE_JSON) as Record<string, unknown>;
    raw.company = null;

    expect(adaptSystemModules(raw).company).toBeNull();
  });

  it.each([
    ['without core', (r: Record<string, unknown>) => delete r.core],
    ['without modules', (r: Record<string, unknown>) => delete r.modules],
    ['with modules not a list', (r: Record<string, unknown>) => (r.modules = { finance: {} })],
  ])('refuses a body %s', (_, spoil) => {
    const raw = JSON.parse(SYSTEM_EE_JSON) as Record<string, unknown>;
    expect(adaptSystemModules(structuredClone(raw)).modules).toHaveLength(9); // control: the unspoilt body is read
    spoil(raw);

    expect(() => adaptSystemModules(raw)).toThrow();
  });

  it.each([[null], ['text'], [42], [[]]])('refuses %j', (raw: unknown) => {
    expect(adaptSystemModules(JSON.parse(SYSTEM_DE_JSON)).company!.country).toBe('DE'); // control: a record is read
    expect(() => adaptSystemModules(raw)).toThrow();
  });
});

describe('HttpApiClient.getSystemModules (SM34)', () => {
  it('GETs /system/modules with the company and the token and adapts the answer', async () => {
    const { api, calls } = client(200, SYSTEM_EE_JSON);

    const answer = await api.getSystemModules('co-7');

    expect(calls).toHaveLength(1);
    expect(calls[0]!.url).toBe('/api/system/modules');
    expect(calls[0]!.init?.method ?? 'GET').toBe('GET');
    expect(header(calls[0]!.init, 'X-Company-Id')).toBe('co-7');
    expect(header(calls[0]!.init, 'Authorization')).toBe('Bearer tok');
    expect(answer).toEqual(adaptSystemModules(JSON.parse(SYSTEM_EE_JSON)));
  });

  it('rejects a body that is not the record', async () => {
    await expect(client(200, SYSTEM_DE_JSON).api.getSystemModules('co-7')).resolves.toMatchObject({ company: { country: 'DE' } }); // control
    const { api } = client(200, { modules: [] });

    await expect(api.getSystemModules('co-7')).rejects.toThrow();
  });

  it('rejects a refused read', async () => {
    await expect(client(200, SYSTEM_EE_JSON).api.getSystemModules('co-7')).resolves.toMatchObject({ company: { country: 'EE' } }); // control
    const { api } = client(403, { errors: [{ code: 'auth.no-membership', message: 'No role in this company.' }] });

    await expect(api.getSystemModules('co-7')).rejects.toThrow();
  });
});

describe('isSystemClient (SM34)', () => {
  it('is true for the HTTP client and false for a client without the read', () => {
    expect(isSystemClient(client(200, SYSTEM_EE_JSON).api)).toBe(true);
    expect(isSystemClient(fakeClient())).toBe(false);
    expect(isSystemClient(null)).toBe(false);
  });
});

// docs/specs/auto-pack-updates.md §7 and AP61 (#505): each pack carries its status and the notice of its automatic update.
describe('adaptSystemModules: status and autoUpdate (AP61)', () => {
  it('keeps each pack\'s status and the notice as the server sent them', () => {
    const answer = adaptSystemModules(JSON.parse(SYSTEM_EE_NEEDS_CONFIRMATION_JSON));

    const [eu, ee] = answer.company!.packs;
    expect(eu).toMatchObject({ code: 'EU', status: 'up-to-date', updateAvailable: false, autoUpdate: null });
    expect(ee).toMatchObject({ code: 'EE', appliedVersion: 11, latestVersion: 17, status: 'needs-confirmation', updateAvailable: true });
    expect(ee!.autoUpdate).toEqual({
      fromVersion: 11,
      version: 17,
      added: [
        { command: 'number-series.define', label: { en: 'Define number series', et: 'Määra numbriseeria' }, count: 11 },
        { command: 'account.create', label: { en: 'Create G/L account', et: 'Loo pearaamatu konto' }, count: 10 },
        { command: 'inventory.set-posting-setup', label: { en: 'Set inventory posting setup', et: 'Määra varude konteerimine' }, count: 1 },
      ],
      heldCount: 2,
      refused: [],
      acknowledged: false,
    });
  });

  it('keeps the reasons of a refusal', () => {
    const ee = adaptSystemModules(JSON.parse(SYSTEM_EE_REFUSED_JSON)).company!.packs[1]!;

    expect(ee.status).toBe('update-refused');
    expect(ee.autoUpdate!.refused).toEqual([{ code: 'toy.blocked', field: 'no', rule: 'toy-blocked', stepKey: 'account:2000' }]);
  });

  it.each([
    ['an unknown status', (p: Record<string, unknown>) => (p.status = 'stale')],
    ['no status', (p: Record<string, unknown>) => delete p.status],
    ['a notice without heldCount', (p: Record<string, unknown>) => delete (p.autoUpdate as Record<string, unknown>).heldCount],
  ])('refuses a pack with %s', (_, spoil) => {
    const raw = JSON.parse(SYSTEM_EE_NEEDS_CONFIRMATION_JSON) as { company: { packs: Record<string, unknown>[] } };
    expect(adaptSystemModules(structuredClone(raw)).company!.packs).toHaveLength(2); // control
    spoil(raw.company.packs[1]!);

    expect(() => adaptSystemModules(raw)).toThrow();
  });
});
