import type { EffectStep } from '../approvals/compareEffects';
import { KEY_FIGURES_FULL } from './keyFiguresFixtures';

/*
 * A stand-in for the server behind the approval card (docs/specs/approval-review-card.md, increment A2; #116), at the level
 * of `fetch`: the real HttpApiClient talks to it, so a test says nothing of how the page asks. It answers as the kernel
 * does (policy-engine decisions 5-8, ADR 0001 point 6): `approval.approve` runs the stored commands once, keeps the answer
 * under its command id and repeats it with `duplicate`; any other id is then refused `approval.not-pending`. `commits`
 * counts how often a request's stored commands really ran.
 */

export const DEMO_ID = '0d000000-0000-4000-8000-000000000001';
export const R1 = 'aaaaaaaa-0000-4000-8000-000000000001';
export const INVOICE_COMMAND = 'cccccccc-0000-4000-8000-000000000001';
export const CUSTOMER_ID = '00000000-0000-4000-8000-0000000011c1';

export const AGENT = { kind: 'agent', id: 'agent-billing' } as const;
export const MARI = { kind: 'person', id: 'p-mari' } as const;
export const PEETER = { kind: 'person', id: 'p-peeter' } as const;
export const ANNE = { kind: 'person', id: 'p-anne' } as const;

const PRINCIPALS: Record<string, unknown> = {
  [MARI.id]: { id: MARI.id, kind: 'person', name: 'Mari Maasikas', email: 'mari@example.com', onBehalfOf: null },
  [PEETER.id]: { id: PEETER.id, kind: 'person', name: 'Peeter Pirn', email: 'peeter@example.com', onBehalfOf: null },
  [ANNE.id]: { id: ANNE.id, kind: 'person', name: 'Anne Aas', email: 'anne@example.com', onBehalfOf: null },
  [AGENT.id]: { id: AGENT.id, kind: 'agent', name: 'Billing agent', email: null, onBehalfOf: { id: MARI.id, kind: 'person', name: 'Mari Maasikas', email: 'mari@example.com', onBehalfOf: null } },
};

export interface ActorJson {
  kind: string;
  id: string;
}

export interface StoredCommand {
  command: string;
  commandId?: string;
  labels: { en: string; et: string };
  input: Record<string, unknown> | null;
  withheld: boolean;
  redacted: string[] | null;
}

/** A request as `GET /approvals/{approvalId}` answers it (ApprovalResponse), but for what depends on the caller. */
export interface RequestJson {
  id: string;
  status: 'pending' | 'approved' | 'rejected';
  labels: { en: string; et: string };
  openedAt: string | null;
  requestedBy: ActorJson;
  onBehalfOf: ActorJson | null;
  steps: StoredCommand[];
  followUps: StoredCommand[] | null;
  policy: { rule: string | null; policyVersion: number | null; consequenceClass: boolean; followUp: { command: string; commandId: string; followUpOf: string } | null };
  reason: string | null;
  sources: { kind: string; id: string; label: string | null }[];
  vouched: boolean;
  decidedBy: ActorJson | null;
  rejectionReason: string | null;
  note: string | null;
  /** Stored with the request (spec agent-journals decision 6): the person the agent acts for may approve it. No member of the answer. */
  ownPersonMayApprove?: boolean;
}

export const LABELS = {
  invoice: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
  createCustomer: { en: 'Create customer', et: 'Loo klient' },
  updateCustomer: { en: 'Update customer', et: 'Muuda klienti' },
  approve: { en: 'Approve', et: 'Kinnita' },
  journal: { en: 'Post general journal', et: 'Kirjenda pearaamatu kanne' },
  createVendor: { en: 'Create vendor', et: 'Loo hankija' },
};

export const stored = (command: string, labels: { en: string; et: string }, input: Record<string, unknown>, commandId: string = crypto.randomUUID()): StoredCommand => ({
  command,
  commandId,
  labels,
  input: { ...input, commandId },
  withheld: false,
  redacted: null,
});

