// A small in-memory stand-in for the New Day server, for development and the Playwright tests.
// It is NOT the business logic: the real rules live in the C# modules. It answers the server's own
// commands (from contracts/ui-metadata.json) with the server's field names, error codes, events,
// journal lines and explain facts, and serves what the server lacks so far — companies, queue, views,
// record types and records, lists and lookups — so the whole UI can be tried without a server.

import { addDecimals, compareDecimals, multiplyDecimals, roundDecimal } from '../src/format/decimal.ts';
import type { Company } from '../src/api/client.ts';
import type { CommandResult, EventSummary, JournalLine, QueryMeta, TypedError } from '../src/contracts/types.ts';
import { approvalAnswer, approvedStep, isOwn, stepAnswer, titleOf, type StepAnswer, type Waiting } from './approvals.ts';
import {
  COMMAND_NAMES,
  COMPANIES,
  CONTRACTS_BODY,
  DEV_USERS,
  FIRST_OPEN_DATE,
  GENERAL_POSTING_SETUP,
  POSTING_GROUPS,
  PRODUCT_GROUPS,
  TAX_CATEGORIES,
  VENDOR_POSTING_GROUPS,
  VIEWS,
  permittedCommands,
  scopeOf,
  seedAccounts,
  seedCurrencies,
  seedCustomers,
  seedPurchaseInvoices,
  seedQueue,
  seedSchedules,
  seedVendors,
  type MockAccount,
  type MockCurrency,
  type MockCustomer,
  type MockPurchaseInvoice,
  type MockSchedule,
  type MockVendor,
} from './data.ts';
import { keyFiguresResponse } from './keyFigures.ts';
import { AnnualReportMock } from './annualReports.ts';
import { reportResponse } from './reports.ts';
import { vatReturnsResponse } from './vatReturns.ts';
import { ProductionMock } from './production.ts';
import { InvoiceDraftsMock } from './invoiceDrafts.ts';
import { SalesOrdersMock } from './salesOrders.ts';
import { PlanningMock } from './planning.ts';
import { eePackEvents, eePackNeedsAttention, MOCK_EE_LATEST, seedEePacks, systemModulesResponse } from './systemModules.ts';

export interface MockRequest {
  method: string;
  /** Path after /api, with query string. */
  url: string;
  headers: Record<string, string | undefined>;
  body: string;
}

export interface MockResponse {
  status: number;
  body: unknown;
  /** A body that is not JSON (a downloaded file), sent as it is instead of `body`. */
  text?: string;
  headers?: Record<string, string>;
}

type Payload = Record<string, unknown>;
type ActorRef = { id: string; kind: 'person' | 'agent' | 'plugin' | 'system' };
type Party = { kind: string; id: string };

interface Fact {
  code: string;
  label: string;
  value: string;
  source: string | null;
}

interface InvoiceLine {
  description: string;
  quantity: string;
  unitPrice: string;
  productGroup: string;
  taxCategory: string;
  amount: string;
}

interface Invoice {
  id: string;
  companyId: string;
  no: string;
  customerId: string;
  customerName: string;
  postingDate: string;
  dueDate: string;
  currency: string;
  reference: string;
  lines: InvoiceLine[];
  net: string;
  tax: string;
  total: string;
  status: 'posted' | 'credited';
  /** The credit memo that credited it (spec ui-polish U15). */
  creditMemoNo?: string;
}

interface CreditMemo {
  id: string;
  companyId: string;
  no: string;
  invoiceId: string;
  invoiceNo: string;
  customerId: string;
  customerName: string;
  postingDate: string;
  net: string;
  tax: string;
  total: string;
  /** Why the invoice was credited (spec ui-polish U13); null when none. */
  reason: string | null;
}

/** A posted journal line: signed amount (debit positive), as the kernel keeps it. */
interface LedgerLine {
  account: string;
  /** The account's name when the line was posted (null without an account record); the server keeps numbers only. */
  accountName: string | null;
  amount: string;
  currency: string;
  description: string;
  party: Party | null;
  facts: Fact[];
}

interface LedgerEntry {
  sequence: number;
  companyId: string;
  postingDate: string;
  documentNo: string;
  description: string | null;
  commandId: string;
  lines: LedgerLine[];
}

/** A recurring journal template line as the server keeps it (JournalLineInput): signed amount, debit positive. */
interface TemplateLine {
  account: string;
  amount: string;
  description: string | null;
  dimensions: { dimension: string; value: string }[] | null;
}

/** A recurring journal template (spec recurring-journal-ui; the server's RecurringJournalState). */
interface MockTemplate {
  companyId: string;
  code: string;
  description: string;
  lines: TemplateLine[];
  reverseNextDay: boolean;
}

/** A posted general journal (the server's JournalState). */
interface MockJournal {
  companyId: string;
  no: string;
  postingDate: string;
  description: string;
  lines: TemplateLine[];
  reverseOn: string | null;
  reversedOn: string | null;
  recurringCode: string | null;
}

interface Audit {
  commandId: string;
  command: string;
  planId: string;
  actor: ActorRef;
  onBehalfOf: ActorRef | null;
  committedAt: string;
  reason: string | null;
  sources: { kind: string; id: string; contentHash: string | null; label: string | null }[];
  events: { stream: string; version: number; type: string }[];
  /** The command's warnings as decided at commit (spec command-warnings decision 3); absent for seeded audits. */
  warnings?: TypedError[];
}

interface Change {
  stream: string;
  fromVersion: number;
  toVersion: number;
  commandId: string | null;
  command: string | null;
  actor: ActorRef | null;
  onBehalfOf: ActorRef | null;
  reason: string | null;
  at: string;
  events: string[];
  before: Record<string, unknown> | null;
  after: Record<string, unknown>;
  fields: { field: string; before: string | null; after: string | null }[];
  /** The stored warnings of the change's command; absent for seeded changes (none). */
  warnings?: TypedError[];
}

/** What a command would write; written only when it commits. */
interface Outcome {
  result: CommandResult;
  apply?: () => void;
  /** Journal entries (without sequence) and record changes, for the ledger, audit and history. */
  entries?: Omit<LedgerEntry, 'sequence' | 'commandId' | 'companyId'>[];
  changes?: { stream: string; type: string; before: Record<string, unknown> | null; after: Record<string, unknown> }[];
  /** Events in order with their streams, for the audit's event references. */
  events?: EventSummary[];
}

const str = (v: unknown) => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : '');

/** The autonomy ladder, most restrictive first (docs/specs/slice-4/policy-engine.md decision 5). */
const POLICY_LEVELS = ['suggest-only', 'approval-required', 'auto-run-with-notice', 'auto-run-silent'] as const;
type PolicyLevel = (typeof POLICY_LEVELS)[number];

/** A rule of a company's policy as policy.update sets it (decision 1), without what the mock does not imitate. */
interface PolicyRule {
  code: string;
  actorKind: string;
  command: string;
  level: PolicyLevel;
}

/** The policy decision of an answer held for approval (PE57). */
type HeldPolicy = { level: 'approval-required'; rule: string; policyVersion: number; consequenceClass: false; approvalId: string; noticeId: null; followUp: null };

/** The server's answer to a plan, and to a command held for approval (PE57): its wire form, as the web adapter reads it. */
interface PlanAnswer {
  planId: string;
  mode: 'simulate' | 'execute';
  committed: boolean;
  duplicate: boolean;
  succeeded: boolean;
  steps: StepAnswer[];
  errors: TypedError[];
  warnings: TypedError[];
  policy: HeldPolicy | null;
}

/**
 * A command or plan a policy rule holds for a person's approval (policy-engine decision 5): what it runs when approved,
 * who asked (they may not approve it themselves, decision 13), and the answer a retry gets while it waits.
 */
interface Held extends Waiting {
  companyId: string;
  /** The plan's id; a single command's is its command id. */
  planId: string;
  /** The steps as the kernel compares them (see `stepsKey`): a retry under the plan id with other commands is a reused id. */
  key: string;
  answer: PlanAnswer;
}

/** Who calls: a seeded person, or the agent they let work for them. */
interface MockUser {
  email: string;
  name: string;
  scopes: readonly string[];
  agentOf?: string;
}

/** The queue's agent sends commands too, as `dev:intake`, for the accountant and with their scopes (#116). */
const INTAKE: MockUser = { email: 'intake', name: 'Intake', scopes: DEV_USERS.find((u) => u.email === 'accountant@dev')?.scopes ?? [], agentOf: 'accountant@dev' };

const actorOf = ({ email, agentOf }: MockUser): ActorRef => ({ id: email, kind: agentOf === undefined ? 'person' : 'agent' });

/**
 * A command as the kernel compares it under its command id (KernelIdempotency: the company, the command and its
 * payload): the payload without its provenance (the reason beside it), keys in order.
 */
function fingerprintOf(companyId: string, command: string, payload: Payload): string {
  const { provenance: _omitted, ...rest } = payload;
  return canonicalJson([companyId, command, rest]);
}

/** A plan as the kernel compares it under its plan id: the company and each command with its payload, in order. */
const stepsKey = (companyId: string, steps: readonly { command: string; payload: Payload }[]) =>
  canonicalJson(steps.map((s) => fingerprintOf(companyId, s.command, s.payload)));

function canonicalJson(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(canonicalJson).join(',')}]`;
  if (typeof value === 'object' && value !== null) {
    const record = value as Record<string, unknown>;
    return `{${Object.keys(record)
      .sort()
      .map((key) => `${JSON.stringify(key)}:${canonicalJson(record[key])}`)
      .join(',')}}`;
  }
  return JSON.stringify(value) ?? 'null';
}

/** The kernel's answer to a command id used before with another payload (idempotency, PE30). */
const reusedIdError = (commandId: string): TypedError => ({
  code: 'kernel.command-id-reused',
  message: `Command id ${commandId} was already used with another payload; generate a new id for a new intent.`,
  field: 'commandId',
  rule: 'idempotency-key-unique',
  suggestion: null,
});

/** The kernel's answer to a retry of what a person rejected (PlanPolicy, decision 10). */
const rejectedError = (reason: string): TypedError => ({
  code: 'approval.rejected',
  message: `This plan was rejected (${reason}); make a new plan with a new id.`,
  field: null,
  rule: 'rejected-plans-do-not-run',
  args: { reason },
  suggestion: null,
});

function addDays(iso: string, days: number): string {
  const date = new Date(`${iso}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}

function addMonths(iso: string, months: number): string {
  const date = new Date(`${iso}T00:00:00Z`);
  date.setUTCMonth(date.getUTCMonth() + months);
  return date.toISOString().slice(0, 10);
}

/** Parses JSON keeping number literals as their text, like the web client does. */
function parseBody(text: string): Payload {
  if (!text) return {};
  const reviver = (_k: string, v: unknown, ctx?: { source?: string }) => (typeof v === 'number' ? (ctx?.source ?? String(v)) : v);
  const parsed = JSON.parse(text, reviver as (k: string, v: unknown) => unknown) as unknown;
  return typeof parsed === 'object' && parsed !== null ? (parsed as Payload) : {};
}

function result(status: CommandResult['status'], commandId: string, rest: Partial<CommandResult> = {}): CommandResult {
  return { status, commandId, events: [], journalLines: [], numbers: [], errors: [], warnings: [], ...rest };
}

const refusedOutcome = (commandId: string, errors: TypedError[]): Outcome => ({ result: result('refused', commandId, { errors }) });

/** Field values of a record state as canonical text (decimals as written, no trailing-zero games). */
const canonical = (v: unknown): string | null => (v === null || v === undefined || v === '' ? null : typeof v === 'object' ? JSON.stringify(v) : String(v));

function diff(before: Record<string, unknown> | null, after: Record<string, unknown>): Change['fields'] {
  const keys = [...new Set([...Object.keys(before ?? {}), ...Object.keys(after)])];
  return keys
    .map((field) => ({ field, before: canonical(before?.[field]), after: canonical(after[field]) }))
    .filter((f) => f.before !== f.after);
}

/** What the server's TaxLineExplainer states about a tax line (E2): category, treatment, dated rate, tax date and base. */
function taxFacts(companyId: string, category: string, base: string, taxDate: string, documentStream: string): Fact[] {
  const c = TAX_CATEGORIES.find((t) => t.id === category);
  if (!c) return [];
  const source = `finance.tax-category/${companyId}:${c.id}`;
  return [
    { code: 'tax.category', label: 'Tax category', value: c.id, source },
    { code: 'tax.treatment', label: 'Tax treatment', value: c.treatment, source },
    { code: 'tax.rate', label: 'Tax rate (%)', value: c.rate, source },
    ...(c.validFrom ? [{ code: 'tax.valid-from', label: 'Rate valid from', value: c.validFrom, source }] : []),
    { code: 'tax.date', label: 'Tax date', value: taxDate, source: documentStream },
    { code: 'tax.base', label: 'Tax base', value: base, source: documentStream },
  ];
}

const negate = (amount: string) => (amount.startsWith('-') ? amount.slice(1) : compareDecimals(amount, '0') === 0 ? amount : `-${amount}`);

/** A ledger line as the flat journal line of a command result. */
function toJournalLine(line: LedgerLine): JournalLine {
  const negative = line.amount.startsWith('-');
  return {
    account: line.account,
    ...(line.accountName ? { accountName: line.accountName } : {}),
    ...(line.description ? { description: line.description } : {}),
    debit: negative ? '0.00' : line.amount,
    credit: negative ? line.amount.slice(1) : '0.00',
    currency: line.currency,
  };
}

const PERSON = (id: string): ActorRef => ({ id, kind: 'person' });

/** A customer as the server's CustomerState (without its id and version). */
function customerState(c: MockCustomer): Record<string, unknown> {
  return {
    name: c.name,
    postingGroup: c.postingGroup,
    paymentTermsDays: c.paymentTermsDays,
    registrationNumber: c.registrationNumber ?? null,
    vatNumber: c.vatNumber ?? null,
    address: c.address ?? null,
  };
}

/** Seeded history: every customer was created by the accountant; Aknad ja Uksed AS was changed by an agent for her (C2). */
function seedHistory(customers: MockCustomer[]): Change[] {
  const changes: Change[] = [];
  const accountant = PERSON('accountant@dev');
  customers.forEach((c, i) => {
    const created = c.id === 'cust-2' ? { ...customerState(c), paymentTermsDays: 14 } : customerState(c);
    changes.push({
      stream: `sales.customer/${c.id}`,
      fromVersion: 0,
      toVersion: 1,
      commandId: `00000000-0000-4000-8000-00000000000${i + 1}`,
      command: 'customer.create',
      actor: accountant,
      onBehalfOf: null,
      reason: null,
      at: `2026-11-02T09:${String(i * 5).padStart(2, '0')}:00Z`,
      events: [],
      before: null,
      after: created,
      fields: diff(null, created),
    });
    if (c.id === 'cust-2') {
      const after = customerState(c);
      changes.push({
        stream: `sales.customer/${c.id}`,
        fromVersion: 1,
        toVersion: 2,
        commandId: '00000000-0000-4000-8000-0000000000a1',
        command: 'customer.update',
        actor: { id: 'intake', kind: 'agent' },
        onBehalfOf: accountant,
        reason: 'The signed contract says 21 days.',
        at: '2026-11-04T14:40:00Z',
        events: [],
        before: created,
        after,
        fields: diff(created, after),
      });
    }
  });
  return changes;
}

