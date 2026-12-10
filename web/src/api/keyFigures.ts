import type { TypedError } from '../contracts/types';
import type { components } from './generated/openapi';
import { appPagePath } from '../views/viewDefinition';

/*
 * The home page's key figures client (spec docs/specs/home-key-figures.md, #403): `GET /home/key-figures` of module
 * `home`, read with parseJsonExact so amounts stay exact text. The shapes are generated from the module's public records
 * (KeyFigures and the records it holds) through contracts/openapi.json into ./generated/openapi (HK73): the names below
 * are aliases, nothing here defines a wire record a second time.
 */

/**
 * A wire record as the web app holds it after parseJsonExact and the adapter: every JSON number as its exact text
 * (amounts and counts alike; the panel only formats them).
 */
type Exact<T> = T extends number ? string : T extends readonly (infer U)[] ? Exact<U>[] : T extends object ? { [K in keyof T]: Exact<T[K]> } : T;

/** The answer of `GET /home/key-figures`. */
export type KeyFigures = Exact<components['schemas']['KeyFigures']>;

export type CashFigures = NonNullable<KeyFigures['cash']>;

export type BankAccountFigure = CashFigures['bankAccounts'][number];

export type CashAccountFigure = CashFigures['accounts'][number];

export type OpenItemFigures = NonNullable<KeyFigures['receivables']>;

export type BalanceSheetFigures = NonNullable<KeyFigures['balanceSheet']>;

export type ProfitAndLossFigures = NonNullable<KeyFigures['profitAndLoss']>;

export type PeriodFigures = ProfitAndLossFigures['month'];

export type VatFigures = NonNullable<KeyFigures['vat']>;

export type WorkFigure = KeyFigures['work'][number];

export type KeyFigureLink = CashFigures['link'];

export type KeyFigureLinkKind = KeyFigureLink['kind'];

/** What the home page asks the server; `HttpApiClient` implements it (company header, token, exact decimals). */
export interface KeyFiguresClient {
  /** `GET /home/key-figures[?asOf=]`. */
  keyFigures(companyId: string, options?: { asOf?: string }, signal?: AbortSignal): Promise<KeyFigures>;
}

/** A refused read: 400, 403 or 404 with the server's typed errors. */
export class KeyFiguresRequestError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: TypedError[],
  ) {
    super(message);
    this.name = 'KeyFiguresRequestError';
  }
}

/** True when `client` can read the key figures. */
export function isKeyFiguresClient(client: unknown): client is KeyFiguresClient {
  return typeof client === 'object' && client !== null && typeof (client as KeyFiguresClient).keyFigures === 'function';
}

// ---- The adapter: refuses a body that is not the record, so the page never shows figures half-read ----------------

type Json = Record<string, unknown>;

const isObject = (v: unknown): v is Json => typeof v === 'object' && v !== null && !Array.isArray(v);

function invalid(what: string): never {
  throw new Error(`The server's answer is not ${what}.`);
}

function object(raw: unknown, what: string): Json {
  return isObject(raw) ? raw : invalid(what);
}

function list(raw: unknown, what: string): unknown[] {
  return Array.isArray(raw) ? raw : invalid(what);
}

function text(raw: unknown, what: string): string {
  return typeof raw === 'string' ? raw : invalid(what);
}

const nullableText = (raw: unknown, what: string): string | null => (raw === null || raw === undefined ? null : text(raw, what));

/** A wire number (exact text after parseJsonExact, or a JS number) as its text: the server's digits are kept. */
function number(raw: unknown, what: string): string {
  if (typeof raw === 'string' && /^-?\d+(\.\d+)?$/.test(raw.trim())) return raw.trim();
  if (typeof raw === 'number' && Number.isFinite(raw)) return String(raw);
  return invalid(what);
}

const nullableNumber = (raw: unknown, what: string): string | null => (raw === null || raw === undefined ? null : number(raw, what));

function bool(raw: unknown, what: string): boolean {
  return typeof raw === 'boolean' ? raw : invalid(what);
}

function labels(raw: unknown, what: string): Record<string, string> {
  const o = object(raw, what);
  return Object.fromEntries(Object.entries(o).filter((e): e is [string, string] => typeof e[1] === 'string'));
}

/** A section the server left out (null) stays null; a section it sent must be the record. */
function section<T>(raw: unknown, read: (o: Json) => T): T | null {
  return raw === null || raw === undefined ? null : read(object(raw, 'a key figures section'));
}

const LINK_KINDS: readonly KeyFigureLinkKind[] = ['list', 'record', 'report', 'aged-report', 'gl-detail', 'vat-period', 'queue', 'page'];

function link(raw: unknown): KeyFigureLink {
  const l = object(raw, 'a key figure link');
  const kind = LINK_KINDS.find((k) => k === l.kind) ?? invalid('a key figure link');
  return {
    kind,
    target: text(l.target, 'a key figure link'),
    parameters: list(l.parameters ?? [], 'a key figure link').map((item) => {
      const p = object(item, 'a link parameter');
      return { name: text(p.name, 'a link parameter'), value: text(p.value, 'a link parameter') };
    }),
  };
}