/** R1: Billing agent asks for Mari to post an invoice of 100.00 and 24.00 VAT. */
export const r1 = (fields: Partial<RequestJson> = {}): RequestJson => ({
  id: R1,
  status: 'pending',
  labels: LABELS.invoice,
  openedAt: '2026-12-22T08:12:00Z',
  requestedBy: AGENT,
  onBehalfOf: MARI,
  steps: [
    stored(
      'sales.post-invoice',
      LABELS.invoice,
      {
        customerId: CUSTOMER_ID,
        postingDate: '2026-12-22',
        lines: [{ description: 'Monthly fee', quantity: 1, unitPrice: 100, productGroup: 'SERVICES', taxCategory: 'STANDARD', dimensions: null, shipmentNo: null, shipmentLineNo: null, supplyDate: null, personText: null }],
        documentDate: null,
        supplyDate: null,
        dueDate: null,
        currency: null,
        reference: null,
        quoteId: null,
        custom: null,
        issuedNo: null,
      },
      INVOICE_COMMAND,
    ),
  ],
  followUps: [],
  policy: { rule: 'agent-invoices', policyVersion: 1, consequenceClass: false, followUp: null },
  reason: 'Monthly fee for December',
  sources: [{ kind: 'customer', id: CUSTOMER_ID, label: 'Põhja Kohvik' }],
  vouched: false,
  decidedBy: null,
  rejectionReason: null,
  note: null,
  ...fields,
});

export const JOURNAL_COMMAND = 'cccccccc-0000-4000-8000-000000001105';

/** AJ1's request (docs/specs/agent-journals.md, #1105): Billing agent asks for Mari to post a general journal of 500.00. */
export const agentJournal = (fields: Partial<RequestJson> = {}): RequestJson =>
  r1({
    labels: LABELS.journal,
    steps: [
      stored(
        'journal.post',
        LABELS.journal,
        {
          postingDate: '2026-11-30',
          description: 'November rent accrual',
          lines: [
            { account: '4100', amount: 500, description: 'Office rent', dimensions: null },
            { account: '2000', amount: -500, description: 'Rent owed', dimensions: null },
          ],
          reverseOn: null,
        },
        JOURNAL_COMMAND,
      ),
    ],
    policy: { rule: 'consequence-class', policyVersion: null, consequenceClass: true, followUp: null },
    reason: 'The rent of November is not invoiced yet',
    sources: [],
    ownPersonMayApprove: true,
    ...fields,
  });

/** One step of an answer. */
export const effectStep = (fields: Partial<EffectStep> & { command: string }): EffectStep => ({
  commandId: crypto.randomUUID(),
  succeeded: true,
  events: [],
  records: [],
  journalEntries: [],
  numbers: [],
  warnings: [],
  errors: [],
  ...fields,
});

/** What posting R1's invoice does, with the number `no`. */
export function invoiceStep(no = 'SI-1', { dueDate = '2027-01-05', account = '1200', warnings = [] as Record<string, unknown>[] } = {}): EffectStep {
  return effectStep({
    command: 'sales.post-invoice',
    commandId: INVOICE_COMMAND,
    numbers: [{ series: 'SALES-INV', sequence: 1, value: no }],
    events: [
      {
        stream: `sales.invoice/${DEMO_ID}:${no}`,
        type: 'sales.invoice-posted',
        data: {
          no,
          customerId: CUSTOMER_ID,
          customerName: 'Põhja Kohvik OÜ',
          reference: null,
          postingDate: '2026-12-22',
          documentDate: '2026-12-22',
          vatDate: '2026-12-22',
          dueDate,
          currency: 'EUR',
          exchangeRate: 1,
          net: 100,
          tax: 24,
          total: 124,
          totalAccounting: 124,
          receivablesAccount: account,
          lines: [{ lineNo: 1, description: 'Monthly fee', quantity: 1, unitPrice: 100, amount: 100, productGroup: 'SERVICES', taxCategory: 'STANDARD', taxRate: 24, taxAmount: 24, taxDate: '2026-12-22', salesAccount: '3000' }],
        },
      },
    ],
    journalEntries: [
      {
        postingDate: '2026-12-22',
        documentNo: no,
        description: null,
        currency: 'EUR',
        lines: [
          { account, amount: 124, dimensions: {}, description: `${no} receivable`, accountName: 'Receivables' },
          { account: '3000', amount: -100, dimensions: {}, description: 'Monthly fee', accountName: 'Sales of services' },
          { account: '2410', amount: -24, dimensions: {}, description: null, accountName: 'VAT payable' },
        ],
      },
    ],
    warnings,
  });
}