/** Seeded history of currencies and schedules: each currency created, then one import per rate; the schedule created by the EU pack. */
function seedSetupHistory(currencies: MockCurrency[], schedules: MockSchedule[]): Change[] {
  const changes: Change[] = [];
  const admin = PERSON('admin@dev');
  const change = (stream: string, version: number, command: string, actor: ActorRef, at: string, before: Record<string, unknown> | null, after: Record<string, unknown>): Change => ({
    stream,
    fromVersion: version - 1,
    toVersion: version,
    commandId: `00000000-0000-4000-8000-${String(changes.length + 1).padStart(12, 'b')}`,
    command,
    actor,
    onBehalfOf: null,
    reason: null,
    at,
    events: [],
    before,
    after,
    fields: diff(before, after),
  });
  for (const c of currencies) {
    const stream = currencyStream(c);
    let state: Record<string, unknown> = { code: c.code, name: c.name, decimals: c.decimals };
    changes.push(change(stream, 1, 'currency.create', admin, '2026-11-02T08:00:00Z', null, state));
    c.rates.forEach((r, i) => {
      const after = { ...state, rate: r.rate, rateDate: r.validFrom, source: r.source };
      changes.push(change(stream, i + 2, 'currency.import-rates', admin, `${r.validFrom}T16:00:30Z`, state, after));
      state = after;
    });
  }
  for (const s of schedules) {
    const state = { code: s.code, name: s.name, cron: s.cron, timeZone: s.timeZone, enabled: s.enabled, runAs: s.runAs };
    changes.push(change(scheduleStream(s), 1, 'schedule.create', admin, '2026-11-02T08:05:00Z', null, state));
  }
  return changes;
}

const accountStream = (a: MockAccount) => `finance.account/${a.companyId}:${a.no}`;
const accountState = (a: MockAccount) => ({ no: a.no, name: a.name, category: a.category, directPosting: a.directPosting, blocked: a.blocked });

/** Seeded history of the chart: each account created by the pack. */
function seedAccountHistory(accounts: MockAccount[]): Change[] {
  const admin: ActorRef = { id: 'admin@dev', kind: 'person' };
  return accounts.map((a) => ({
    stream: accountStream(a),
    fromVersion: 0,
    toVersion: 1,
    commandId: null,
    command: 'account.create',
    actor: admin,
    onBehalfOf: null,
    reason: null,
    at: '2026-11-02T07:55:00Z',
    events: ['account.created'],
    before: null,
    after: accountState(a),
    fields: diff(null, accountState(a)),
  }));
}

const currencyStream = (c: MockCurrency) => `finance.currency/${c.companyId}:${c.code}`;
const scheduleStream = (s: MockSchedule) => `schedule/${s.companyId}:${s.code}`;
const runId = (code: string, occurrence: string) => `${code}:${occurrence.slice(0, 16)}Z`;

const CLOCK_START = Date.UTC(2026, 10, 5, 9, 0, 0);

export class MockServer {
  private customers: MockCustomer[] = seedCustomers();
  private accounts: MockAccount[] = seedAccounts();
  private currencies: MockCurrency[] = seedCurrencies();
  private schedules: MockSchedule[] = seedSchedules();
  private vendors: MockVendor[] = seedVendors();
  private purchaseInvoices: MockPurchaseInvoice[] = seedPurchaseInvoices();
  private invoices: Invoice[] = [];
  private creditMemos: CreditMemo[] = [];
  private templates: MockTemplate[] = [];
  private journals: MockJournal[] = [];
  private ledger: LedgerEntry[] = [];
  private audits: Audit[] = [];
  private changes: Change[] = [...seedHistory(this.customers), ...seedAccountHistory(this.accounts), ...seedSetupHistory(this.currencies, this.schedules)];
  private queue = seedQueue();
  /** What each committed command did, by its id. */
  private committed = new Map<string, Pick<Outcome, 'result' | 'entries'>>();
  /** The answers of committed approvals, by command id: the commands each of them ran. */
  private approved = new Map<string, PlanAnswer>();
  private ticks = 0;
  private firstOpenDate = FIRST_OPEN_DATE;
  private eePacks = seedEePacks();
  private production = new ProductionMock();
  private planning = new PlanningMock(this.production);
  private salesOrders = new SalesOrdersMock();
  private drafts = new InvoiceDraftsMock();
  private annualReport = new AnnualReportMock();
  /** The archived companies (spec company-archive): company.archive adds one, company.unarchive takes it out. */
  private archived = new Set<string>();
  /** Each company's policy rules, as policy.update replaced them last (docs/specs/slice-4/policy-engine.md decision 1). */
  private policies = new Map<string, PolicyRule[]>();
  /**
   * What a policy rule holds for a person's approval (policy-engine decision 5), by plan id (a single command's is its
   * command id) and by approval id: a retry of the same commands answers the same approval (PE30).
   */
  private held = new Map<string, Held>();
  private heldByApproval = new Map<string, Held>();
  private approvals = 0;
  /**
   * The command (see `fingerprintOf`) each command id was executed with, committed or held: the kernel keeps a command id with
   * its payload, and refuses the same id with another payload (`kernel.command-id-reused`) in simulate and execute.
   */
  private sent = new Map<string, string>();
  /** The committed plans' answers and steps, by plan id: a retry of the same plan gets the same answer. */
  private committedPlans = new Map<string, { key: string; answer: PlanAnswer }>();

  /** Restores the seed state (used by tests). */
  reset(): void {
    this.customers = seedCustomers();
    this.accounts = seedAccounts();
    this.currencies = seedCurrencies();
    this.schedules = seedSchedules();
    this.vendors = seedVendors();
    this.purchaseInvoices = seedPurchaseInvoices();
    this.invoices = [];
    this.creditMemos = [];
    this.templates = [];
    this.journals = [];
    this.ledger = [];
    this.audits = [];
    this.changes = [...seedHistory(this.customers), ...seedAccountHistory(this.accounts), ...seedSetupHistory(this.currencies, this.schedules)];
    this.queue = seedQueue();
    this.committed.clear();
    this.approved.clear();
    this.ticks = 0;
    this.firstOpenDate = FIRST_OPEN_DATE;
    this.eePacks = seedEePacks();
    this.production.reset();
    this.planning.reset();
    this.salesOrders.reset();
    this.drafts.reset();
    this.annualReport.reset();
    this.archived.clear();
    this.policies.clear();
    this.held.clear();
    this.heldByApproval.clear();
    this.approvals = 0;
    this.sent.clear();
    this.committedPlans.clear();
  }

  handle(request: MockRequest): MockResponse {
    const [path = '', search = ''] = request.url.split('?');
    const params = new URLSearchParams(search);

    if (request.method === 'POST' && path === '/__reset') {
      this.reset();
      return { status: 204, body: null };
    }
    // A posting after the annual report was filed (spec annual-report AR72), for the e2e run.
    if (request.method === 'POST' && path === '/__annual-report/late-posting') {
      this.annualReport.latePosting();
      return { status: 204, body: null };
    }

    // I2: no token, no API.
    const user = this.user(request.headers.authorization);
    if (!user) return { status: 401, body: { code: 'auth.unauthenticated', message: 'Sign in first.' } };

    const companyId = request.headers['x-company-id'] ?? '';
    if (request.method === 'GET') {
      if (path === '/contracts') return { status: 200, body: CONTRACTS_BODY };
      if (path === '/views') return { status: 200, body: VIEWS };
      if (path === '/companies') return { status: 200, body: this.companies(params.get('includeArchived') === 'true') };
      if (path === '/queue') return { status: 200, body: this.queue[companyId] ?? [] };
      const approval = /^\/approvals\/([^/]+)$/.exec(path);
      if (approval) {
        const asked = this.heldByApproval.get(decodeURIComponent(approval[1] ?? ''));
        return asked?.companyId === companyId ? { status: 200, body: approvalAnswer(asked, user.email) } : notFound('approval.not-found', 'There is no such approval.', 'approvalId');
      }
      // System and modules (spec system-modules §5): every member reads it (a member operation, no scope).
      if (path === '/system/modules') return systemModulesResponse(companyId, this.eePacks.get(companyId));
      if (path === '/me/commands') {
        if (!companyId) return { status: 400, body: { code: 'auth.company-required', message: 'Name the company in the X-Company-Id header.', field: 'companyId' } };
        return { status: 200, body: { commands: permittedCommands(user) } };
      }
      const query = /^\/queries\/([a-z0-9.-]+)$/.exec(path);
      if (query) {
        const production = this.production.rows(query[1] ?? '', companyId, params);
        if (production) return listQuery(query[1] ?? '', production.rows, production.params);
        const planning = this.planning.rows(query[1] ?? '', companyId, params);
        if (planning) return listQuery(query[1] ?? '', planning.rows, planning.params);
        const sales = this.salesOrders.rows(query[1] ?? '', companyId, params);
        if (sales) return listQuery(query[1] ?? '', sales.rows, sales.params);
        const rows = this.rows(query[1] ?? '', companyId);
        if (!rows) return notFound('mock.not-found', `No query ${query[1]}.`);
        return listQuery(query[1] ?? '', rows, params);
      }
      const principal = /^\/principals\/([^/]+)$/.exec(path);
      if (principal) {
        const found = mockPrincipal(decodeURIComponent(principal[1] ?? ''));
        return found ? { status: 200, body: found } : notFound('principal.not-found', 'There is no such principal.');
      }
      const lookup = /^\/lookup\/([a-z0-9.-]+)$/.exec(path);
      if (lookup) {
        const q = (params.get('q') ?? '').toLowerCase();
        const options = this.production.lookup(lookup[1] ?? '', q, params, companyId) ?? this.lookup(lookup[1] ?? '', q, companyId);
        // PR10's customer C1, location MAIN and item WIDGET (spec price-rules PR55) join the other options.
        const sales = companyId === 'demo' ? this.salesOrders.lookup(lookup[1] ?? '', q) : [];
        return { status: 200, body: sales.length > 0 && Array.isArray(options) ? [...options, ...sales] : options };
      }
      const record = /^\/records\/([a-z0-9.-]+)\/([^/]+)$/.exec(path);
      if (record) {
        const entity = record[1] ?? '';
        const id = decodeURIComponent(record[2] ?? '');
        const planning = this.planning.record(entity, id, companyId);
        const production = planning === undefined ? this.production.record(entity, id, companyId) : planning;
        const sales = production === undefined ? this.salesOrders.record(entity, id, companyId) : production;
        const own = sales === undefined && entity === 'sales-invoice-draft' ? this.drafts.record(id, companyId, (s) => this.version(s)) : sales;
        const found = own === undefined ? this.record(entity, id, companyId) : own;
        return found ? { status: 200, body: found } : notFound('record.not-found', 'There is no such record.');
      }
      const history = /^\/history\/([^/]+)\/([^/]+)$/.exec(path);
      if (history) {
        const stream = `${decodeURIComponent(history[1] ?? '')}/${decodeURIComponent(history[2] ?? '')}`;
        return { status: 200, body: this.history(stream, params.get('includeFreeText') === 'true') };
      }
    }

    if (request.method === 'POST' && path === '/explain') return this.explain(parseBody(request.body), companyId);

    // The report routes (spec reports-and-navigation-ui, Mock server): the reporting spec's example data.
    if (path === '/reports' || path.startsWith('/reports/')) {
      if (!user.scopes.includes('reporting.read')) {
        return { status: 403, body: { errors: [{ code: 'auth.missing-scope', message: 'Reading reports needs the scope reporting.read.', field: null, rule: 'reporting.read' }] } };
      }
      return reportResponse(request.method, path);
    }

    // The key figures of the home page (spec home-key-figures §8): every member reads them; every financial section (cash included) needs reporting.read.
    if (path === '/home/key-figures') return keyFiguresResponse(request.method, companyId, user.scopes, params.get('asOf'), eePackNeedsAttention(this.eePacks.get(companyId)));

    // The VAT returns routes (spec vat-returns-web): the spec's example periods; reading needs reporting.read.
    if (path === '/vat/periods' || path.startsWith('/vat/periods/') || path.startsWith('/vat/reconciliation/')) {
      if (!user.scopes.includes('reporting.read')) {
        return { status: 403, body: { errors: [{ code: 'auth.missing-scope', message: 'Reading VAT returns needs the scope reporting.read.', field: null, rule: 'reporting.read' }] } };
      }
      return vatReturnsResponse(request.method, path, params);
    }

    // The annual report routes (spec annual-report section 7): the generic report T-AR; reading needs reporting.read.
    if (request.method === 'GET' && (path === '/annual-reports' || path.startsWith('/annual-reports/'))) {
      if (!user.scopes.includes('reporting.read')) {
        return { status: 403, body: { errors: [{ code: 'auth.missing-scope', message: 'Reading annual reports needs the scope reporting.read.', field: null, rule: 'reporting.read' }] } };
      }
      return this.annualReport.response(path, params);
    }

    // Plans (spec operations-web OW55): POST /simulate is the dry run, POST /plans executes the same body. A policy rule
    // holds a plan for approval as it holds a command (PlanPolicy, policy-engine decision 10).
    if (request.method === 'POST' && (path === '/simulate' || path === '/plans')) return this.plan(parseBody(request.body), companyId, user, path === '/simulate');

    const match = /^\/commands\/([a-z0-9.-]+)(\/simulate)?$/.exec(path);
    if (request.method === 'POST' && match) {
      const simulate = match[2] === '/simulate';
      const name = match[1] ?? '';
      const payload = parseBody(request.body);
      const commandId = str(payload.commandId);
      // The kernel keeps a command id with the payload it ran (or was held) with: another payload under it is refused,
      // and so is a retry of what a person rejected, in simulate and execute (review of #871).
      const sent = this.sent.get(commandId);
      if (sent !== undefined && sent !== fingerprintOf(companyId, name, payload)) return { status: 422, body: result('refused', commandId, { errors: [reusedIdError(commandId)] }) };
      const waiting = this.held.get(commandId);
      if (waiting?.status === 'rejected') return { status: 422, body: result('refused', commandId, { errors: [rejectedError(waiting.reason ?? 'other')] }) };
      // A committed command id answers with what it committed, a simulation too: a duplicate, nothing runs again. A retry
      // of what waits answers the same approval, and is no duplicate (the kernel's Retried: nothing is kept yet).
      const done = this.committed.get(commandId)?.result;
      const approved = this.approved.get(commandId);
      if (approved) return { status: 200, body: { ...approved, ...(simulate ? { mode: 'simulate', committed: false } : {}), duplicate: true } };
      if (done) return { status: 200, body: simulate ? { ...done, status: 'simulated', duplicate: true } : { ...done, duplicate: true } };
      if (!simulate && waiting?.status === 'pending') return { status: 200, body: { ...waiting.answer, duplicate: false } };
      const elsewhere = this.pendingElsewhere(commandId, commandId);
      if (elsewhere) return { status: 422, body: result('refused', commandId, { errors: [elsewhere] }) };

      if (!COMMAND_NAMES.has(name)) return { status: 404, body: { errors: [{ code: 'contract.unknown-command', message: `No installed module has a command named '${name}'.`, field: null, rule: 'command-exists', suggestion: null }] } };
      // Every person decides what waits for a person (policy-engine decision 13), whatever the token's scopes, but approves
      // only what they may do themselves (PE56).
      if (name === 'approval.approve' || name === 'approval.reject') return this.decide(name, payload, companyId, user, simulate);
      const missing = missingScopes([name], user);
      if (missing.length > 0) return refused(commandId, missing);

      // A person's command a policy rule holds for approval (policy-engine decision 5): decided as a simulation, not
      // committed, listed in the queue. Simulate shows nothing of it here (the server's would carry the decision).
      const holding = simulate ? undefined : this.ruleFor(companyId, name, user);
      if (holding?.level === 'approval-required') return this.hold(name, payload, companyId, commandId, holding.code, user);

      const outcome = this.run(name, payload, companyId, simulate);
      if (outcome.result.status === 'refused') return { status: 422, body: outcome.result };
      if (!simulate) {
        this.commit(name, commandId, actorOf(user), outcome, companyId);
        this.committed.set(commandId, outcome);
        this.sent.set(commandId, fingerprintOf(companyId, name, payload));
      }
      return { status: 200, body: outcome.result };
    }

    return { status: 404, body: { code: 'mock.not-found', message: `No mock route ${request.method} ${path}.` } };
  }