function cash(c: Json): CashFigures {
  const what = 'the money figures';
  return {
    total: number(c.total, what),
    unclearedEntries: number(c.unclearedEntries, what),
    bankAccounts: list(c.bankAccounts, what).map((item) => {
      const w = 'a bank account figure';
      const b = object(item, w);
      return {
        code: text(b.code, w),
        name: text(b.name, w),
        currency: text(b.currency, w),
        glAccount: text(b.glAccount, w),
        balance: number(b.balance, w),
        statementDate: nullableText(b.statementDate, w),
        statementBalance: nullableNumber(b.statementBalance, w),
        difference: nullableNumber(b.difference, w),
        unclearedEntries: number(b.unclearedEntries, w),
        link: link(b.link),
      };
    }),
    accounts: list(c.accounts, what).map((item) => {
      const w = 'a cash account figure';
      const a = object(item, w);
      return { account: text(a.account, w), name: text(a.name, w), balance: number(a.balance, w), link: link(a.link) };
    }),
    link: link(c.link),
  };
}

function openItems(o: Json): OpenItemFigures {
  const w = 'the open item figures';
  return {
    open: number(o.open, w),
    overdue: number(o.overdue, w),
    overdueCount: number(o.overdueCount, w),
    oldestOverdueDueDate: nullableText(o.oldestOverdueDueDate, w),
    oldestOverdueDays: nullableNumber(o.oldestOverdueDays, w),
    dueSoon: number(o.dueSoon, w),
    dueSoonCount: number(o.dueSoonCount, w),
    dueSoonTo: text(o.dueSoonTo, w),
    ledger: number(o.ledger, w),
    difference: number(o.difference, w),
    link: link(o.link),
  };
}

function balanceSheet(b: Json): BalanceSheetFigures {
  const w = 'the balance sheet figures';
  return {
    assets: number(b.assets, w),
    liabilities: number(b.liabilities, w),
    equity: number(b.equity, w),
    result: number(b.result, w),
    liabilitiesAndEquity: number(b.liabilitiesAndEquity, w),
    link: link(b.link),
  };
}

function period(raw: unknown): PeriodFigures {
  const w = 'a period figure';
  const p = object(raw, w);
  return {
    from: text(p.from, w),
    to: text(p.to, w),
    revenue: number(p.revenue, w),
    expenses: number(p.expenses, w),
    profit: number(p.profit, w),
    link: link(p.link),
  };
}

const nullablePeriod = (raw: unknown): PeriodFigures | null => (raw === null || raw === undefined ? null : period(raw));

function profitAndLoss(p: Json): ProfitAndLossFigures {
  return {
    month: period(p.month),
    monthLastYear: nullablePeriod(p.monthLastYear),
    yearToDate: nullablePeriod(p.yearToDate),
    yearToDateLastYear: nullablePeriod(p.yearToDateLastYear),
  };
}

function vat(v: Json): VatFigures {
  const w = 'the VAT figures';
  return {
    returnCode: text(v.returnCode, w),
    returnLabels: labels(v.returnLabels ?? {}, w),
    periodStart: text(v.periodStart, w),
    periodEnd: text(v.periodEnd, w),
    to: text(v.to, w),
    dueDate: nullableText(v.dueDate, w),
    overdue: bool(v.overdue, w),
    ended: bool(v.ended, w),
    payable: number(v.payable, w),
    link: link(v.link),
  };
}

function work(raw: unknown): WorkFigure {
  const w = 'a work figure';
  const i = object(raw, w);
  return { code: text(i.code, w), labels: labels(i.labels ?? {}, w), count: number(i.count, w), more: bool(i.more, w), link: link(i.link) };
}

/** Reads a parsed (parseJsonExact) body as KeyFigures; throws on a body that is not the record. */
export function adaptKeyFigures(raw: unknown): KeyFigures {
  const r = object(raw, 'the key figures');
  return {
    asOf: text(r.asOf, 'the key figures'),
    currency: text(r.currency, 'the key figures'),
    cash: section(r.cash, cash),
    receivables: section(r.receivables, openItems),
    payables: section(r.payables, openItems),
    balanceSheet: section(r.balanceSheet, balanceSheet),
    profitAndLoss: section(r.profitAndLoss, profitAndLoss),
    vat: section(r.vat, vat),
    work: list(r.work, 'the key figures').map(work),
  };
}

// ---- Links: one address per kind (spec "Links"), never a per-figure map ------------------------------------------

const enc = encodeURIComponent;

/** `?name=value&…` in the link's order, every part URI-encoded; empty when there are none. */
function query(parameters: readonly { name: string; value: string }[]): string {
  return parameters.length === 0 ? '' : `?${parameters.map((p) => `${enc(p.name)}=${enc(p.value)}`).join('&')}`;
}

const parameter = (link: KeyFigureLink, name: string): string => link.parameters.find((p) => p.name === name)?.value ?? '';

/** The web address of a key figure's link (spec home-key-figures, Links). */
export function keyFigureHref(link: KeyFigureLink): string {
  switch (link.kind) {
    case 'list':
      return `/views/${enc(link.target)}${query(link.parameters)}`;
    case 'record':
      return `/records/${enc(link.target)}/${enc(parameter(link, 'id'))}`;
    case 'report':
      return `/reports/run/${enc(link.target)}${query(link.parameters)}`;
    case 'aged-report':
      return `/reports/aged/${enc(link.target)}${query(link.parameters)}`;
    case 'gl-detail':
      return `/reports/gl-detail${query(link.parameters)}`;
    case 'vat-period':
      return `/vat-returns/${enc(link.target)}/${enc(parameter(link, 'periodStart'))}`;
    case 'queue':
      return '#queue';
    case 'page':
      // An app page by its key (auto-pack-updates §7: the System modules page); home when the web has no such page.
      return appPagePath(link.target) ?? '/';
  }
}