/** What posting the journal of `agentJournal` does. */
export const journalStep = (): EffectStep =>
  effectStep({
    command: 'journal.post',
    commandId: JOURNAL_COMMAND,
    numbers: [{ series: 'GJ', sequence: 1, value: 'GJ-1' }],
    events: [
      {
        stream: `ledger.journal/${DEMO_ID}:GJ-1`,
        type: 'ledger.journal-posted',
        data: { no: 'GJ-1', postingDate: '2026-11-30', description: 'November rent accrual', lines: [{ account: '4100', amount: 500, description: 'Office rent', dimensions: null }, { account: '2000', amount: -500, description: 'Rent owed', dimensions: null }], reverseOn: null, recurringCode: null },
      },
    ],
    journalEntries: [
      {
        postingDate: '2026-11-30',
        documentNo: 'GJ-1',
        description: 'November rent accrual',
        currency: 'EUR',
        lines: [
          { account: '4100', amount: 500, dimensions: {}, description: 'Office rent', accountName: 'Other operating expenses' },
          { account: '2000', amount: -500, dimensions: {}, description: 'Rent owed', accountName: 'Short-term loans' },
        ],
      },
    ],
  });

export interface Refusal {
  status: number;
  errors: { code: string; message: string; field?: string | null; rule?: string | null; suggestion?: { command: string; reason: string } | null; args?: Record<string, string> | null }[];
}

export const refusal = (status: number, code: string, args?: Record<string, string>, suggestion?: { command: string; reason: string }): Refusal => ({
  status,
  errors: [{ code, message: `Server text of ${code}`, field: null, rule: null, suggestion: suggestion ?? null, args: args ?? null }],
});

/**
 * What the network does to the next POST that executes:
 * - `lost`: the server carries it out, and its answer never comes;
 * - `dropped`: it never reaches the server;
 * - `late`: no answer, and it reaches the server only when the test says so (`deliverLate`);
 * - `error`: a 500 before anything was carried out; `error-after`: a 500 although it was carried out.
 */
export type Fault = 'lost' | 'dropped' | 'late' | 'error' | 'error-after';

export interface Sent {
  method: string;
  path: string;
  body: Record<string, unknown> | null;
}

type Answer = { status: number; body: unknown };

const NO_ANSWER = () => new TypeError('Failed to fetch');

export class ApprovalCardServer {
  /** Who calls. */
  caller: ActorJson = PEETER;
  readonly requests = new Map<string, RequestJson>();
  /** Queue items that are no requests. */
  otherItems: unknown[] = [];
  /** The steps a request's stored commands answer on today's books (without the approval's own step). */
  effect: (approvalId: string) => EffectStep[] = () => [invoiceStep()];
  /** What `approval.approve` is refused with, simulated and executed; null when it may run. */
  refused: Refusal | null = null;
  /** The same, for the execution only (it changed between the two). */
  refusedOnExecute: Refusal | null = null;
  /** Whether the company needs a second person (spec second-person-setting). */
  secondPersonRequired = true;
  /** No request gets an answer. */
  offline = false;
  /** Reads of the request get no answer. */
  readsFail = false;
  /** The token is no longer accepted. */
  tokenExpired = false;
  /** Everything asked, in order. */
  readonly sent: Sent[] = [];
  /** The requests whose stored commands ran, once per run. */
  readonly commits: string[] = [];
  private readonly kept = new Map<string, { payload: string; answer: Record<string, unknown> }>();
  private readonly late: Sent[] = [];
  private readonly faults: Fault[] = [];
  private holds: { path: RegExp; released: Promise<void> }[] = [];