  /**
   * The rule that decides a person's or an agent's command (policy-engine decision 4): of the rules for that kind of actor
   * whose pattern matches (the exact name, `<prefix>.*` or `*`), the most specific, and of those the most restrictive. The
   * mock ignores `condition` and `actorId`.
   */
  private ruleFor(companyId: string, command: string, user: MockUser): PolicyRule | undefined {
    const specificity = (pattern: string) => (pattern === command ? 2 : pattern === '*' ? 0 : pattern.endsWith('.*') && command.startsWith(pattern.slice(0, -1)) ? 1 : -1);
    const candidates = (this.policies.get(companyId) ?? []).filter((r) => r.actorKind === actorOf(user).kind && specificity(r.command) >= 0);
    const best = Math.max(...candidates.map((r) => specificity(r.command)));
    return candidates
      .filter((r) => specificity(r.command) === best)
      .sort((a, b) => POLICY_LEVELS.indexOf(a.level) - POLICY_LEVELS.indexOf(b.level))[0];
  }

  /**
   * Holds a command for approval as the server does (policy-engine decision 5, PE57, PE58): the proposal is decided as a
   * simulation (a refusal is answered as one), nothing is applied, and the answer is the server's wire form with
   * `committed` false, the proposal's steps (numbers previewed) and `policy.approvalId`; the queue lists the approval
   * (its id is the approval id, its title the command's label, waiting).
   */
  private hold(name: string, payload: Payload, companyId: string, commandId: string, rule: string, user: MockUser): MockResponse {
    const proposal = this.run(name, payload, companyId, true);
    if (proposal.result.status === 'refused') return { status: 422, body: proposal.result };
    return this.keep(companyId, commandId, [{ command: name, payload }], [{ command: name, outcome: proposal }], rule, user);
  }

  /** The refusal of a command id that waits in another plan's approval (PlanPolicy: one pending approval per command). */
  private pendingElsewhere(commandId: string, planId: string): TypedError | undefined {
    const other = [...this.held.values()].find((h) => h.status === 'pending' && h.planId !== planId && h.steps.some((s) => str(s.payload.commandId) === commandId));
    return other
      ? {
          code: 'approval.command-already-pending',
          message: `Command ${commandId} already waits for approval ${other.approvalId}; wait for it, or give the action a new id.`,
          field: 'commandId',
          rule: 'one-pending-approval-per-command',
          args: { approvalId: other.approvalId },
          suggestion: null,
        }
      : undefined;
  }

  /**
   * Keeps what a rule holds: by plan id and approval id, its command ids with their payloads, and the queue's item (PE58).
   * The answer has what it would do, and which approval it waits for (PE57).
   */
  private keep(companyId: string, planId: string, steps: Held['steps'], proposal: readonly { command: string; outcome: Outcome }[], rule: string, user: MockUser): MockResponse {
    const approvalId = `5a1e0000-0000-4000-8000-${String(++this.approvals).padStart(12, '0')}`;
    const policy: HeldPolicy = { level: 'approval-required', rule, policyVersion: 1, consequenceClass: false, approvalId, noticeId: null, followUp: null };
    const answer = planAnswer(planId, 'execute', false, proposal, policy);
    const openedAt = this.now();
    const onBehalfOf = user.agentOf === undefined ? null : PERSON(user.agentOf);
    const held: Held = { approvalId, companyId, planId, steps, key: stepsKey(companyId, steps), answer, rule, openedAt, asker: actorOf(user), onBehalfOf, status: 'pending', decidedBy: null, reason: null, note: null };
    this.held.set(planId, held);
    this.heldByApproval.set(approvalId, held);
    for (const step of steps) this.sent.set(str(step.payload.commandId), fingerprintOf(companyId, step.command, step.payload));
    const labels = titleOf(steps);
    this.queue[companyId] = [
      { id: approvalId, title: labels.en, command: steps[0]?.command ?? '', actor: { kind: held.asker.kind, name: held.asker.id }, createdAt: openedAt, status: 'waiting', kind: 'approval', labels },
      ...(this.queue[companyId] ?? []),
    ];
    return { status: 200, body: answer };
  }

  /**
   * approval.approve and approval.reject (policy-engine decisions 12, 13): any person decides what waits for a person,
   * but never approves their own request or their agent's (four-eyes), nor a command they may not run themselves (PE56).
   * Approving runs what was held, as who asked, and commits it (a refusal now refuses the approval and runs nothing); a
   * retry of it is then answered as committed. Rejecting keeps it from ever running: a retry is refused
   * (`approval.rejected`). Either takes the approval off the queue.
   */
  private decide(name: string, payload: Payload, companyId: string, user: MockUser, simulate: boolean): MockResponse {
    const commandId = str(payload.commandId);
    const refuse = (error: TypedError): MockResponse => ({ status: 422, body: result('refused', commandId, { errors: [error] }) });
    if (user.agentOf !== undefined) return refuse({ code: 'approval.person-required', message: 'Only a person decides on an approval.', field: null, rule: 'person-decides', suggestion: null });
    const held = this.heldByApproval.get(str(payload.approvalId));
    // The gateway's own check, before the kernel looks at the approval.
    const missing = name === 'approval.approve' && held?.companyId === companyId ? missingScopes(held.steps.map((step) => step.command), user) : [];
    if (missing.length > 0) return refused(commandId, missing);
    // In an archived company nothing is answered but a waiting request for exactly company.unarchive (#885).
    const unarchives = held?.companyId === companyId && held.status === 'pending' && held.steps.length === 1 && held.steps[0]?.command === 'company.unarchive';
    if (this.archived.has(companyId) && !unarchives) {
      const suggestion = { command: 'company.unarchive', reason: 'A person with the company setup role can unarchive the company.' };
      return refuse({ code: 'company.archived', message: `This company is archived: ${name} is refused.`, field: null, rule: 'company-not-archived', args: { command: name }, suggestion });
    }
    if (!held || held.companyId !== companyId) return refuse({ code: 'approval.not-found', message: 'There is no such approval.', field: 'approvalId', rule: null, suggestion: null });
    if (held.status !== 'pending') {
      return refuse({ code: 'approval.not-pending', message: `This approval is no longer waiting (${held.status}).`, field: 'approvalId', rule: null, args: { status: held.status }, suggestion: null });
    }
    let ran: { command: string; outcome: Outcome }[] = [];
    if (name === 'approval.reject') {
      const note = str(payload.note);
      if (str(payload.reason) === 'other' && note.trim() === '') return refuse({ code: 'approval.note-required', message: 'Say why in the note.', field: 'note', rule: null, suggestion: null });
      if (note.length > 500) return refuse({ code: 'approval.note-too-long', message: 'The note may be at most 500 characters.', field: 'note', rule: null, suggestion: null });
    } else {
      if (isOwn(held, user.email)) return refuse({ code: 'approval.self-approval', message: 'You cannot approve your own request.', field: null, rule: 'four-eyes', suggestion: null });
      ran = held.steps.map((step) => ({ command: step.command, outcome: this.run(step.command, step.payload, companyId, true) }));
      const refusal = ran.find((r) => r.outcome.result.status === 'refused');
      if (refusal) return { status: 422, body: result('refused', commandId, { errors: refusal.outcome.result.errors }) };
    }
    // What an approval does is what its commands do: its own step first, then theirs (RVA20).
    const approval = (): PlanAnswer => {
      const plan = planAnswer(commandId, simulate ? 'simulate' : 'execute', !simulate, ran, null, (stream) => this.version(stream) + (simulate ? 1 : 0));
      return { ...plan, steps: [approvedStep(commandId, companyId, held.approvalId, PERSON(user.email)), ...plan.steps] };
    };
    if (simulate) return { status: 200, body: name === 'approval.approve' ? approval() : result('simulated', commandId) };

    held.decidedBy = PERSON(user.email);
    held.note = str(payload.note).trim() === '' ? null : str(payload.note);
    if (name === 'approval.reject') {
      held.status = 'rejected';
      held.reason = str(payload.reason) || 'other';
    } else {
      ran = held.steps.map((step) => {
        const stepId = str(step.payload.commandId);
        const outcome = this.run(step.command, step.payload, companyId, false);
        this.commit(step.command, stepId, held.asker, outcome, companyId);
        this.committed.set(stepId, outcome);
        return { command: step.command, outcome };
      });
      held.status = 'approved';
      if (held.steps.length !== 1 || str(held.steps[0]?.payload.commandId) !== held.planId) {
        this.committedPlans.set(held.planId, { key: held.key, answer: planAnswer(held.planId, 'execute', true, ran) });
      }
    }
    this.queue[companyId] = (this.queue[companyId] ?? []).filter((item) => item.id !== held.approvalId);
    const decided = result('committed', commandId);
    this.commit(name, commandId, PERSON(user.email), { result: decided }, companyId);
    this.committed.set(commandId, { result: decided });
    this.sent.set(commandId, fingerprintOf(companyId, name, payload));
    if (name === 'approval.reject') return { status: 200, body: decided };
    const answer = approval();
    this.approved.set(commandId, answer);
    return { status: 200, body: answer };
  }

  /**
   * A plan (spec operations-web OW55; PlanPolicy, policy-engine decision 10): `{ planId, steps: [{ command, input }] }`,
   * simulated or executed together. A retry of a waiting plan (the same plan id and commands) answers the same approval;
   * a rejected one is refused (`approval.rejected`); the plan id with other commands, or a step's command id with
   * another payload, is a reused id; a step's command id that waits in another approval is refused
   * (`approval.command-already-pending`). Executed, a plan with a step a policy rule holds waits as a whole; otherwise
   * every step commits.
   */
  private plan(body: Payload, companyId: string, user: MockUser, simulate: boolean): MockResponse {
    const planId = str(body.planId);
    const mode = simulate ? 'simulate' : 'execute';
    const steps = (Array.isArray(body.steps) ? body.steps : [])
      .filter((s): s is Payload => typeof s === 'object' && s !== null)
      .map((s) => ({ command: str(s.command), payload: (typeof s.input === 'object' && s.input !== null ? s.input : {}) as Payload }));
    const key = stepsKey(companyId, steps);
    const refuse = (errors: TypedError[], status = 422): MockResponse => ({
      status,
      body: { planId, mode, committed: false, duplicate: false, succeeded: false, steps: [], errors, warnings: [], policy: null } satisfies PlanAnswer,
    });

    const held = this.held.get(planId);
    const done = this.committedPlans.get(planId);
    if ((held && held.key !== key) || (done && done.key !== key)) return refuse([reusedIdError(planId)]);
    if (held?.status === 'rejected') return refuse([rejectedError(held.reason ?? 'other')]);
    if (held?.status === 'pending') return { status: 200, body: { ...held.answer, mode, duplicate: false } };
    if (done) return { status: 200, body: { ...done.answer, mode, committed: !simulate, duplicate: true } };

    // Every committed command id is a key too (as in the kernel): a plan of steps that all committed answers with them;
    // one committed step among new ones, or with another payload, is a reused id.
    for (const step of steps) {
      const stepId = str(step.payload.commandId);
      const sent = this.sent.get(stepId);
      if (sent !== undefined && sent !== fingerprintOf(companyId, step.command, step.payload)) return refuse([reusedIdError(stepId)]);
    }
    const earlier = steps.map((step) => this.committed.get(str(step.payload.commandId)));
    if (earlier.some((r) => r !== undefined)) {
      if (earlier.some((r) => r === undefined)) return refuse([reusedIdError(str(steps[earlier.findIndex((r) => r !== undefined)]?.payload.commandId))]);
      const answer = planAnswer(planId, mode, !simulate, steps.map((step, i) => ({ command: step.command, outcome: earlier[i]! })));
      return { status: 200, body: { ...answer, duplicate: true } };
    }

    for (const step of steps) {
      const stepId = str(step.payload.commandId);
      const elsewhere = this.pendingElsewhere(stepId, planId);
      if (elsewhere) return refuse([elsewhere]);
      if (!COMMAND_NAMES.has(step.command)) {
        return refuse([{ code: 'contract.unknown-command', message: `No installed module has a command named '${step.command}'.`, field: null, rule: 'command-exists', suggestion: null }]);
      }
      const missing = missingScopes([step.command], user);
      if (missing.length > 0) return refuse(missing, 403);
    }

    const proposal = steps.map((step) => ({ command: step.command, outcome: this.run(step.command, step.payload, companyId, true) }));
    const refusal = proposal.find((p) => p.outcome.result.status === 'refused');
    if (refusal) return refuse(refusal.outcome.result.errors);
    if (simulate) return { status: 200, body: planAnswer(planId, 'simulate', false, proposal) };

    const holding = steps.map((step) => this.ruleFor(companyId, step.command, user)).find((rule) => rule?.level === 'approval-required');
    if (holding) return this.keep(companyId, planId, steps, proposal, holding.code, user);

    const ran = steps.map((step) => {
      const stepId = str(step.payload.commandId);
      const outcome = this.run(step.command, step.payload, companyId, false);
      this.commit(step.command, stepId, actorOf(user), outcome, companyId);
      this.committed.set(stepId, outcome);
      this.sent.set(stepId, fingerprintOf(companyId, step.command, step.payload));
      return { command: step.command, outcome };
    });
    const answer = planAnswer(planId, 'execute', true, ran);
    this.committedPlans.set(planId, { key, answer });
    return { status: 200, body: answer };
  }

  /**
   * `GET /companies` (spec company-archive CA28, CA29): every row says `archived`; the archived ones are left out
   * unless the caller asks for them with `includeArchived=true`, as the web app does.
   */
  private companies(includeArchived: boolean): Company[] {
    return COMPANIES.map((c) => ({ ...c, archived: this.archived.has(c.id) })).filter((c) => includeArchived || !c.archived);
  }

  private user(authorization: string | undefined): MockUser | undefined {
    const token = authorization?.replace(/^Bearer\s+/i, '') ?? '';
    const email = token.startsWith('dev:') ? token.slice(4) : '';
    return [...DEV_USERS, INTAKE].find((u) => u.email === email);
  }

  /** The mock clock: 09:00Z on 5 Nov 2026 for the first commit after a reset, one minute more per commit. */
  private now(): string {
    return new Date(CLOCK_START + this.ticks * 60_000).toISOString().replace('.000Z', 'Z');
  }

  private version(stream: string): number {
    return this.changes.filter((c) => c.stream === stream).reduce((v, c) => Math.max(v, c.toVersion), 0);
  }

