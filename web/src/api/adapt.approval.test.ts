import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandResult } from '../contracts/types';
import { adaptResult, parseJsonExact } from './adapt';
import { HttpApiClient } from './http';

// #812: a command a policy rule holds for approval is not done. The execute answer then has `committed` false,
// `succeeded` true (the proposal would succeed), the proposal's steps (events, previewed numbers) and `policy` with
// `level` approval-required and the `approvalId` (docs/specs/slice-4/policy-engine.md decisions 5, 10, 12; PE19, PE30,
// PE57). Today the web adapter does not read `policy` and reports the command as committed. Wanted: `CommandResult`
// carries the approval id and does not say committed; numbers are previews (nothing was drawn, PE19).
//
// The member's name follows the issue ("CommandResult carries the approval id"): `approvalId`. The status a held result
// gets is the implementer's choice; these tests only require it is neither `committed` nor `refused`.

const COMPANY = '0d000000-0000-4000-8000-0000000000c1';
const APPROVAL = '5a1e0000-0000-4000-8000-000000000812';
const COMMAND_ID = '0c000000-0000-4000-8000-000000000812';

/** The proposal of a sales invoice, as the server's step carries it: the event, the entry, the previewed number. */
function invoiceStep(commandId = COMMAND_ID) {
  return {
    command: 'sales.post-invoice',
    commandId,
    succeeded: true,
    events: [{ stream: `sales.invoice/${COMPANY}:SI-1`, type: 'sales.invoice-posted', data: { number: 'SI-1', total: 434.0 } }],
    journalEntries: [
      {
        postingDate: '2026-11-05',
        documentNo: 'SI-1',
        currency: 'EUR',
        lines: [
          { account: '1200', amount: 434.0 },
          { account: '3000', amount: -434.0 },
        ],
      },
    ],
    numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }],
    errors: [],
    records: [],
    warnings: [],
  };
}

type Policy = {
  level: 'suggest-only' | 'approval-required' | 'auto-run-with-notice' | 'auto-run-silent';
  rule: string | null;
  policyVersion: number | null;
  consequenceClass: boolean;
  approvalId: string | null;
  noticeId: string | null;
  followUp?: null;
};

const held: Policy = { level: 'approval-required', rule: 'hold-invoices', policyVersion: 2, consequenceClass: false, approvalId: APPROVAL, noticeId: null, followUp: null };

/** The server's execute answer (the JSON text, read as the client reads it: decimals exact). */
function body(options: { committed: boolean; duplicate?: boolean; succeeded?: boolean; policy: Policy | null; mode?: string }) {
  const text = JSON.stringify({
    planId: '9a000000-0000-4000-8000-000000000812',
    mode: options.mode ?? 'execute',
    committed: options.committed,
    duplicate: options.duplicate ?? false,
    succeeded: options.succeeded ?? true,
    steps: [invoiceStep()],
    errors: [],
    warnings: [],
    policy: options.policy,
  });
  return parseJsonExact(text);
}

/** The approval id a result carries, whatever its declared type (the member is added by #812). */
const approvalIdOf = (result: CommandResult): unknown => (result as unknown as Record<string, unknown>)['approvalId'];

describe('#812 adaptResult: a command held for approval', () => {
  it('carries the approval id and is not reported as committed', () => {
    const result = adaptResult(body({ committed: false, policy: held }), 'committed', COMMAND_ID);

    expect(approvalIdOf(result), 'CommandResult must carry policy.approvalId').toBe(APPROVAL);
    expect(result.status, 'nothing was committed: the plan waits for a person').not.toBe('committed');
    expect(result.status, 'a held proposal is not a refusal either').not.toBe('refused');
    expect(result.errors).toEqual([]);
    expect(result.commandId).toBe(COMMAND_ID);
  });

  it('keeps the proposal, and its numbers are previews: nothing was drawn (PE19)', () => {
    const result = adaptResult(body({ committed: false, policy: held }), 'committed', COMMAND_ID);

    expect(result.events.map((e) => e.type)).toEqual(['sales.invoice-posted']);
    expect(result.numbers).toEqual([{ series: 'SI', number: 'SI-1', preview: true }]);
  });

  it('a retry of the held plan answers the same approval id and is still waiting (PE30)', () => {
    const first = adaptResult(body({ committed: false, policy: held }), 'committed', COMMAND_ID);
    const retry = adaptResult(body({ committed: false, duplicate: true, policy: held }), 'committed', COMMAND_ID);

    expect(approvalIdOf(retry)).toBe(APPROVAL);
    expect(retry.status).not.toBe('committed');
    expect(retry.status).toBe(first.status);
  });
});