  constructor(...requests: RequestJson[]) {
    for (const request of requests.length > 0 ? requests : [r1()]) this.requests.set(request.id, request);
  }

  /** The next executed command meets this. */
  fault(fault: Fault): void {
    this.faults.push(fault);
  }

  /** The next request whose path matches waits until the returned function is called. */
  hold(path: RegExp): () => void {
    let release = () => {};
    const released = new Promise<void>((resolve) => (release = resolve));
    this.holds.push({ path, released });
    return release;
  }

  /** What was sent late reaches the server now. */
  deliverLate(): void {
    for (const sent of this.late.splice(0)) this.answer(sent);
  }

  request(id: string = R1): RequestJson {
    return this.requests.get(id)!;
  }

  /** Another person answers, from their own screen. */
  approveAs(actor: ActorJson, id: string = R1): void {
    if (this.request(id).status === 'pending') this.commit(actor, id, crypto.randomUUID());
  }

  rejectAs(actor: ActorJson, reason: string, note: string | null = null, id: string = R1): void {
    if (this.request(id).status === 'pending') Object.assign(this.request(id), { status: 'rejected', decidedBy: actor, rejectionReason: reason, note });
  }

  simulations = () => this.sent.filter((s) => s.path === '/commands/approval.approve/simulate');
  approvals = () => this.sent.filter((s) => s.path === '/commands/approval.approve');
  rejections = () => this.sent.filter((s) => s.path === '/commands/approval.reject');
  /** The ids `approval.approve` was sent with, simulated and executed. */
  approveIds = () => new Set([...this.simulations(), ...this.approvals()].map((s) => s.body?.commandId));

  readonly fetch: typeof fetch = async (input, init) => {
    const path = String(input);
    const sent: Sent = { method: init?.method ?? 'GET', path, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null };
    this.sent.push(sent);
    const hold = this.holds.find((h) => h.path.test(path));
    if (hold) {
      this.holds = this.holds.filter((h) => h !== hold);
      await hold.released;
    }
    if (this.offline || (this.readsFail && path.startsWith('/approvals/'))) throw NO_ANSWER();
    if (this.tokenExpired) return this.respond({ status: 401, body: { errors: [{ code: 'auth.unauthenticated', message: 'Sign in.' }] } });
    const executes = sent.method === 'POST' && path.startsWith('/commands/') && !path.endsWith('/simulate');
    const fault = executes ? this.faults.shift() : undefined;
    if (fault === 'dropped') throw NO_ANSWER();
    if (fault === 'late') {
      this.late.push(sent);
      throw NO_ANSWER();
    }
    if (fault === 'error') return this.respond({ status: 500, body: null });
    const company = new Headers(init?.headers).get('X-Company-Id');
    const answer = this.answer(sent, company);
    if (fault === 'lost') throw NO_ANSWER();
    if (fault === 'error-after') return this.respond({ status: 502, body: null });
    return this.respond(answer);
  };