  /** Writes what a committed command did: state, journal, audit and history, in one go. */
  private commit(command: string, commandId: string, actor: ActorRef, outcome: Outcome, companyId: string): void {
    outcome.apply?.();
    const at = this.now();
    this.ticks++;
    const auditEvents: Audit['events'] = [];
    const versions = new Map<string, number>();
    for (const event of outcome.events ?? []) {
      if (!event.stream) continue;
      const next = (versions.get(event.stream) ?? this.version(event.stream)) + 1;
      versions.set(event.stream, next);
      auditEvents.push({ stream: event.stream, version: next, type: event.type });
    }
    for (const change of outcome.changes ?? []) {
      const from = this.version(change.stream);
      this.changes.push({
        stream: change.stream,
        fromVersion: from,
        toVersion: from + 1,
        commandId,
        command,
        actor,
        onBehalfOf: null,
        reason: null,
        at,
        events: change.type ? [change.type] : [],
        before: change.before,
        after: change.after,
        fields: diff(change.before, change.after),
        // The command's warnings, stored with the change and returned by the history (spec command-warnings decision 8).
        warnings: outcome.result.warnings,
      });
    }
    for (const entry of outcome.entries ?? []) {
      this.ledger.push({ ...entry, companyId, sequence: this.ledger.length + 1, commandId });
    }
    this.audits.push({ commandId, command, planId: commandId, actor, onBehalfOf: null, committedAt: at, reason: null, sources: [], events: auditEvents, warnings: outcome.result.warnings });
  }

  private balance(customerId: string, companyId: string): string {
    return this.ledger
      .filter((e) => e.companyId === companyId)
      .flatMap((e) => e.lines)
      .filter((l) => l.party?.kind === 'customer' && l.party.id === customerId)
      .reduce((sum, l) => addDecimals(sum, l.amount), '0.00');
  }

  private accountBalance(no: string, companyId: string): string {
    return this.ledger
      .filter((e) => e.companyId === companyId)
      .flatMap((e) => e.lines)
      .filter((l) => l.account === no)
      .reduce((sum, l) => addDecimals(sum, l.amount), '0.00');
  }

  /** The account's current name, or null without an account record. */
  private accountName(no: string, companyId: string): string | null {
    return this.accounts.find((a) => a.companyId === companyId && a.no === no)?.name ?? null;
  }

  private rows(query: string, companyId: string): Record<string, unknown>[] | null {
    switch (query) {
      case 'account.list':
        return this.accounts
          .filter((a) => a.companyId === companyId)
          .sort((a, b) => (a.no < b.no ? -1 : a.no > b.no ? 1 : 0))
          .map((a) => ({ id: a.no, ...accountState(a), balance: this.accountBalance(a.no, companyId) }));
      case 'account.journal-line-list':
        // Newest posting first (entry sequence descending, then line index); the ?account= filter picks the account.
        return this.ledger
          .filter((e) => e.companyId === companyId)
          .sort((a, b) => b.sequence - a.sequence)
          .flatMap((e) =>
            e.lines.map((l, i) => {
              const negative = l.amount.startsWith('-');
              return {
                id: `${e.sequence}:${i}`,
                account: l.account,
                postingDate: e.postingDate,
                documentNo: e.documentNo,
                description: l.description || e.description,
                debit: negative ? '0.00' : l.amount,
                credit: negative ? l.amount.slice(1) : '0.00',
              };
            }),
          );
      case 'customer.list':
        return this.customers
          .filter((c) => c.companyId === companyId)
          .map((c) => ({ ...c, paymentTermsDays: String(c.paymentTermsDays), balance: this.balance(c.id, companyId) }));
      case 'sales.invoice-list':
        return this.invoices
          .filter((i) => i.companyId === companyId)
          .map((i) => ({ id: i.id, number: i.no, issuedNo: null, customerName: i.customerName, customerId: i.customerId, postingDate: i.postingDate, dueDate: i.dueDate, total: i.total, status: i.status }));
      case 'sales.invoice-draft-list':
        return this.drafts.rows(companyId);
      case 'sales.credit-memo-list':
        return this.creditMemos
          .filter((m) => m.companyId === companyId)
          .map((m) => ({ id: m.id, number: m.no, issuedNo: null, invoiceNo: m.invoiceNo, invoiceId: m.invoiceId, customerName: m.customerName, postingDate: m.postingDate, total: m.total }));
      case 'purchase.invoice-list':
        return this.purchaseInvoices
          .filter((i) => i.companyId === companyId)
          .map((i) => ({
            id: i.id,
            number: i.no,
            vendorId: i.vendorId,
            vendorName: this.vendorName(i.vendorId),
            vendorInvoiceNo: i.vendorInvoiceNo,
            postingDate: i.postingDate,
            dueDate: i.dueDate,
            currency: i.currency,
            total: i.total,
            status: i.status,
          }));
      case 'open-item.list':
        // Spec filter-pickers section 6: one open item per sales invoice (a receivable; closed once credited) and per
        // purchase invoice (a payable, negative).
        return [
          ...this.invoices
            .filter((i) => i.companyId === companyId)
            .map((i) => ({
              id: i.no,
              number: i.no,
              kind: 'sales-invoice',
              partyKind: 'customer',
              partyId: i.customerId,
              partyName: i.customerName,
              postingDate: i.postingDate,
              dueDate: i.dueDate,
              currency: i.currency,
              amount: i.total,
              remaining: i.status === 'credited' ? '0.00' : i.total,
              paymentReference: null,
              status: i.status === 'credited' ? 'closed' : 'open',
            })),
          ...this.purchaseInvoices
            .filter((i) => i.companyId === companyId)
            .map((i) => ({
              id: i.no,
              number: i.no,
              kind: 'purchase-invoice',
              partyKind: 'vendor',
              partyId: i.vendorId,
              partyName: this.vendorName(i.vendorId),
              postingDate: i.postingDate,
              dueDate: i.dueDate,
              currency: i.currency,
              amount: `-${i.total}`,
              remaining: i.status === 'credited' ? '0.00' : `-${i.total}`,
              paymentReference: null,
              status: i.status === 'credited' ? 'closed' : 'open',
            })),
        ];
      case 'currency.list':
        return this.currencies
          .filter((c) => c.companyId === companyId)
          .sort((a, b) => a.code.localeCompare(b.code))
          .map((c) => {
            const latest = c.rates.at(-1);
            return { id: c.code, code: c.code, name: c.name, decimals: c.decimals, rate: latest?.rate ?? null, rateDate: latest?.validFrom ?? null, source: latest?.source ?? null };
          });
      case 'schedule.list':
        return this.schedules
          .filter((s) => s.companyId === companyId)
          .sort((a, b) => a.name.localeCompare(b.name))
          .map((s) => {
            const last = s.runs.at(-1);
            return {
              id: s.code,
              code: s.code,
              name: s.name,
              commands: s.steps.map((step) => step.command).join(', '),
              cron: s.cron,
              timeZone: s.timeZone,
              enabled: s.enabled,
              runAs: s.runAs,
              lastRunAt: last?.occurrence ?? null,
              lastOutcome: last?.outcome ?? null,
            };
          });
      case 'customer-posting-group.list':
        return POSTING_GROUPS.map((g) => ({ id: g.id, code: g.id, description: g.detail, receivablesAccount: '1200', receivablesAccountName: this.accountName('1200', companyId) }));
      case 'vendor-posting-group.list':
        return VENDOR_POSTING_GROUPS.map((g) => ({ id: g.code, ...g, payablesAccountName: this.accountName(g.payablesAccount, companyId) }));
      case 'product-posting-group.list':
        return PRODUCT_GROUPS.map((g) => ({ id: g.id, code: g.id, description: g.detail }));
      case 'general-posting-setup.list':
        return GENERAL_POSTING_SETUP.map((g) => this.generalSetupRow(g, companyId));
      case 'tax-category.list':
        return TAX_CATEGORIES.map((c) => ({
          id: c.id,
          code: c.id,
          name: c.name,
          treatment: c.treatment,
          currentRate: c.validFrom ? c.rate : null,
          currentRateValidFrom: c.validFrom,
          payableAccount: '2410',
          deductibleAccount: null,
        }));
      case 'accounting-period.list':
        return periods2026(this.firstOpenDate);
      case 'number-series.list':
        return this.numberSeries(companyId);
      case 'journal.recurring-list':
        return this.templates
          .filter((t) => t.companyId === companyId)
          .sort((a, b) => (a.code < b.code ? -1 : a.code > b.code ? 1 : 0))
          .map((t) => ({ id: t.code, code: t.code, description: t.description, total: debits(t.lines), reverseNextDay: t.reverseNextDay }));
      case 'journal.list':
        return this.journals
          .filter((j) => j.companyId === companyId)
          .map((j) => ({
            id: j.no,
            number: j.no,
            postingDate: j.postingDate,
            description: j.description,
            total: debits(j.lines),
            status: j.reversedOn ? 'reversed' : 'posted',
            reverseOn: j.reverseOn,
            reversedOn: j.reversedOn,
            recurringCode: j.recurringCode,
          }));
      case 'schedule.run-list':
        return this.schedules
          .filter((s) => s.companyId === companyId)
          .flatMap((s) => s.runs.map((r) => ({ id: runId(s.code, r.occurrence), schedule: s.code, occurrence: r.occurrence, outcome: r.outcome, count: 1, through: null, planId: null, errors: r.errors })))
          .sort((a, b) => b.occurrence.localeCompare(a.occurrence));
      default:
        return null;
    }
  }

  private vendorName(id: string): string {
    return this.vendors.find((v) => v.id === id)?.name ?? id;
  }

  /** The customer and vendor options as the server's lookups give them: the name, and the number and registration number. */
  private customerOptions(companyId: string) {
    return this.customers
      .filter((c) => c.companyId === companyId)
      .map((c) => ({ id: c.id, label: c.name, detail: c.registrationNumber ?? null }));
  }

  private vendorOptions(companyId: string) {
    return this.vendors.filter((v) => v.companyId === companyId).map((v) => ({ id: v.id, label: v.name, detail: `${v.number} · ${v.registrationNumber}` }));
  }

  private lookup(entity: string, q: string, companyId: string) {
    // As the server's lookups match (L24): an id that starts with the text, or the label or detail from a word start.
    const offered = (o: { id: string; label: string; detail: string | null }) =>
      q === '' || o.id.toLowerCase().startsWith(q) || searchMatches(o.label, q.toUpperCase()) || searchMatches(o.detail ?? '', q.toUpperCase());
    const byLabel = (a: { id: string; label: string }, b: { id: string; label: string }) => {
      const x = a.label.toUpperCase();
      const y = b.label.toUpperCase();
      return x < y ? -1 : x > y ? 1 : a.id < b.id ? -1 : a.id > b.id ? 1 : 0;
    };
    const codes = (list: { id: string; label: string; detail: string }[]) =>
      list.filter((g) => g.id.toLowerCase().includes(q) || g.detail.toLowerCase().includes(q));
    const accounts = (offered: (a: MockAccount) => boolean) =>
      this.accounts
        .filter((a) => a.companyId === companyId && offered(a) && (a.no.toLowerCase().includes(q) || a.name.toLowerCase().includes(q)))
        .sort((a, b) => (a.no < b.no ? -1 : 1))
        .map((a) => ({ id: a.no, label: a.no, detail: a.name }));
    switch (entity) {
      case 'account':
        return accounts(() => true);
      case 'posting-account':
        return accounts((a) => a.directPosting && !a.blocked);
      case 'customer':
        return this.customers
          .filter((c) => c.companyId === companyId && (c.name.toLowerCase().includes(q) || (c.registrationNumber ?? '').includes(q)))
          .map((c) => ({ id: c.id, label: c.name, detail: c.registrationNumber }));
      case 'vendor':
        return this.vendorOptions(companyId).filter(offered).sort(byLabel);
      case 'party':
        // Spec filter-pickers section 2: the customer and vendor options together, by label then id.
        return [...this.customerOptions(companyId), ...this.vendorOptions(companyId)].filter(offered).sort(byLabel);
      case 'currency':
        return this.currencies
          .filter((c) => c.companyId === companyId)
          .map((c) => ({ id: c.code, label: c.code, detail: c.name }))
          .filter(offered)
          .sort(byLabel);
      case 'country':
        // Some of the codes the server's lookup gives, without names, as it does (#1014).
        return ['DE', 'EE', 'FI', 'GB', 'LV', 'US'].map((code) => ({ id: code, label: code, detail: null })).filter(offered);
      case 'customer-posting-group':
        return codes(POSTING_GROUPS);
      case 'product-posting-group':
        return codes(PRODUCT_GROUPS);
      case 'tax-category':
        return codes(TAX_CATEGORIES.map((t) => ({ id: t.id, label: t.id, detail: `${t.name} (${t.rate}%)` })));
      case 'sales-invoice':
        // Spec ui-polish U11: only the invoices that can still be credited, with customer, date and total.
        return this.invoices
          .filter((i) => i.companyId === companyId && i.status === 'posted' && (i.no.toLowerCase().includes(q) || i.customerName.toLowerCase().includes(q)))
          .map((i) => ({ id: i.no, label: i.no, detail: `${i.customerName} · ${i.postingDate} · ${i.total} ${i.currency}` }));
      case 'business-posting-group':
        return codes([...POSTING_GROUPS, ...VENDOR_POSTING_GROUPS.map((g) => ({ id: g.code, label: g.code, detail: g.description }))].filter((g, i, all) => all.findIndex((x) => x.id === g.id) === i));
      case 'vendor-posting-group':
        return codes(VENDOR_POSTING_GROUPS.map((g) => ({ id: g.code, label: g.code, detail: g.description })));
      case 'recurring-journal':
        return this.templates
          .filter((t) => t.companyId === companyId && (t.code.toLowerCase().includes(q) || t.description.toLowerCase().includes(q)))
          .sort((a, b) => (a.code < b.code ? -1 : 1))
          .map((t) => ({ id: t.code, label: t.code, detail: t.description }));
      default:
        return [];
    }
  }