describe('#812 adaptResult: what is not held stays as it was', () => {
  it('a commit with a notice (auto-run-with-notice) is committed and has no approval id', () => {
    const notice: Policy = { level: 'auto-run-with-notice', rule: 'tell-me', policyVersion: 2, consequenceClass: false, approvalId: null, noticeId: '6e000000-0000-4000-8000-000000000812' };
    const result = adaptResult(body({ committed: true, policy: notice }), 'committed', COMMAND_ID);

    expect(result.status).toBe('committed');
    expect(approvalIdOf(result) ?? null).toBeNull();
    expect(result.numbers[0]!.preview).toBe(false);
  });

  it('a commit without a policy decision is committed and has no approval id', () => {
    const result = adaptResult(body({ committed: true, policy: null }), 'committed', COMMAND_ID);

    expect(result.status).toBe('committed');
    expect(approvalIdOf(result) ?? null).toBeNull();
  });

  it('a suggest-only refusal stays a refusal with its error and no approval id', () => {
    const suggestOnly: Policy = { level: 'suggest-only', rule: 'agents-suggest', policyVersion: 2, consequenceClass: false, approvalId: null, noticeId: null };
    const refusal = parseJsonExact(
      JSON.stringify({
        planId: '9a000000-0000-4000-8000-000000000812',
        mode: 'execute',
        committed: false,
        duplicate: false,
        succeeded: false,
        steps: [],
        errors: [{ code: 'policy.suggest-only', message: 'Only a suggestion.', field: null, rule: 'agents-suggest', args: { command: 'sales.post-invoice' } }],
        warnings: [],
        policy: suggestOnly,
      }),
    );

    const result = adaptResult(refusal, 'committed', COMMAND_ID);

    expect(result.status).toBe('refused');
    expect(result.errors.map((e) => e.code)).toEqual(['policy.suggest-only']);
    expect(approvalIdOf(result) ?? null).toBeNull();
  });
});

describe('#812 HttpApiClient.execute: the held answer reaches the screens with its approval id', () => {
  const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');

  function client(answer: unknown) {
    const fetch = vi.fn(async (url: string, init: RequestInit) => {
      const path = new URL(url, 'http://localhost').pathname;
      if ((init.method ?? 'GET') === 'GET' && path === '/api/contracts') return new Response(uiMetadataText, { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (init.method === 'POST' && path === '/api/commands/currency.create') return new Response(JSON.stringify(answer), { status: 200, headers: { 'Content-Type': 'application/json' } });
      return new Response(JSON.stringify({ code: 'test.unexpected', message: `${init.method ?? 'GET'} ${path}` }), { status: 500 });
    });
    return new HttpApiClient({ baseUrl: '/api', getToken: async () => 'dev:admin@dev', fetch: fetch as unknown as typeof globalThis.fetch });
  }

  const currencyStep = {
    command: 'currency.create',
    commandId: COMMAND_ID,
    succeeded: true,
    events: [{ stream: `finance.currency/${COMPANY}:USD`, type: 'currency.created', data: { code: 'USD', name: 'US dollar', decimals: 2 } }],
    journalEntries: [],
    numbers: [],
    errors: [],
    records: [],
    warnings: [],
  };

  it('a 200 answer with committed false and policy.approvalId is not committed and carries the approval id', async () => {
    const api = client({ planId: '9a000000-0000-4000-8000-000000000812', mode: 'execute', committed: false, duplicate: false, succeeded: true, steps: [currencyStep], errors: [], warnings: [], policy: { ...held, rule: 'hold-currencies' } });

    const result = await api.execute('currency.create', { commandId: COMMAND_ID, code: 'USD', name: 'US dollar' }, COMPANY);

    expect(approvalIdOf(result)).toBe(APPROVAL);
    expect(result.status).not.toBe('committed');
    expect(result.status).not.toBe('refused');
  });

  it('control: the same answer committed (no policy) is committed', async () => {
    const api = client({ planId: '9a000000-0000-4000-8000-000000000812', mode: 'execute', committed: true, duplicate: false, succeeded: true, steps: [currencyStep], errors: [], warnings: [], policy: null });

    const result = await api.execute('currency.create', { commandId: COMMAND_ID, code: 'USD', name: 'US dollar' }, COMPANY);

    expect(result.status).toBe('committed');
    expect(approvalIdOf(result) ?? null).toBeNull();
  });
});