  private respond({ status, body }: Answer): Response {
    return new Response(body === null ? '' : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  }

  private answer(sent: Sent, company: string | null = DEMO_ID): Answer {
    const { method, path, body } = sent;
    const notFound: Answer = { status: 404, body: { errors: refusal(404, 'approval.not-found').errors } };
    const read = /^\/approvals\/([^/?]+)$/.exec(path);
    if (method === 'GET' && read) {
      const request = company === DEMO_ID ? this.requests.get(decodeURIComponent(read[1]!)) : undefined;
      if (!request) return notFound;
      const { ownPersonMayApprove: _, ...answer } = request;
      return { status: 200, body: { ...answer, own: this.owns(request), ownMayApprove: this.ownMayApprove(request) } };
    }
    if (path.startsWith('/queue')) return { status: 200, body: this.queue() };
    if (path.startsWith('/home/key-figures')) {
      const waiting = [...this.requests.values()].filter((r) => r.status === 'pending').length;
      const work = [{ code: 'approvals', labels: { en: 'Waiting for approval', et: 'Ootab kinnitamist' }, count: waiting, more: false, link: { kind: 'queue', target: 'home', parameters: [] } }];
      const none = Object.fromEntries(Object.keys(KEY_FIGURES_FULL).map((key) => [key, null]));
      return { status: 200, body: { ...none, asOf: '2026-12-22', currency: 'EUR', work } };
    }
    const principal = /^\/principals\/([^/?]+)$/.exec(path);
    if (principal) return PRINCIPALS[principal[1]!] ? { status: 200, body: PRINCIPALS[principal[1]!] } : { status: 404, body: null };
    if (path === `/records/customer/${CUSTOMER_ID}`) {
      return { status: 200, body: { id: CUSTOMER_ID, entity: 'customer', stream: `sales.customer/${DEMO_ID}:${CUSTOMER_ID}`, version: 1, values: { name: 'Põhja Kohvik OÜ', paymentTermsDays: 14 } } };
    }
    if (method === 'POST' && path === '/commands/approval.approve/simulate') return this.approve(body!, true);
    if (method === 'POST' && path === '/commands/approval.approve') return this.approve(body!, false);
    if (method === 'POST' && path === '/commands/approval.reject/simulate') return this.reject(body!, true);
    if (method === 'POST' && path === '/commands/approval.reject') return this.reject(body!, false);
    return { status: 404, body: null };
  }

  private owns = (r: RequestJson) => [r.requestedBy.id, r.onBehalfOf?.id].includes(this.caller.id);

  /**
   * Spec agent-journals decision 6: it waits, the caller is the person the agent acts for, and the flag is stored. Spec
   * second-person-setting decision 9: it waits, it is the caller's own, a person, and the company needs no second one.
   */
  private ownMayApprove = (r: RequestJson) =>
    r.status === 'pending' &&
    ((r.onBehalfOf?.id === this.caller.id && r.ownPersonMayApprove === true) || (!this.secondPersonRequired && this.caller.kind === 'person' && this.owns(r)));

  private queue(): unknown[] {
    const waiting = [...this.requests.values()]
      .filter((r) => r.status === 'pending')
      .map((r) => ({ id: r.id, title: r.labels.en, command: r.steps[0]!.command, actor: { kind: r.requestedBy.kind, name: r.requestedBy.id }, createdAt: r.openedAt, status: 'waiting', kind: 'approval', labels: r.labels }));
    return [...waiting, ...this.otherItems];
  }

  private result(commandId: string, steps: EffectStep[], fields: Record<string, unknown>): Record<string, unknown> {
    return { planId: commandId, mode: 'execute', committed: false, duplicate: false, succeeded: true, steps, errors: [], warnings: steps.flatMap((s) => s.warnings), ...fields };
  }

  private refuse(commandId: string, command: string, { status, errors }: Refusal): Answer {
    if (status !== 422) return { status, body: { errors } };
    return { status, body: this.result(commandId, [effectStep({ command, commandId, succeeded: false, errors })], { succeeded: false, errors }) };
  }

  private own(approvalId: string, commandId: string, actor: ActorJson): EffectStep {
    return effectStep({ command: 'approval.approve', commandId, events: [{ stream: `approval/${DEMO_ID}:${approvalId}`, type: 'approval.approved', data: { approvalId, approver: actor } }] });
  }

  private commit(actor: ActorJson, approvalId: string, commandId: string): Record<string, unknown> {
    const steps = [this.own(approvalId, commandId, actor), ...this.effect(approvalId)];
    Object.assign(this.request(approvalId), { status: 'approved', decidedBy: actor });
    this.commits.push(approvalId);
    return this.result(commandId, steps, { committed: true });
  }

  /** What is kept under the id: the stored answer, or a refusal of an id used for something else. */
  private repeated(commandId: string, command: string, payload: string, simulate: boolean): Answer | null {
    const kept = this.kept.get(commandId);
    if (!kept) return null;
    if (kept.payload !== payload) return this.refuse(commandId, command, refusal(422, 'kernel.command-id-reused'));
    return { status: 200, body: { ...kept.answer, duplicate: true, ...(simulate ? { mode: 'simulate', committed: false } : {}) } };
  }

  private approve(body: Record<string, unknown>, simulate: boolean): Answer {
    const command = 'approval.approve';
    const [commandId, approvalId] = [String(body.commandId), String(body.approvalId)];
    const payload = JSON.stringify([command, approvalId]);
    const access = this.refused && this.refused.status !== 422 ? this.refused : null;
    if (access) return this.refuse(commandId, command, access);
    const repeated = this.repeated(commandId, command, payload, simulate);
    if (repeated) return repeated;
    const request = this.requests.get(approvalId);
    if (!request) return this.refuse(commandId, command, refusal(422, 'approval.not-found'));
    if (request.status !== 'pending') return this.refuse(commandId, command, refusal(422, 'approval.not-pending', { status: request.status }));
    if (this.owns(request) && !this.ownMayApprove(request)) return this.refuse(commandId, command, refusal(422, 'approval.self-approval'));
    const refused = this.refused ?? (simulate ? null : this.refusedOnExecute);
    if (refused) return this.refuse(commandId, command, refused);
    if (simulate) return { status: 200, body: this.result(commandId, [this.own(approvalId, commandId, this.caller), ...this.effect(approvalId)], { mode: 'simulate' }) };
    const answer = this.commit(this.caller, approvalId, commandId);
    this.kept.set(commandId, { payload, answer });
    return { status: 200, body: answer };
  }

  private reject(body: Record<string, unknown>, simulate: boolean): Answer {
    const command = 'approval.reject';
    const [commandId, approvalId] = [String(body.commandId), String(body.approvalId)];
    const note = typeof body.note === 'string' && body.note.trim() !== '' ? body.note : null;
    const payload = JSON.stringify([command, approvalId, body.reason, note]);
    const repeated = this.repeated(commandId, command, payload, simulate);
    if (repeated) return repeated;
    const request = this.requests.get(approvalId);
    if (!request) return this.refuse(commandId, command, refusal(422, 'approval.not-found'));
    const at = (code: string) => ({ ...refusal(422, code), errors: [{ ...refusal(422, code).errors[0]!, field: 'note' }] });
    if (body.reason === 'other' && note === null) return this.refuse(commandId, command, at('approval.note-required'));
    if (note !== null && note.length > 500) return this.refuse(commandId, command, at('approval.note-too-long'));
    if (request.status !== 'pending') return this.refuse(commandId, command, refusal(422, 'approval.not-pending', { status: request.status }));
    const answer = this.result(commandId, [effectStep({ command, commandId, events: [{ stream: `approval/${DEMO_ID}:${approvalId}`, type: 'approval.rejected', data: { approvalId, reason: body.reason, note } }] })], {});
    if (simulate) return { status: 200, body: { ...answer, mode: 'simulate' } };
    Object.assign(request, { status: 'rejected', decidedBy: this.caller, rejectionReason: body.reason, note });
    this.kept.set(commandId, { payload, answer: { ...answer, committed: true } });
    return { status: 200, body: { ...answer, committed: true } };
  }
}