  private record(entity: string, id: string, companyId: string) {
    const wrap = (stream: string, values: Record<string, unknown>) => ({ id, entity, stream, version: this.version(stream), values });
    switch (entity) {
      case 'annual-report-year': {
        const values = this.annualReport.yearRecord(id);
        return values && wrap(`annual-report.year/${companyId}:${id}`, values);
      }
      case 'recurring-journal': {
        const t = this.templates.find((x) => x.code === id && x.companyId === companyId);
        if (!t) return null;
        return wrap(templateStream(companyId, t.code), {
          code: t.code,
          description: t.description,
          reverseNextDay: t.reverseNextDay,
          total: debits(t.lines),
          lines: t.lines.map((l, i) => ({
            lineNo: i + 1,
            account: l.account,
            accountName: this.accountName(l.account, companyId),
            description: l.description,
            debit: l.amount.startsWith('-') ? '0.00' : l.amount,
            credit: l.amount.startsWith('-') ? l.amount.slice(1) : '0.00',
            amount: l.amount,
            dimensions: l.dimensions,
            dimensionValues: dimensionText(l.dimensions),
          })),
        });
      }
      case 'general-journal': {
        const j = this.journals.find((x) => x.no === id && x.companyId === companyId);
        if (!j) return null;
        return wrap(journalStream(companyId, j.no), {
          number: j.no,
          status: j.reversedOn ? 'reversed' : 'posted',
          postingDate: j.postingDate,
          description: j.description,
          reverseOn: j.reverseOn,
          reversedOn: j.reversedOn,
          recurringCode: j.recurringCode,
          total: debits(j.lines),
          lines: j.lines.map((l, i) => ({
            lineNo: i + 1,
            account: l.account,
            accountName: this.accountName(l.account, companyId),
            description: l.description ?? j.description,
            debit: l.amount.startsWith('-') ? '0.00' : l.amount,
            credit: l.amount.startsWith('-') ? l.amount.slice(1) : '0.00',
            dimensions: dimensionText(l.dimensions),
          })),
        });
      }
      case 'account': {
        const a = this.accounts.find((x) => x.no === id && x.companyId === companyId);
        if (!a) return null;
        return wrap(accountStream(a), { ...accountState(a), balance: this.accountBalance(a.no, companyId) });
      }
      case 'customer': {
        const c = this.customers.find((x) => x.id === id && x.companyId === companyId);
        if (!c) return null;
        return wrap(`sales.customer/${c.id}`, { ...customerState(c), paymentTermsDays: String(c.paymentTermsDays), balance: this.balance(c.id, companyId) });
      }
      case 'sales-invoice': {
        const i = this.invoices.find((x) => x.id === id && x.companyId === companyId);
        if (!i) return null;
        return wrap(`sales.invoice/${i.id}`, {
          no: i.no,
          status: i.status,
          customer: { id: i.customerId, label: i.customerName },
          postingDate: i.postingDate,
          dueDate: i.dueDate,
          currency: i.currency,
          reference: i.reference,
          creditMemoNo: i.creditMemoNo ?? null,
          lines: i.lines,
          net: i.net,
          tax: i.tax,
          total: i.total,
        });
      }
      case 'currency': {
        const c = this.currencies.find((x) => x.code === id && x.companyId === companyId);
        if (!c) return null;
        const latest = c.rates.at(-1);
        return wrap(currencyStream(c), {
          code: c.code,
          name: c.name,
          decimals: c.decimals,
          rate: latest?.rate ?? null,
          rateDate: latest?.validFrom ?? null,
          source: latest?.source ?? null,
          rates: [...c.rates].reverse(),
        });
      }
      case 'schedule': {
        const s = this.schedules.find((x) => x.code === id && x.companyId === companyId);
        if (!s) return null;
        const last = s.runs.at(-1);
        return wrap(scheduleStream(s), {
          code: s.code,
          name: s.name,
          steps: s.steps,
          cron: s.cron,
          timeZone: s.timeZone,
          enabled: s.enabled,
          runAs: s.runAs,
          runAsOnBehalfOf: null,
          lastRunAt: last?.occurrence ?? null,
          lastOutcome: last?.outcome ?? null,
          lastErrors: last?.errors ?? null,
        });
      }
      case 'sales-credit-memo': {
        const m = this.creditMemos.find((x) => x.id === id && x.companyId === companyId);
        if (!m) return null;
        return wrap(`sales.credit-memo/${m.id}`, {
          no: m.no,
          status: 'posted',
          reason: m.reason,
          invoice: { id: m.invoiceId, label: m.invoiceNo },
          customer: { id: m.customerId, label: m.customerName },
          postingDate: m.postingDate,
          net: m.net,
          tax: m.tax,
          total: m.total,
        });
      }
      case 'customer-posting-group': {
        const g = POSTING_GROUPS.find((x) => x.id === id);
        if (!g) return null;
        return wrap(`finance.customer-posting-group/${companyId}:${g.id}`, { id: g.id, code: g.id, description: g.detail, receivablesAccount: '1200', receivablesAccountName: this.accountName('1200', companyId) });
      }
      case 'vendor-posting-group': {
        const g = VENDOR_POSTING_GROUPS.find((x) => x.code === id);
        if (!g) return null;
        return wrap(`finance.vendor-posting-group/${companyId}:${g.code}`, { id: g.code, ...g, payablesAccountName: this.accountName(g.payablesAccount, companyId) });
      }
      case 'product-posting-group': {
        const g = PRODUCT_GROUPS.find((x) => x.id === id);
        if (!g) return null;
        return wrap(`finance.product-posting-group/${companyId}:${g.id}`, { id: g.id, code: g.id, description: g.detail });
      }
      case 'general-posting-setup': {
        const g = GENERAL_POSTING_SETUP.find((x) => `${x.businessGroup}:${x.productGroup}` === id);
        if (!g) return null;
        return wrap(`finance.general-posting-setup/${companyId}:${id}`, this.generalSetupRow(g, companyId));
      }
      case 'tax-category': {
        const c = TAX_CATEGORIES.find((x) => x.id === id);
        if (!c) return null;
        return wrap(`finance.tax-category/${companyId}:${c.id}`, {
          code: c.id,
          name: c.name,
          treatment: c.treatment,
          currentRate: c.validFrom ? c.rate : null,
          rates: c.validFrom ? [{ validFrom: c.validFrom, percent: c.rate }] : [],
          payableAccount: '2410',
          deductibleAccount: null,
          reverseChargePayableAccount: null,
          reportCode: null,
          invoiceNote: null,
        });
      }
      case 'accounting-period': {
        const period = periods2026(this.firstOpenDate).find((x) => x.id === id);
        return period ? wrap(`period/${companyId}`, period) : null;
      }
      case 'number-series': {
        const series = this.numberSeries(companyId).find((x) => x.id === id);
        return series ? wrap(`number-series.definition/${companyId}:${series.code}`, series) : null;
      }
      default:
        return null;
    }
  }

  /** A row of the general posting setup with the accounts' names (spec ui-polish U42). */
  private generalSetupRow(g: (typeof GENERAL_POSTING_SETUP)[number], companyId: string) {
    return {
      id: `${g.businessGroup}:${g.productGroup}`,
      ...g,
      salesAccountName: g.salesAccount ? this.accountName(g.salesAccount, companyId) : null,
      purchaseAccountName: g.purchaseAccount ? this.accountName(g.purchaseAccount, companyId) : null,
    };
  }

  /**
   * The number series of the mock's documents: the last number drawn and the next (spec ui-polish U46), and RDN106's family
   * members SI.2026, SI.2027 and SO.SHOP with their base as `family` (null for a base; spec reservation-due-date-numbering-rules
   * Model §4 "Number series setup", #626).
   */
  private numberSeries(companyId: string) {
    const series = [
      { code: 'SC', prefix: 'SC-', last: this.creditMemos.filter((m) => m.companyId === companyId).length, family: null },
      { code: 'SI', prefix: 'SI-', last: this.invoices.filter((i) => i.companyId === companyId).length, family: null },
      { code: 'SI.2026', prefix: 'SI-2026-', last: 0, family: 'SI' },
      { code: 'SI.2027', prefix: 'SI-2027-', last: 0, family: 'SI' },
      { code: 'SO', prefix: 'SO-', last: 0, family: null },
      { code: 'SO.SHOP', prefix: 'SO-SHOP-', last: 0, family: 'SO' },
    ];
    return series.map((x) => ({ id: x.code, code: x.code, family: x.family, prefix: x.prefix, width: 0, lastNumber: x.last > 0 ? `${x.prefix}${x.last}` : null, nextNumber: `${x.prefix}${x.last + 1}` }));
  }

  private history(stream: string, freeText: boolean) {
    const changes = this.changes.filter((c) => c.stream === stream);
    return {
      record: stream,
      version: this.version(stream),
      changes: changes.map(({ stream: _stream, ...c }) => ({ ...c, reason: freeText ? c.reason : null })),
    };
  }

  /** POST /explain: the server's ExplanationResponse for balance, entry, line and document targets. */
  private explain(body: Payload, companyId: string): MockResponse {
    const target = (typeof body.target === 'object' && body.target !== null ? body.target : {}) as Payload;
    const kind = str(target.kind);
    const maxEntries = Number(str(body.maxEntries) || '200');
    const after = str(body.after) === '' ? null : Number(str(body.after));
    const freeText = body.includeFreeText === true;
    const entries = this.ledger.filter((e) => e.companyId === companyId);
    const invalid = (message: string): MockResponse => ({
      status: 400,
      body: { errors: [{ code: 'contract.invalid-payload', message, field: 'target', rule: 'explain-request', suggestion: null }] },
    });
    const missing: MockResponse = notFound('explain.not-found', 'There is no such entry, line or document in this company.', 'target');

    let matched: { entry: LedgerEntry; lines: number[] }[];
    switch (kind) {
      case 'balance': {
        const account = str(target.account);
        const party = (typeof target.party === 'object' && target.party !== null ? target.party : null) as Payload | null;
        if (!account && !party) return invalid('A balance needs an account, a party or both.');
        matched = entries
          .map((entry) => ({
            entry,
            lines: entry.lines
              .map((l, i) => ({ l, i }))
              .filter(({ l }) => (!account || l.account === account) && (!party || (l.party?.kind === str(party.kind) && l.party.id === str(party.id))))
              .map(({ i }) => i),
          }))
          .filter((m) => m.lines.length > 0);
        break;
      }
      case 'document':
        matched = entries.filter((e) => e.documentNo === str(target.documentNo)).map((entry) => ({ entry, lines: entry.lines.map((_, i) => i) }));
        if (matched.length === 0) return missing;
        break;
      case 'entry':
        matched = entries.filter((e) => String(e.sequence) === str(target.sequence)).map((entry) => ({ entry, lines: entry.lines.map((_, i) => i) }));
        if (matched.length === 0) return missing;
        break;
      case 'line': {
        const entry = entries.find((e) => String(e.sequence) === str(target.sequence));
        const index = Number(str(target.line));
        if (!entry || !Number.isInteger(index) || index < 0 || index >= entry.lines.length) return missing;
        matched = [{ entry, lines: [index] }];
        break;
      }
      default:
        return invalid(`Unknown explain target "${kind}".`);
    }

    const sum = (m: { entry: LedgerEntry; lines: number[] }) => m.lines.reduce((s, i) => addDecimals(s, m.entry.lines[i]!.amount), '0.00');
    const amount = matched.reduce((s, m) => addDecimals(s, sum(m)), '0.00');
    const page = matched.filter((m) => after === null || m.entry.sequence > after);
    const shown = page.slice(0, maxEntries);
    const currency = matched[0]?.entry.lines[0]?.currency ?? null;
    return {
      status: 200,
      body: {
        target,
        amount,
        currency,
        entryCount: matched.length,
        truncated: page.length > shown.length,
        entries: shown.map((m) => {
          const audit = this.audits.find((a) => a.commandId === m.entry.commandId)!;
          return {
            sequence: m.entry.sequence,
            postingDate: m.entry.postingDate,
            documentNo: m.entry.documentNo,
            description: m.entry.description,
            amount: sum(m),
            lines: m.lines.map((i) => {
              const l = m.entry.lines[i]!;
              return {
                index: i,
                account: l.account,
                accountName: l.accountName,
                amount: l.amount,
                currency: l.currency,
                description: l.description,
                party: l.party,
                taxDate: null,
                sourceAmount: null,
                sourceCurrency: null,
                dimensions: { global1: null, global2: null, global3: null, global4: null, dimensionSetId: 0 },
                facts: l.facts,
              };
            }),
            command: {
              commandId: audit.commandId,
              command: audit.command,
              planId: audit.planId,
              actor: audit.actor,
              onBehalfOf: audit.onBehalfOf,
              committedAt: audit.committedAt,
              reason: freeText ? audit.reason : null,
              sources: audit.sources.map((s) => ({ ...s, label: freeText ? s.label : null })),
              policyDecisions: [],
              reads: [],
              events: audit.events,
              warnings: audit.warnings ?? [],
            },
          };
        }),
      },
    };
  }

  private run(name: string, payload: Payload, companyId: string, simulate: boolean): Outcome {
    const commandId = str(payload.commandId);
    const production = this.production.run(name, payload, companyId, simulate);
    if (production) return production;
    const planning = this.planning.run(name, payload, companyId, simulate);
    if (planning) return planning;
    const sales = this.salesOrders.run(name, payload, companyId, simulate);
    if (sales) return sales;
    const annual = this.annualReport.run(name, payload);
    if (annual) {
      if (annual.errors.length > 0) return refusedOutcome(commandId, annual.errors as TypedError[]);
      return { result: result(simulate ? 'simulated' : 'committed', commandId, { events: annual.events }), apply: annual.apply };
    }
    switch (name) {
      case 'account.create':
      case 'account.update':
        return this.saveAccount(name === 'account.create', payload, companyId, simulate, commandId);
      case 'customer.create':
        return this.createCustomer(payload, companyId, simulate, commandId);
      case 'customer.update':
        return this.updateCustomer(payload, companyId, simulate, commandId);
      case 'customer.restore-version':
        return this.restoreCustomer(payload, companyId, simulate, commandId);
      case 'sales.post-invoice':
        return this.drafts.post(payload, companyId, (s) => this.version(s), () => this.postInvoice(payload, companyId, simulate, commandId));
      case 'sales.save-invoice-draft':
        return this.drafts.save(payload, companyId, simulate, this.now().slice(0, 10), (s) => this.version(s), (id) => this.customers.find((c) => c.id === id && c.companyId === companyId)?.name);
      case 'sales.discard-invoice-draft':
        return this.drafts.discard(payload, companyId, simulate, (s) => this.version(s));
      case 'sales.post-credit-memo':
        return this.postCreditMemo(payload, companyId, simulate, commandId);
      case 'journal.create-recurring':
      case 'journal.update-recurring':
        return this.saveTemplate(name === 'journal.create-recurring', payload, companyId, simulate, commandId);
      case 'journal.post-recurring':
        return this.postTemplate(payload, companyId, simulate, commandId);
      case 'journal.post':
        return this.postJournal(payload, companyId, simulate, commandId);
      case 'period.reopen': {
        const period = str(payload.period);
        if (!/^\d{4}-(0[1-9]|1[0-2])$/.test(period)) {
          return refusedOutcome(commandId, [{ code: 'period.invalid', message: 'Enter the period as YYYY-MM.', field: 'period', rule: 'format', suggestion: null }]);
        }
        const first = `${period}-01`;
        return {
          result: result(simulate ? 'simulated' : 'committed', commandId, { events: [{ type: 'period.reopened', data: { period } }] }),
          apply: () => {
            if (first < this.firstOpenDate) this.firstOpenDate = first;
          },
        };
      }
      case 'countrypack.apply': {
        const pack = str(payload.packCode);
        const ee = this.eePacks.get(companyId);
        const applied = pack === 'EE' ? ee?.applied : pack === 'EU' ? 1 : undefined;
        if (pack !== 'EE' && pack !== 'EU') {
          return refusedOutcome(commandId, [{ code: 'countrypack.not-installed', message: `No installed module provides the pack ${pack}.`, field: 'packCode', rule: 'pack-installed', suggestion: null }]);
        }
        if (applied !== undefined && applied >= (pack === 'EE' ? MOCK_EE_LATEST : 1)) {
          return refusedOutcome(commandId, [{ code: 'countrypack.already-applied', message: 'This or a newer version of the pack is already applied.', field: 'packCode', rule: 'version-newer', suggestion: null }]);
        }
        const events = eePackEvents(companyId, ee);
        return {
          result: result(simulate ? 'simulated' : 'committed', commandId, { events }),
          events,
          apply: () => {
            // Nothing waits any more; the notice of the automatic run stays until it is marked read (spec AP30).
            this.eePacks.set(companyId, { applied: MOCK_EE_LATEST, auto: ee?.auto ? { ...ee.auto, heldCount: 0 } : null });
          },
        };
      }
      case 'countrypack.acknowledge-update': {
        const pack = str(payload.packCode);
        // Numbers arrive as their exact text (parseBody).
        const version = /^\d+$/.test(str(payload.version)) ? Number(str(payload.version)) : null;
        const ee = pack === 'EE' ? this.eePacks.get(companyId) : undefined;
        if (!ee?.auto || ee.auto.acknowledged || ee.auto.version !== version) {
          return refusedOutcome(commandId, [{ code: 'countrypack.no-update-to-acknowledge', message: 'There is no unread automatic update of this pack version.', field: 'version', rule: 'update-matches', suggestion: null }]);
        }
        const events: EventSummary[] = [{ type: 'countrypack.update-acknowledged', data: { packCode: pack, version }, stream: `finance.setup-pack/${companyId}:${pack}` }];
        return {
          result: result(simulate ? 'simulated' : 'committed', commandId, { events }),
          events,
          apply: () => {
            this.eePacks.set(companyId, { ...ee, auto: ee.auto ? { ...ee.auto, acknowledged: true } : null });
          },
        };
      }
      case 'policy.update': {
        // The company's rules are replaced as a whole (policy-engine decision 1); the mock keeps what holds commands.
        const rules = (Array.isArray(payload.rules) ? payload.rules : []).filter((r): r is Payload => typeof r === 'object' && r !== null).map((r) => ({
          code: str(r.code),
          actorKind: str(r.actorKind),
          command: str(r.command),
          level: str(r.level) as PolicyLevel,
        }));
        return { result: result(simulate ? 'simulated' : 'committed', commandId), apply: () => this.policies.set(companyId, rules) };
      }
      case 'company.archive':
      case 'company.unarchive': {
        // Kernel commands on the context's company, no events (spec company-archive CA1-CA4); repeating saves nothing.
        // Of the gate (company.archived) the mock imitates only that no request is answered in an archived company
        // (`decide`): other commands still run here.
        const archive = name === 'company.archive';
        return {
          result: result(simulate ? 'simulated' : 'committed', commandId),
          apply: () => {
            if (archive) this.archived.add(companyId);
            else this.archived.delete(companyId);
          },
        };
      }
      default:
        // A server command the mock does not imitate: accepted with no effect, so its form can be tried.
        return { result: result(simulate ? 'simulated' : 'committed', commandId) };
    }
  }

