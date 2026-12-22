import { HttpApiClient } from './http';

// #812, third review of #871 (minor 3): only the kernel's refusals are 422 (CommandGateway). Any other status with typed
// errors is a check the gateway made before the kernel looked at the command id: the client keeps that status on the
// refusal (`gatewayStatus`), so a lookup after a lost answer knows the refusal says nothing of what the id keeps. The
// kernel's own answers carry none.

const metadata = {
  version: 'sha256:0000000000000001',
  languages: ['en'],
  commands: [
    {
      name: 'probe.post',
      module: 'probe',
      tool: 'probe_post',
      labels: { en: 'Post it' },
      hints: {},
      schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' }, note: { type: 'string' } } },
      fields: [{ path: 'note', kind: 'text', required: true, nullable: false, labels: { en: 'Note' }, hints: {} }],
    },
  ],
  events: [],
};

function answering(status: number, body: unknown) {
  return new HttpApiClient({
    baseUrl: '/api',
    getToken: async () => 'tok',
    fetch: (async (url: string) =>
      new Response(JSON.stringify(String(url).endsWith('/contracts') ? metadata : body), { status: String(url).endsWith('/contracts') ? 200 : status })) as unknown as typeof fetch,
  });
}

const payload = { commandId: '6f1c2b1e-0000-4000-8000-000000000001', note: 'A' };
const refusedBy = (code: string) => ({ errors: [{ code, message: code, field: null, rule: code }] });

describe('#812 HttpApiClient keeps the status of a refusal before the kernel (third review of #871)', () => {
  it.each([
    [503, 'tenant.check-unavailable'],
    [403, 'auth.missing-scope'],
    [404, 'contract.unknown-command'],
    [400, 'contract.invalid'],
  ])('a %i with typed errors is refused, with that status', async (status, code) => {
    for (const run of ['simulate', 'execute'] as const) {
      const result = await answering(status, refusedBy(code))[run]('probe.post', payload, 'co-1');

      expect(result.status).toBe('refused');
      expect(result.errors.map((e) => e.code)).toEqual([code]);
      expect(result.gatewayStatus, run).toBe(status);
    }
  });

  it('a typed 503 with its error at the top of the body is refused with that status too', async () => {
    const result = await answering(503, { code: 'tenancy.check-unavailable', message: 'The identity store could not be read.' }).simulate('probe.post', payload, 'co-1');

    expect(result.status).toBe('refused');
    expect(result.gatewayStatus).toBe(503);
  });

  it('the kernel’s refusal (422) carries no gateway status', async () => {
    const body = { planId: payload.commandId, mode: 'execute', committed: false, succeeded: false, steps: [], ...refusedBy('kernel.command-id-reused'), warnings: [] };

    const result = await answering(422, body).execute('probe.post', payload, 'co-1');

    expect(result.status).toBe('refused');
    expect(result.errors.map((e) => e.code)).toEqual(['kernel.command-id-reused']);
    expect(result).not.toHaveProperty('gatewayStatus');
  });

  it('an answer that is not a refusal carries none', async () => {
    const body = { planId: payload.commandId, mode: 'simulate', committed: false, succeeded: true, steps: [], errors: [], warnings: [] };

    expect(await answering(200, body).simulate('probe.post', payload, 'co-1')).not.toHaveProperty('gatewayStatus');
  });
});