  /** The field checks of customer.create and customer.update, with the server's codes. */
  private customerErrors(p: Payload, update: boolean): TypedError[] {
    const errors: TypedError[] = [];
    const has = (key: string) => p[key] !== null && p[key] !== undefined;
    if ((!update || has('name')) && !str(p.name).trim()) {
      errors.push({ code: 'customer.name-required', message: 'The customer needs a name.', field: 'name', rule: 'name-required', suggestion: null });
    }
    if (!update || has('postingGroup')) {
      const group = str(p.postingGroup);
      if (!POSTING_GROUPS.some((g) => g.id === group)) {
        errors.push({
          code: 'customer.posting-group-not-found',
          message: group ? `There is no customer posting group ${group}.` : 'Choose a customer posting group.',
          field: 'postingGroup',
          rule: 'posting-group-exists',
          suggestion: { command: 'posting.create-customer-group', reason: 'Create the posting group first, or pick an existing one.' },
        });
      }
    }
    const terms = str(p.paymentTermsDays);
    if (terms && !/^\d+$/.test(terms)) {
      errors.push({ code: 'customer.payment-terms-invalid', message: 'Payment terms are zero or more whole days.', field: 'paymentTermsDays', rule: 'payment-terms-range', suggestion: null });
    }
    return errors;
  }

  /**
   * The duplicate warnings of a saved customer, as the server gives them (spec command-warnings, the mock e2e): one per
   * other customer of the company with the same registration number, then with the same VAT number, naming it by number
   * and id only (the mock's customers have no number: their id stands for it).
   */
  private customerWarnings(customer: MockCustomer): TypedError[] {
    const key = (v: string | undefined) => (v ?? '').replace(/\s+/g, '').toUpperCase();
    const others = this.customers.filter((c) => c.companyId === customer.companyId && c.id !== customer.id);
    const holders = (pick: (c: MockCustomer) => string | undefined) =>
      key(pick(customer)) === '' ? [] : others.filter((c) => key(pick(c)) === key(pick(customer))).sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
    const warning = (other: MockCustomer, code: string, what: string, field: string, rule: string): TypedError => ({
      code,
      message: `Customer ${other.id} already has this ${what}.`,
      field,
      rule,
      args: { number: other.id, customerId: other.id },
      suggestion: null,
    });
    return [
      ...holders((c) => c.registrationNumber).map((c) => warning(c, 'customer.duplicate-registration-number', 'registration number', 'registrationNumber', 'unique-registration-number')),
      ...holders((c) => c.vatNumber).map((c) => warning(c, 'customer.duplicate-vat-number', 'VAT number', 'vatNumber', 'unique-vat-number')),
    ];
  }

  private createCustomer(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const id = str(p.customerId);
    const errors: TypedError[] = [];
    if (!id) errors.push({ code: 'customer.id-required', message: 'The new customer needs an id.', field: 'customerId', rule: 'id-required', suggestion: null });
    else if (this.customers.some((c) => c.id === id)) errors.push({ code: 'customer.exists', message: 'A customer with this id already exists.', field: 'customerId', rule: 'id-unique', suggestion: null });
    errors.push(...this.customerErrors(p, false));
    if (errors.length > 0) return refusedOutcome(commandId, errors);
    const text = (v: unknown) => str(v).trim() || undefined;
    const customer: MockCustomer = {
      id,
      companyId,
      name: str(p.name).trim(),
      postingGroup: str(p.postingGroup),
      // Left out, the customer gets 14 days (ADR 0009 item 6).
      paymentTermsDays: Number(str(p.paymentTermsDays) || '14'),
      registrationNumber: text(p.registrationNumber),
      vatNumber: text(p.vatNumber),
      address: text(p.address),
    };
    // Customers are versioned records: no events, a new version in the record's change log. The server lists the
    // saved record with the step; the client shows it as a `record.saved` on the record's stream.
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, { events: [saved(`sales.customer/${id}`, customerState(customer))], warnings: this.customerWarnings(customer) }),
      apply: () => {
        this.customers.push(customer);
      },
      changes: [{ stream: `sales.customer/${id}`, type: '', before: null, after: customerState(customer) }],
    };
  }

  /** account.create / account.update: a new version of the account (null or absent keeps a field on update). */
  private saveAccount(create: boolean, p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const no = str(p.no).trim();
    const existing = this.accounts.find((a) => a.companyId === companyId && a.no === no);
    if (create && existing) {
      return refusedOutcome(commandId, [{ code: 'account.duplicate', message: `Account ${no} already exists.`, field: 'no', rule: 'account-unique', suggestion: { command: 'account.update', reason: 'Change the existing account instead.' } }]);
    }
    if (!create && !existing) {
      return refusedOutcome(commandId, [{ code: 'account.not-found', message: `Account ${no} does not exist.`, field: 'no', rule: 'account-exists', suggestion: null }]);
    }
    if (create && !/^[A-Z0-9][A-Z0-9._-]{0,19}$/.test(no)) {
      return refusedOutcome(commandId, [{ code: 'account.no-invalid', message: `'${no}' is not a valid account number.`, field: 'no', rule: 'code-format', suggestion: null }]);
    }
    const keep = <T,>(key: string, current: T, read: (v: unknown) => T): T => (p[key] === null || p[key] === undefined ? current : read(p[key]));
    const base: MockAccount = existing ?? { companyId, no, name: '', category: 'asset', directPosting: true, blocked: false };
    const saved: MockAccount = {
      ...base,
      name: keep('name', base.name, (v) => str(v).trim()),
      category: keep('category', base.category, (v) => str(v) as MockAccount['category']),
      directPosting: keep('directPosting', base.directPosting, (v) => v === true),
      blocked: keep('blocked', base.blocked, (v) => v === true),
    };
    if (!saved.name) {
      return refusedOutcome(commandId, [{ code: 'account.name-required', message: 'The account needs a name.', field: 'name', rule: 'name-required', suggestion: null }]);
    }
    const stream = accountStream(saved);
    const expected = str(p.expectedVersion);
    if (!create && expected && Number(expected) !== this.version(stream)) {
      return refusedOutcome(commandId, [{ code: 'account.version-conflict', message: `Account ${no} changed since you opened it.`, field: 'expectedVersion', rule: 'version-current', suggestion: null }]);
    }
    const type = create ? 'account.created' : 'account.updated';
    const event: EventSummary = { type, data: accountState(saved), stream };
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, { events: [event] }),
      apply: () => {
        if (existing) Object.assign(existing, saved);
        else this.accounts.push(saved);
      },
      events: [event],
      changes: [{ stream, type, before: existing ? accountState(existing) : null, after: accountState(saved) }],
    };
  }

  private updateCustomer(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const id = str(p.customerId);
    const existing = this.customers.find((c) => c.id === id && c.companyId === companyId);
    if (!existing) {
      return refusedOutcome(commandId, [{ code: 'customer.not-found', message: 'This customer does not exist in this company.', field: 'customerId', rule: 'customer-exists', suggestion: null }]);
    }
    const stream = `sales.customer/${id}`;
    const expected = str(p.expectedVersion);
    if (expected && Number(expected) !== this.version(stream)) {
      return refusedOutcome(commandId, [
        {
          code: 'customer.version-conflict',
          message: `The customer changed since you opened it (version ${this.version(stream)}, not ${expected}). Open it again and repeat the change.`,
          field: 'expectedVersion',
          rule: 'expected-version',
          suggestion: null,
        },
      ]);
    }
    const errors = this.customerErrors(p, true);
    if (errors.length > 0) return refusedOutcome(commandId, errors);
    // Left out keeps a value; name and posting group also keep on null. The optional fields clear on null or
    // empty text, and payment terms given as null fall back to 14 days (spec slice-1-hardening H8-H10).
    const keep = <T,>(key: string, current: T, read: (v: unknown) => T): T => (p[key] === null || p[key] === undefined ? current : read(p[key]));
    const clear = <T,>(key: string, current: T, read: (v: unknown) => T): T => (Object.hasOwn(p, key) ? read(p[key]) : current);
    const updated: MockCustomer = {
      ...existing,
      name: keep('name', existing.name, (v) => str(v).trim()),
      postingGroup: keep('postingGroup', existing.postingGroup, str),
      paymentTermsDays: clear('paymentTermsDays', existing.paymentTermsDays, (v) => (str(v) === '' ? 14 : Number(str(v)))),
      registrationNumber: clear('registrationNumber', existing.registrationNumber, (v) => str(v).trim() || undefined),
      vatNumber: clear('vatNumber', existing.vatNumber, (v) => str(v).trim() || undefined),
      address: clear('address', existing.address, (v) => str(v).trim() || undefined),
    };
    const before = customerState(existing);
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, { events: [saved(stream, customerState(updated))], warnings: this.customerWarnings(updated) }),
      apply: () => {
        Object.assign(existing, updated);
      },
      changes: [{ stream, type: '', before, after: customerState(updated) }],
    };
  }

  /** customer.restore-version: the data of an earlier version as a new version (spec slice-1-hardening H18). */
  private restoreCustomer(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const id = str(p.customerId);
    const existing = this.customers.find((c) => c.id === id && c.companyId === companyId);
    if (!existing) {
      return refusedOutcome(commandId, [{ code: 'customer.not-found', message: 'This customer does not exist in this company.', field: 'customerId', rule: 'customer-exists', suggestion: null }]);
    }
    const stream = `sales.customer/${id}`;
    const current = this.version(stream);
    const expected = str(p.expectedVersion);
    if (expected && Number(expected) !== current) {
      return refusedOutcome(commandId, [
        { code: 'customer.version-conflict', message: `The customer changed since you opened it (version ${current}, not ${expected}).`, field: 'expectedVersion', rule: 'expected-version', suggestion: null },
      ]);
    }
    const wanted = Number(str(p.version));
    const old = this.changes.find((c) => c.stream === stream && c.toVersion === wanted);
    if (!old) {
      return refusedOutcome(commandId, [
        { code: 'customer.version-not-found', message: `Customer ${id} has versions 1 to ${current}, not ${str(p.version)}.`, field: 'version', rule: 'version-exists', suggestion: null },
      ]);
    }
    const data = old.after;
    const restored: MockCustomer = {
      ...existing,
      name: str(data.name),
      postingGroup: str(data.postingGroup),
      paymentTermsDays: Number(str(data.paymentTermsDays)),
      registrationNumber: str(data.registrationNumber) || undefined,
      vatNumber: str(data.vatNumber) || undefined,
      address: str(data.address) || undefined,
    };
    const before = customerState(existing);
    const after = customerState(restored);
    const events = [saved(stream, after)];
    if (JSON.stringify(before) === JSON.stringify(after)) return { result: result(simulate ? 'simulated' : 'committed', commandId, { events }) };
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, { events }),
      apply: () => {
        Object.assign(existing, restored);
      },
      changes: [{ stream, type: '', before, after }],
    };
  }

  private postInvoice(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const errors: TypedError[] = [];
    const customerId = str(p.customerId);
    const customer = this.customers.find((c) => c.id === customerId && c.companyId === companyId);
    const postingDate = str(p.postingDate);
    const currency = str(p.currency) || 'EUR';
    const lines = Array.isArray(p.lines) ? (p.lines as Payload[]) : [];

    if (!customer) errors.push({ code: 'customer.not-found', message: 'Choose a customer of this company.', field: 'customerId', rule: 'customer-exists', suggestion: null });
    if (!postingDate) errors.push({ code: 'contract.invalid-payload', message: 'Enter the posting date.', field: 'postingDate', rule: 'required', suggestion: null });
    else if (postingDate < this.firstOpenDate) errors.push(this.periodClosed(postingDate));
    if (currency !== 'EUR') {
      errors.push({ code: 'currency.not-found', message: `Currency ${currency} does not exist in this company.`, field: 'currency', rule: 'currency-exists', suggestion: { command: 'currency.create', reason: `Create currency ${currency} and its exchange rate first.` } });
    }
    if (lines.length === 0) errors.push({ code: 'invoice.no-lines', message: 'The invoice has no lines.', field: 'lines', rule: 'lines-required', suggestion: null });

    const invoiceLines: (InvoiceLine & { tax: string })[] = [];
    lines.forEach((line, i) => {
      const at = `lines[${i}]`;
      const quantity = str(line.quantity);
      const price = str(line.unitPrice);
      const group = str(line.productGroup);
      const category = TAX_CATEGORIES.find((t) => t.id === str(line.taxCategory));
      let ok = true;
      if (!str(line.description).trim()) {
        errors.push({ code: 'invoice.description-required', message: 'Every line needs a description.', field: `${at}.description`, rule: 'description-required', suggestion: null });
      }
      if (!quantity || compareDecimals(quantity, '0') <= 0) {
        ok = false;
        errors.push({ code: 'invoice.quantity-invalid', message: 'The quantity must be more than zero.', field: `${at}.quantity`, rule: 'quantity-positive', suggestion: null });
      }
      if (!price || compareDecimals(price, '0') < 0) {
        ok = false;
        errors.push({ code: 'invoice.unit-price-invalid', message: 'The unit price must be zero or more.', field: `${at}.unitPrice`, rule: 'unit-price-not-negative', suggestion: null });
      }
      if (!PRODUCT_GROUPS.some((g) => g.id === group)) {
        ok = false;
        errors.push({
          code: 'setup.missing-posting-setup',
          message: group ? `There is no posting setup for product group ${group}.` : 'Choose the product posting group.',
          field: `${at}.productGroup`,
          rule: 'posting-setup-exists',
          suggestion: { command: 'posting.set-general-setup', reason: 'Set up the revenue account for this combination of posting groups.' },
        });
      }
      if (!category) {
        ok = false;
        errors.push({ code: 'tax.category-not-found', message: str(line.taxCategory) ? `There is no tax category ${str(line.taxCategory)}.` : 'Choose the tax category.', field: `${at}.taxCategory`, rule: 'tax-category-exists', suggestion: null });
      }
      if (ok && category) {
        const amount = roundDecimal(multiplyDecimals(quantity, price), 2);
        // Tax per line, rounded half away from zero (V3).
        const tax = roundDecimal(multiplyDecimals(amount, multiplyDecimals(category.rate, '0.01')), 2);
        invoiceLines.push({ description: str(line.description).trim(), quantity, unitPrice: price, productGroup: group, taxCategory: category.id, amount, tax });
      }
    });
    if (errors.length > 0) return refusedOutcome(commandId, errors);

    const no = `SI-${this.invoices.filter((i) => i.companyId === companyId).length + 1}`;
    const net = invoiceLines.reduce((s, l) => addDecimals(s, l.amount), '0.00');
    const tax = invoiceLines.reduce((s, l) => addDecimals(s, l.tax), '0.00');
    const total = addDecimals(net, tax);
    const documentDate = str(p.documentDate) || postingDate;
    const dueDate = str(p.dueDate) || addDays(documentDate, customer!.paymentTermsDays);
    const stream = `sales.invoice/${no}`;
    // Why these accounts and amounts (explain-palette-et E1, E2): the posting group, due date and terms as posted.
    const group = customer!.postingGroup ?? 'DOMESTIC';
    const receivableFacts: Fact[] = [
      { code: 'posting.party-group', label: 'Posting group', value: group, source: `finance.customer-posting-group/${companyId}:${group}` },
      { code: 'document.due-date', label: 'Due date', value: dueDate, source: stream },
      ...(str(p.dueDate) ? [] : [{ code: 'document.payment-terms', label: 'Payment terms (days)', value: String(customer!.paymentTermsDays), source: stream }]),
    ];
    const revenueFacts: Fact[] = [
      ...invoiceLines.map((l) => ({ code: 'posting.source-line', label: 'Document line', value: l.amount, source: stream })),
      ...[...new Set(invoiceLines.map((l) => l.productGroup))].map((g) => ({
        code: 'posting.setup',
        label: 'Posting setup',
        value: `${group} × ${g}`,
        source: `finance.general-posting-setup/${companyId}:${group}:${g}`,
      })),
    ];

    // Receivables first, then revenue per sales account, then one tax line per category and rate,
    // described in the company's language from the pack's category name ("SI-1 Standardmäär 24%").
    const ledgerLines: LedgerLine[] = [
      { account: '1200', accountName: this.accountName('1200', companyId), amount: total, currency, description: `${no} ${customer!.name}`, party: { kind: 'customer', id: customer!.id }, facts: receivableFacts },
    ];
    if (compareDecimals(net, '0') !== 0) {
      // Revenue reads its product posting groups' descriptions (ADR 0009 item 4), never the line text.
      const groups = [...new Set(invoiceLines.map((l) => PRODUCT_GROUPS.find((g) => g.id === l.productGroup)?.detail ?? l.productGroup))];
      ledgerLines.push({ account: '3000', accountName: this.accountName('3000', companyId), amount: negate(net), currency, description: `${no} ${groups.join(', ')}`, party: null, facts: revenueFacts });
    }
    for (const category of TAX_CATEGORIES) {
      const of = invoiceLines.filter((l) => l.taxCategory === category.id);
      const sum = of.reduce((s, l) => addDecimals(s, l.tax), '0.00');
      if (of.length === 0 || compareDecimals(sum, '0') === 0) continue;
      const base = of.reduce((s, l) => addDecimals(s, l.amount), '0.00');
      ledgerLines.push({
        account: '2410',
        accountName: this.accountName('2410', companyId),
        amount: negate(sum),
        currency,
        description: `${no} ${category.name} ${category.rate}%`,
        party: null,
        facts: taxFacts(companyId, category.id, base, postingDate, stream),
      });
    }
    const invoice: Invoice = {
      id: no,
      companyId,
      no,
      customerId: customer!.id,
      customerName: customer!.name,
      postingDate,
      dueDate,
      currency,
      reference: str(p.reference),
      lines: invoiceLines.map(({ tax: _tax, ...line }) => line),
      net,
      tax,
      total,
      status: 'posted',
    };
    const event: EventSummary = {
      type: 'sales.invoice-posted',
      data: {
        no,
        customerId: customer!.id,
        customerName: customer!.name,
        reference: str(p.reference) || null,
        postingDate,
        documentDate,
        vatDate: postingDate,
        dueDate,
        currency,
        exchangeRate: '1',
        // Like the server's PostedSalesLine: the line amount the form shows from the simulation (#239, F25).
        lines: invoiceLines.map((l, i) => ({ lineNo: i + 1, description: l.description, quantity: l.quantity, unitPrice: l.unitPrice, amount: l.amount, taxAmount: l.tax })),
        net,
        tax,
        total,
        totalAccounting: total,
      },
      stream,
    };
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, {
        events: [event],
        journalLines: ledgerLines.map(toJournalLine),
        numbers: [{ series: 'SI', number: no, preview: simulate }],
      }),
      events: [event],
      apply: () => {
        this.invoices.push(invoice);
      },
      entries: [{ postingDate, documentNo: no, description: null, lines: ledgerLines }],
      changes: [{ stream, type: 'sales.invoice-posted', before: null, after: invoiceState(invoice) }],
    };
  }

  /**
   * The line checks the server makes on a journal or template (month-end G20, G21), with its codes: lines, accounts that
   * allow direct posting, non-zero amounts at two decimals, and a balance of zero.
   */
  private journalLineErrors(lines: TemplateLine[], companyId: string): TypedError[] {
    const errors: TypedError[] = [];
    if (lines.length === 0) errors.push({ code: 'journal.no-lines', message: 'The entry has no lines.', field: 'lines', rule: 'lines-required', suggestion: null });
    lines.forEach((l, i) => {
      const account = this.accounts.find((a) => a.companyId === companyId && a.no === l.account);
      if (!account) {
        errors.push({ code: 'account.not-found', message: `Account ${l.account} does not exist.`, field: `lines[${i}].account`, rule: 'account-exists', suggestion: null });
      } else if (!account.directPosting) {
        errors.push({ code: 'journal.control-account', message: `Account ${l.account} is a receivables, payables or VAT account; only documents post to it.`, field: `lines[${i}].account`, rule: 'control-account', suggestion: null });
      } else if (account.blocked) {
        errors.push({ code: 'account.blocked', message: `Account ${l.account} is blocked.`, field: `lines[${i}].account`, rule: 'account-open', suggestion: null });
      }
      if (!/^-?\d+(\.\d{1,2})?$/.test(l.amount) || compareDecimals(l.amount, '0') === 0) {
        errors.push({ code: 'journal.amount-invalid', message: 'A line amount must not be zero and must have no more decimals than the currency.', field: `lines[${i}].amount`, rule: 'amount', suggestion: null });
      }
    });
    if (errors.length === 0 && lines.length > 0) {
      const difference = addDecimals(...lines.map((l) => l.amount));
      if (compareDecimals(difference, '0') !== 0) {
        errors.push({ code: 'journal.unbalanced', message: `The lines do not balance; the difference is ${difference}.`, field: 'lines', rule: 'balanced', suggestion: null, args: { difference } });
      }
    }
    return errors;
  }

  /** journal.create-recurring and journal.update-recurring (month-end G20-G22, recurring-journal-ui RJ52): a versioned record. */
  private saveTemplate(create: boolean, p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const code = str(p.code).trim();
    const stream = templateStream(companyId, code);
    const existing = this.templates.find((t) => t.companyId === companyId && t.code === code);
    if (create && !/^[A-Z0-9-]{1,20}$/.test(code)) {
      return refusedOutcome(commandId, [{ code: 'journal.code-invalid', message: 'The code may have 1–20 upper-case letters, digits and hyphens.', field: 'code', rule: 'recurring-code-format', suggestion: null }]);
    }
    if (create && existing) {
      return refusedOutcome(commandId, [{ code: 'journal.recurring-exists', message: `A recurring journal with the code ${code} already exists.`, field: 'code', rule: 'recurring-code-unique', suggestion: null }]);
    }
    if (!create && !existing) {
      return refusedOutcome(commandId, [
        { code: 'journal.recurring-not-found', message: `There is no recurring journal with the code '${code}'.`, field: 'code', rule: 'recurring-exists', suggestion: { command: 'journal.create-recurring', reason: 'Create the recurring journal first.' } },
      ]);
    }
    const expected = str(p.expectedVersion);
    if (!create && expected && Number(expected) !== this.version(stream)) {
      return refusedOutcome(commandId, [
        {
          code: 'journal.recurring-version-conflict',
          message: `Recurring journal ${code} is at version ${this.version(stream)}, not ${expected}; open it again and repeat the change.`,
          field: 'expectedVersion',
          rule: 'version-current',
          suggestion: null,
          args: { code, version: String(this.version(stream)) },
        },
      ]);
    }
    const has = (key: string) => p[key] !== null && p[key] !== undefined;
    const saved: MockTemplate = {
      companyId,
      code,
      description: has('description') || create ? str(p.description).trim() : existing!.description,
      lines: has('lines') || create ? templateLines(p.lines) : existing!.lines,
      reverseNextDay: has('reverseNextDay') ? p.reverseNextDay === true : (existing?.reverseNextDay ?? false),
    };
    const errors: TypedError[] = [];
    if (!saved.description) errors.push({ code: 'journal.description-required', message: 'Say what the entry is for.', field: 'description', rule: 'description-required', suggestion: null });
    errors.push(...this.journalLineErrors(saved.lines, companyId));
    if (errors.length > 0) return refusedOutcome(commandId, errors);
    // An unchanged template saves nothing (services J78): no event, no new version.
    if (existing && JSON.stringify(templateState(existing)) === JSON.stringify(templateState(saved))) {
      return { result: result(simulate ? 'simulated' : 'committed', commandId) };
    }
    const event: EventSummary = { type: 'record.saved', stream, data: templateState(saved) };
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, { events: [event] }),
      events: [event],
      apply: () => {
        if (existing) Object.assign(existing, saved);
        else this.templates.push(saved);
      },
      changes: [{ stream, type: 'record.saved', before: existing ? templateState(existing) : null, after: templateState(saved) }],
    };
  }

  /** journal.post-recurring (month-end G23-G26, recurring-journal-ui RJ60-RJ62): the template's lines as GJ-n. */
  private postTemplate(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const code = str(p.code).trim();
    const postingDate = str(p.postingDate);
    const template = this.templates.find((t) => t.companyId === companyId && t.code === code);
    if (!template) {
      return refusedOutcome(commandId, [
        { code: 'journal.recurring-not-found', message: `There is no recurring journal with the code '${code}'.`, field: 'code', rule: 'recurring-exists', suggestion: { command: 'journal.create-recurring', reason: 'Create the recurring journal first.' } },
      ]);
    }
    if (!/^\d{4}-\d{2}-\d{2}$/.test(postingDate)) {
      return refusedOutcome(commandId, [{ code: 'contract.invalid-payload', message: 'Enter the posting date.', field: 'postingDate', rule: 'required', suggestion: null }]);
    }
    if (postingDate < this.firstOpenDate) return refusedOutcome(commandId, [this.periodClosed(postingDate)]);
    const posted = this.journals.find((j) => j.companyId === companyId && j.recurringCode === code && j.postingDate === postingDate && !j.reversedOn);
    if (posted) {
      return refusedOutcome(commandId, [
        {
          code: 'journal.recurring-already-posted',
          message: `Recurring journal ${code} was already posted for ${postingDate} as ${posted.no}.`,
          field: 'postingDate',
          rule: 'recurring-once-per-date',
          suggestion: { command: 'journal.reverse', reason: `Reverse ${posted.no} first if it should be posted again.` },
          args: { code, date: postingDate, no: posted.no },
        },
      ]);
    }
    const errors = this.journalLineErrors(template.lines, companyId);
    if (errors.length > 0) return refusedOutcome(commandId, errors);
    const reverseOn = template.reverseNextDay ? addDays(postingDate, 1) : null;
    return this.postJournalLines(companyId, simulate, commandId, postingDate, template.description, template.lines, reverseOn, code);
  }

  /** journal.post (general-journal-ui GJU33, month-end G1-G5): a manual journal as GJ-n, listed by journal.list. */
  private postJournal(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const postingDate = str(p.postingDate);
    const description = str(p.description).trim();
    const reverseOn = str(p.reverseOn) || null;
    const lines = templateLines(p.lines);
    const errors: TypedError[] = [];
    if (!/^\d{4}-\d{2}-\d{2}$/.test(postingDate)) {
      errors.push({ code: 'contract.invalid-payload', message: 'Enter the posting date.', field: 'postingDate', rule: 'required', suggestion: null });
    } else if (postingDate < this.firstOpenDate) {
      errors.push(this.periodClosed(postingDate));
    }
    if (!description) errors.push({ code: 'journal.description-required', message: 'Say what the entry is for.', field: 'description', rule: 'description-required', suggestion: null });
    if (reverseOn !== null && reverseOn <= postingDate) {
      errors.push({ code: 'journal.reverse-date-invalid', message: `The reversal date ${reverseOn} must be after the posting date ${postingDate}.`, field: 'reverseOn', rule: 'reversal-after-posting', suggestion: null });
    }
    errors.push(...this.journalLineErrors(lines, companyId));
    if (errors.length > 0) return refusedOutcome(commandId, errors);
    return this.postJournalLines(companyId, simulate, commandId, postingDate, description, lines, reverseOn, null);
  }

  /**
   * Posts checked lines as the company's next GJ-n: the journal (listed by journal.list, read as general-journal), its
   * entry and, with a reversal date, the entry's reversal under the same number; the result carries the journal lines and
   * the number (a preview when simulated).
   */
  private postJournalLines(
    companyId: string,
    simulate: boolean,
    commandId: string,
    postingDate: string,
    description: string,
    lines: readonly TemplateLine[],
    reverseOn: string | null,
    recurringCode: string | null,
  ): Outcome {
    const no = `GJ-${this.journals.filter((j) => j.companyId === companyId).length + 1}`;
    const journal: MockJournal = {
      companyId,
      no,
      postingDate,
      description,
      lines: lines.map((l) => ({ ...l })),
      reverseOn,
      reversedOn: null,
      recurringCode,
    };
    const ledgerLines: LedgerLine[] = journal.lines.map((l) => ({
      account: l.account,
      accountName: this.accountName(l.account, companyId),
      amount: l.amount,
      currency: 'EUR',
      description: l.description ?? journal.description,
      party: null,
      facts: [],
    }));
    const stream = journalStream(companyId, no);
    const event: EventSummary = {
      type: 'ledger.journal-posted',
      stream,
      data: { no, postingDate, description: journal.description, lines: journal.lines, reverseOn, recurringCode },
    };
    const entries: Outcome['entries'] = [{ postingDate, documentNo: no, description: journal.description, lines: ledgerLines }];
    if (reverseOn) entries.push({ postingDate: reverseOn, documentNo: no, description: journal.description, lines: ledgerLines.map((l) => ({ ...l, amount: negate(l.amount) })) });
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, {
        events: [event],
        journalLines: ledgerLines.map(toJournalLine),
        numbers: [{ series: 'GJ', number: no, preview: simulate }],
      }),
      events: [event],
      apply: () => {
        this.journals.push(journal);
      },
      entries,
      // The journal's stream starts at version 1, as on the server; its History shows the posting.
      changes: [{ stream, type: 'ledger.journal-posted', before: null, after: event.data }],
    };
  }

  /** V4: a credit memo for an invoice in full; it reverses every line of the invoice's entry. */
  private postCreditMemo(p: Payload, companyId: string, simulate: boolean, commandId: string): Outcome {
    const errors: TypedError[] = [];
    const invoiceNo = str(p.invoiceNo);
    const invoice = this.invoices.find((i) => i.no === invoiceNo && i.companyId === companyId);
    const postingDate = str(p.postingDate);
    if (!invoice) {
      errors.push({ code: 'invoice.not-found', message: `No posted sales invoice has the number '${invoiceNo}'.`, field: 'invoiceNo', rule: 'invoice-exists', suggestion: null });
    } else if (invoice.status === 'credited') {
      errors.push({ code: 'invoice.already-credited', message: `Invoice ${invoice.no} is already credited.`, field: 'invoiceNo', rule: 'credit-once', suggestion: null });
    }
    if (!postingDate) errors.push({ code: 'contract.invalid-payload', message: 'Enter the posting date.', field: 'postingDate', rule: 'required', suggestion: null });
    else if (postingDate < this.firstOpenDate) errors.push(this.periodClosed(postingDate));
    else if (invoice && postingDate && postingDate < invoice.postingDate) {
      errors.push({ code: 'credit-memo.before-invoice', message: `A credit memo cannot be dated before its invoice (${invoice.postingDate}).`, field: 'postingDate', rule: 'after-invoice', suggestion: null });
    }
    // Spec ui-polish U13, U14: an optional reason, trimmed, at most 250 characters.
    const reason = str(p.reason).trim() || null;
    if (reason && reason.length > 250) {
      errors.push({ code: 'credit-memo.reason-too-long', message: `The reason is ${reason.length} characters long; at most 250 are allowed.`, field: 'reason', rule: 'reason-length', suggestion: null });
    }
    if (errors.length > 0 || !invoice) return refusedOutcome(commandId, errors);

    const original = this.ledger.find((e) => e.companyId === companyId && e.documentNo === invoice.no);
    const no = `SC-${this.creditMemos.filter((m) => m.companyId === companyId).length + 1}`;
    const stream = `sales.credit-memo/${no}`;
    const lines: LedgerLine[] = (original?.lines ?? []).map((l) => ({
      ...l,
      amount: negate(l.amount),
      description: l.description ? l.description.replace(invoice.no, no) : '',
      // The credit memo's own facts (explain-palette-et E5): sourced to it, its tax date, no due date or terms.
      facts: l.facts
        .filter((f) => f.code !== 'document.due-date' && f.code !== 'document.payment-terms')
        .map((f) => (f.source === `sales.invoice/${invoice.no}` ? { ...f, source: stream } : f))
        .map((f) => (f.code === 'tax.date' ? { ...f, value: postingDate, source: stream } : f)),
    }));
    const memo: CreditMemo = {
      id: no,
      companyId,
      no,
      invoiceId: invoice.id,
      invoiceNo: invoice.no,
      customerId: invoice.customerId,
      customerName: invoice.customerName,
      postingDate,
      net: invoice.net,
      tax: invoice.tax,
      total: invoice.total,
      reason,
    };
    const documentDate = str(p.documentDate) || postingDate;
    const posted: EventSummary = {
      type: 'sales.credit-memo-posted',
      data: {
        no,
        invoiceNo: invoice.no,
        customerId: invoice.customerId,
        customerName: invoice.customerName,
        postingDate,
        documentDate,
        vatDate: postingDate,
        currency: invoice.currency,
        exchangeRate: '1',
        net: memo.net,
        tax: memo.tax,
        total: memo.total,
        totalAccounting: memo.total,
        reason,
      },
      stream,
    };
    const credited: EventSummary = { type: 'sales.invoice-credited', data: { invoiceNo: invoice.no, creditMemoNo: no }, stream: `sales.invoice/${invoice.id}` };
    return {
      result: result(simulate ? 'simulated' : 'committed', commandId, {
        events: [posted, credited],
        journalLines: lines.map(toJournalLine),
        numbers: [{ series: 'SC', number: no, preview: simulate }],
      }),
      events: [posted, credited],
      apply: () => {
        this.creditMemos.push(memo);
        invoice.status = 'credited';
        invoice.creditMemoNo = no;
      },
      entries: [{ postingDate, documentNo: no, description: null, lines }],
      changes: [
        { stream, type: 'sales.credit-memo-posted', before: null, after: { no, invoiceNo: invoice.no, postingDate, total: memo.total } },
        { stream: `sales.invoice/${invoice.id}`, type: 'sales.invoice-credited', before: invoiceState(invoice), after: { ...invoiceState(invoice), status: 'credited' } },
      ],
    };
  }

  private periodClosed(postingDate: string): TypedError {
    // The closed period is the posting date's month; args as the server sends them (explain-palette-et decision 12).
    const from = `${postingDate.slice(0, 7)}-01`;
    const to = addDays(addMonths(from, 1), -1);
    return {
      code: 'period.closed',
      message: `The period ${from}–${to} is closed; nothing can post on ${postingDate}.`,
      field: 'postingDate',
      rule: 'period-open',
      suggestion: { command: 'period.reopen', reason: `Reopen the period ${from}–${to}, or post on ${this.firstOpenDate} or later.` },
      args: { date: postingDate, from, to, firstOpen: this.firstOpenDate },
    };
  }
}

/** A saved record version as the client lists it with the events (spec ui-polish U51). */
function saved(stream: string, data: Record<string, unknown>): EventSummary {
  return { type: 'record.saved', stream, data };
}

/** The demo company's 2026 periods, latest first: closed before the first open date (spec ui-polish U44). */
function periods2026(firstOpenDate: string) {
  return Array.from({ length: 12 }, (_, i) => 12 - i).map((month) => {
    const start = `2026-${String(month).padStart(2, '0')}-01`;
    const end = `2026-${String(month).padStart(2, '0')}-${String(new Date(Date.UTC(2026, month, 0)).getUTCDate()).padStart(2, '0')}`;
    return { id: start, start, end, status: start < firstOpenDate ? 'closed' : 'open', allowedCommands: null };
  });
}

function invoiceState(i: Invoice): Record<string, unknown> {
  return { no: i.no, status: i.status, customerId: i.customerId, postingDate: i.postingDate, dueDate: i.dueDate, total: i.total };
}

/** A 400 of the read surface: one typed error, as the server refuses a query parameter. */
function badQuery(code: string, message: string, field: string): MockResponse {
  return { status: 400, body: { errors: [{ code, message, field, rule: code, suggestion: null }] } };
}

/** True when the text from a word start of the value starts with q (both upper-cased), as the server matches (LU10). */
function searchMatches(value: unknown, q: string): boolean {
  const text = str(value).toUpperCase();
  if (text.startsWith(q)) return true;
  const word = /[\p{L}\p{N}]/u;
  for (let i = 1; i + q.length <= text.length; i++) {
    if (word.test(text[i]!) && !word.test(text[i - 1]!) && text.startsWith(q, i)) return true;
  }
  return false;
}

/** A document number in number order: the text before the trailing digits, then the digits as a number (SI-9 before SI-10). */
function numberKey(value: unknown): [string, number] {
  const m = /^(.*?)(\d*)$/.exec(str(value));
  return [m?.[1] ?? '', m?.[2] ? Number(m[2]) : -1];
}

function compareNumbers(a: unknown, b: unknown): number {
  const [pa, na] = numberKey(a);
  const [pb, nb] = numberKey(b);
  return pa < pb ? -1 : pa > pb ? 1 : na - nb;
}

/**
 * GET /queries/{name} of the mock with the server's list parameters (spec list-usability section 1 and 2): `q` on the
 * query's search columns (word starts), `sort` on its sortable columns (default order without it; ties by number or id,
 * `-x` the exact reverse of `x`), `{field}From` / `{field}To` ranges, and equality filters (a status one of its options).
 * What the query cannot do is refused with the server's typed 400s. `limit` and `after` are ignored (one page).
 */
function listQuery(name: string, all: Record<string, unknown>[], params: URLSearchParams): MockResponse {
  const meta = (CONTRACTS_BODY.queries as QueryMeta[]).find((q) => q.name === name);
  const search = meta?.search ?? [];
  const sortable = meta?.sortable ?? [];
  const ranges = meta?.ranges ?? [];
  let rows = all;
  let sort = meta?.defaultSort;
  // The open items without `status` are the open ones, as the server's (paged-read-models L35).
  if (name === 'open-item.list' && !params.has('status')) rows = rows.filter((row) => row.status === 'open');
  for (const [key, value] of params.entries()) {
    if (key === 'limit' || key === 'after') continue;
    if (key === 'q') {
      if (search.length === 0) return badQuery('query.unknown-filter', `'q' is not a filter of query '${name}'.`, 'q');
      const q = value.trim().toUpperCase();
      if (q !== '') rows = rows.filter((row) => search.some((field) => searchMatches(row[field], q)));
      continue;
    }
    if (key === 'sort') {
      if (!/^-?[A-Za-z][A-Za-z0-9]*$/.test(value) || !sortable.includes(value.replace(/^-/, ''))) {
        return badQuery('query.invalid-sort', `'${value}' is not a sort of query '${name}'. Its sortable columns: ${sortable.join(', ') || 'none'}.`, 'sort');
      }
      sort = value;
      continue;
    }
    const range = ranges.find((field) => key === `${field}From` || key === `${field}To`);
    if (range) {
      if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || Number.isNaN(Date.parse(`${value}T00:00:00Z`))) return badQuery('query.invalid-filter', `'${value}' is not a date of the form yyyy-MM-dd.`, key);
      rows = rows.filter((row) => (key.endsWith('From') ? str(row[range]) >= value : str(row[range]) <= value));
      continue;
    }
    const options = meta?.columns.find((c) => c.name === key)?.options?.map((o) => o.value) ?? [];
    if (options.length > 0 && !options.includes(value)) return badQuery('query.invalid-filter', `'${value}' is not a value of '${key}'.`, key);
    // Other filters: ?column=value keeps the rows whose column equals the value.
    rows = rows.filter((row) => str(row[key]) === value);
  }

  if (sort) {
    const field = sort.replace(/^-/, '');
    const byNumber = rows.length > 0 && 'number' in rows[0]!;
    const compare = (a: Record<string, unknown>, b: Record<string, unknown>) => {
      const x = str(a[field]).toUpperCase();
      const y = str(b[field]).toUpperCase();
      const byField = field === 'number' ? 0 : x < y ? -1 : x > y ? 1 : 0;
      if (byField !== 0) return byField;
      if (byNumber) return compareNumbers(a.number, b.number);
      return str(a.id) < str(b.id) ? -1 : str(a.id) > str(b.id) ? 1 : 0;
    };
    rows = [...rows].sort(compare);
    if (sort.startsWith('-')) rows.reverse();
  }

  return { status: 200, body: rows };
}

/** A recurring journal template's record stream, keyed by company and code as the server keys it. */
const templateStream = (companyId: string, code: string) => `ledger.recurring-journal/${companyId}:${code}`;

/** A general journal's stream, keyed by company and number as the server keys it. */
const journalStream = (companyId: string, no: string) => `ledger.journal/${companyId}:${no}`;

/** The sum of the debit (positive) amounts, at two decimals: a template's or a journal's total. */
function debits(lines: readonly TemplateLine[]): string {
  return roundDecimal(addDecimals('0', ...lines.filter((l) => !l.amount.startsWith('-')).map((l) => l.amount)), 2);
}

/** Dimension values as one text, `CODE=VALUE` joined by `, `, or null for none (general-journal-ui GJU20). */
function dimensionText(dimensions: TemplateLine['dimensions']): string | null {
  return dimensions && dimensions.length > 0 ? dimensions.map((d) => `${d.dimension}=${d.value}`).join(', ') : null;
}

/** The lines of a template command as the server keeps them: amounts at two decimals, a blank text as none. */
function templateLines(value: unknown): TemplateLine[] {
  if (!Array.isArray(value)) return [];
  return value.map((raw) => {
    const line = (raw ?? {}) as Payload;
    const amount = str(line.amount);
    const dimensions = Array.isArray(line.dimensions) && line.dimensions.length > 0 ? (line.dimensions as { dimension: string; value: string }[]).map((d) => ({ dimension: str(d.dimension), value: str(d.value) })) : null;
    return {
      account: str(line.account).trim(),
      amount: /^-?\d+(\.\d+)?$/.test(amount) ? roundDecimal(amount, Math.max(2, amount.split('.')[1]?.length ?? 0)) : amount,
      description: str(line.description).trim() || null,
      dimensions,
    };
  });
}

/** A template as the server's RecurringJournalState. */
function templateState(t: MockTemplate): Record<string, unknown> {
  return { code: t.code, description: t.description, lines: t.lines, reverseNextDay: t.reverseNextDay };
}

/** A plan's answer in the server's wire form, from what each step did (or would do). `version`: see `stepAnswer`. */
function planAnswer(planId: string, mode: 'simulate' | 'execute', committed: boolean, ran: readonly { command: string; outcome: Outcome }[], policy: HeldPolicy | null = null, version?: (stream: string) => number): PlanAnswer {
  return {
    planId,
    mode,
    committed,
    duplicate: false,
    succeeded: true,
    steps: ran.map(({ command, outcome }) => stepAnswer(command, outcome, version)),
    errors: [],
    warnings: ran.flatMap(({ outcome }) => outcome.result.warnings),
    policy,
  };
}

function notFound(code: string, message: string, field: string | null = null): MockResponse {
  return { status: 404, body: { errors: [{ code, message, field, rule: 'exists', suggestion: null }] } };
}

function refused(commandId: string, errors: TypedError[]): MockResponse {
  return { status: 403, body: result('refused', commandId, { errors }) };
}

/** A refusal for each of the commands that the user's scopes do not cover, once per command. */
const missingScopes = (commands: readonly string[], user: MockUser): TypedError[] =>
  [...new Set(commands)].flatMap((command) => {
    const scope = scopeOf(command);
    if (user.scopes.includes(scope)) return [];
    return [{ code: 'auth.missing-scope', message: `You need the "${scope}" scope to run ${command}.`, field: null, rule: scope, args: { command, scope }, suggestion: null }];
  });

/** GET /principals/{id} of the mock: the dev users by email, and the intake agent acting for the accountant. */
function mockPrincipal(id: string) {
  const person = (email: string) => {
    const user = DEV_USERS.find((u) => u.email === email);
    return user ? { id: user.email, kind: 'person', name: user.name, email: user.email, onBehalfOf: null } : null;
  };
  if (id === 'intake') return { id, kind: 'agent', name: 'Intake', email: null, onBehalfOf: person('accountant@dev') };
  return person(id);
}
