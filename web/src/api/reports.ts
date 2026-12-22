import type { TypedError } from '../contracts/types';
import type { components } from './generated/openapi';

/*
 * The report routes of the reporting module (docs/specs/slice-4/reporting.md R81-R84) and the catalogue (spec
 * reports-and-navigation-ui RN1-RN4), as the web app reads them. The shapes are generated from the module's public
 * records (ReportResult, GlDetailPage, AgedReport, CellExplanation, ReportCatalogEntry) through contracts/openapi.json
 * into ./generated/openapi (spec generated-module-routes GR27-GR28): camelCase, enums kebab-case, dates yyyy-MM-dd.
 * Nothing here defines a wire record a second time; the names below are aliases the pages use.
 *
 * Numbers are read with parseJsonExact, which keeps every JSON number as its exact text: `Exact<...>` says so, so
 * amounts and longs (sequences, positions, versions) are text. The few small integers the pages compute with (a line
 * index, days, a bucket) are named and stay numbers, as the adapters have always read them (RN tests). The adapters
 * refuse a body that is not the record they read, so a page never shows a report half-read.
 */

/** The generated schemas of contracts/openapi.json. */
type Schemas = components['schemas'];

/**
 * A wire record as the web app holds it after parseJsonExact and the adapters: every JSON number as its exact text,
 * except the members named in `Small` (small integers the adapters read as numbers).
 */
export type Exact<T, Small extends string = never> = T extends number
  ? string
  : T extends readonly (infer U)[]
    ? Exact<U, Small>[]
    : T extends object
      ? { [K in keyof T]: K extends Small ? T[K] : Exact<T[K], Small> }
      : T;

/** A report the company can run (RN1). */
export type ReportCatalogEntry = Exact<Schemas['ReportCatalogEntry']>;

export type ReportCatalogKind = ReportCatalogEntry['kind'];

/** A caption in another UI language than English. */
export type ReportText = ReportCatalogEntry['translations'][number];

/** A statement's answer. */
export type ReportResult = Exact<Schemas['ReportResult']>;

/** A global dimension filter, `dimension=CODE:VALUE` in the address. */
export type DimensionFilter = ReportResult['dimensions'][number];

export type ReportResultColumn = ReportResult['columns'][number];

export type ReportResultRow = ReportResult['rows'][number];

export type ReportCell = ReportResultRow['cells'][number];

/** What a cell is computed from. Opaque to the UI except `measure` and `operands`; explain sends it back unchanged. */
export type ReportCellQuery = ReportCell['query'];

export type ReportCellRef = ReportCellQuery['cell'];

export type ReportChecks = ReportResult['checks'];

/** One page of the G/L detail; a line's index is a number. */
export type GlDetailPage = Exact<Schemas['GlDetailPage'], 'index'>;

export type GlDetailAccount = GlDetailPage['accounts'][number];

export type GlDetailLine = GlDetailAccount['lines'][number];

/** A journal party, e.g. `{ kind: 'customer', id: 'C' }`. */
export type PartyRef = NonNullable<GlDetailLine['party']>;

/** An aged report; the bucket bounds, days overdue and an item's bucket are numbers. */
export type AgedReport = Exact<Schemas['AgedReport'], 'fromDays' | 'toDays' | 'daysOverdue' | 'bucket'>;

export type AgedBucket = AgedReport['buckets'][number];

export type AgedParty = AgedReport['parties'][number];

export type AgedItem = AgedParty['items'][number];

export type ControlAccountCheck = AgedReport['controlAccounts'][number];

/** The accounts and lines behind one cell; a line's index is a number. */
export type CellExplanation = Exact<Schemas['CellExplanation'], 'index'>;

export type CellAccountTotal = CellExplanation['accounts'][number];

export type CellLine = CellExplanation['lines'][number];

/** `GET /reports/run/{code}` parameters; `from` left out for an as-of statement. */
export interface StatementParams {
  from?: string;
  to: string;
  knownAt?: string;
  dimensions?: DimensionFilter[];
}

/** `GET /reports/gl-detail` parameters. */
export interface GlDetailParams {
  from: string;
  to: string;
  accounts?: string;
  knownAt?: string;
  dimensions?: DimensionFilter[];
  limit?: number;
  after?: string;
}

/** `GET /reports/aged/{kind}` parameters; `buckets` left out for the server's 30, 60, 90. */
export interface AgedParams {
  asOf: string;
  buckets?: number[];
}

/** What the report pages ask the server (spec reports-and-navigation-ui, Model). `HttpApiClient` implements it. */
export interface ReportsClient {
  /** GET /reports. */
  listReports(companyId: string, signal?: AbortSignal): Promise<ReportCatalogEntry[]>;
  /** GET /reports/run/{code}?from&to&knownAt&dimension. */
  runReport(code: string, params: StatementParams, companyId: string, signal?: AbortSignal): Promise<ReportResult>;
  /** GET /reports/gl-detail?from&to&accounts&knownAt&dimension&limit&after. */
  glDetail(params: GlDetailParams, companyId: string, signal?: AbortSignal): Promise<GlDetailPage>;
  /** GET /reports/aged/{kind}?asOf&buckets. */
  agedReport(kind: AgedReport['kind'], params: AgedParams, companyId: string, signal?: AbortSignal): Promise<AgedReport>;
  /** POST /reports/explain with `{ query, maxLines }`; `query` exactly as the result carried it. */
  explainReportCell(query: ReportCellQuery, companyId: string, maxLines?: number): Promise<CellExplanation>;
}

/** A report request the server refused (400, 403, 404, or 503 when it is busy) with typed errors. */
export class ReportRequestError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: TypedError[],
    /** The seconds of the answer's Retry-After, when it named them (a busy server). */
    readonly retryAfterSeconds?: number,
  ) {
    super(message);
    this.name = 'ReportRequestError';
  }
}

/*
 * The checks below are shared with the annual report's adapters (./annualReports), whose cells are the same queries.
 */

export type Json = Record<string, unknown>;

export const isObject = (v: unknown): v is Json => typeof v === 'object' && v !== null && !Array.isArray(v);

/** Refuses a body that is not the record being read. */
export function invalid(what: string): never {
  throw new Error(`The server's answer is not ${what}.`);
}

export function object(raw: unknown, what: string): Json {
  return isObject(raw) ? raw : invalid(what);
}

export function list(raw: unknown, what: string): unknown[] {
  return Array.isArray(raw) ? raw : invalid(what);
}

export function text(raw: unknown, what: string): string {
  return typeof raw === 'string' ? raw : invalid(what);
}

export const nullableText = (raw: unknown): string | null => (typeof raw === 'string' ? raw : null);

/** A wire decimal (exact text after parseJsonExact, or a JS number) as its text: the server's digits are kept. */
export function amount(raw: unknown, what: string): string {
  if (typeof raw === 'string' && /^-?\d+(\.\d+)?$/.test(raw.trim())) return raw.trim();
  if (typeof raw === 'number' && Number.isFinite(raw)) return String(raw);
  return invalid(what);
}

export const nullableAmount = (raw: unknown, what: string): string | null => (raw === null || raw === undefined ? null : amount(raw, what));

/** A long (sequence, position, version) as a digit string, never through a float when the text is exact. */
export function longText(raw: unknown): string {
  if (typeof raw === 'string' && /^-?\d+$/.test(raw.trim())) return raw.trim();
  if (typeof raw === 'number' && Number.isInteger(raw)) return String(raw);
  return '0';
}

/** A small integer (a line index, days, a bucket) as a number. */
export function int(raw: unknown): number {
  const n = typeof raw === 'number' ? raw : typeof raw === 'string' ? Number(raw) : NaN;
  return Number.isFinite(n) ? n : 0;
}

const nullableInt = (raw: unknown): number | null => (raw === null || raw === undefined ? null : int(raw));

/** Translations; an answer from an older server without them reads as an empty list. */
function translations(raw: unknown): ReportText[] {
  if (!Array.isArray(raw)) return [];
  return raw.filter(isObject).flatMap((t) => (typeof t.language === 'string' && typeof t.text === 'string' ? [{ language: t.language, text: t.text }] : []));
}

function party(raw: unknown): PartyRef | null {
  return isObject(raw) && typeof raw.kind === 'string' && typeof raw.id === 'string' ? { kind: raw.kind, id: raw.id } : null;
}

function dimensions(raw: unknown): DimensionFilter[] {
  if (!Array.isArray(raw)) return [];
  return raw.filter(isObject).flatMap((d) => (typeof d.dimension === 'string' && typeof d.value === 'string' ? [{ dimension: d.dimension, value: d.value }] : []));
}

function cellRef(raw: unknown): ReportCellRef {
  const r = object(raw, 'a cell reference');
  return { row: text(r.row, 'a cell reference'), column: text(r.column, 'a cell reference') };
}

const MEASURES: readonly string[] = ['net', 'debit', 'credit', 'formula'];
const ROW_TYPES: readonly string[] = ['heading', 'accounts', 'total', 'formula'];
const CATALOG_KINDS: readonly string[] = ['statement', 'gl-detail', 'aged-receivables', 'aged-payables', 'vat-reconciliation'];

/**
 * A cell's query. Opaque to the web app (RN20): the object is kept as the server sent it (a copy), so explain sends it
 * back unchanged; only `cell`, `measure` and `operands` are checked, since the page reads them.
 */
export function cellQuery(raw: unknown): ReportCellQuery {
  const q = object(raw, 'a cell query');
  cellRef(q.cell);
  if (typeof q.measure !== 'string' || !MEASURES.includes(q.measure)) invalid('a cell query');
  if (q.operands !== undefined) list(q.operands, 'a cell query').forEach(cellRef);
  return structuredClone(q) as unknown as ReportCellQuery;
}

/** True when the client also serves reports (`HttpApiClient` does; a test double may not). */
export function isReportsClient(client: unknown): client is ReportsClient {
  const c = client as Partial<ReportsClient> | null;
  return typeof c?.listReports === 'function' && typeof c.runReport === 'function' && typeof c.glDetail === 'function' && typeof c.agedReport === 'function' && typeof c.explainReportCell === 'function';
}

/** The catalogue from `GET /reports` (parsed with parseJsonExact). */
export function adaptReportCatalog(raw: unknown): ReportCatalogEntry[] {
  return list(raw, 'a report catalogue').map((item) => {
    const e = object(item, 'a report catalogue entry');
    if (typeof e.kind !== 'string' || !CATALOG_KINDS.includes(e.kind)) invalid('a report catalogue entry');
    return {
      kind: e.kind as ReportCatalogKind,
      code: nullableText(e.code),
      name: text(e.name, 'a report catalogue entry'),
      translations: translations(e.translations),
      parameters: e.parameters === 'as-of' ? 'as-of' : 'period',
    };
  });
}

/** A `ReportResult` (parsed with parseJsonExact). */
export function adaptReportResult(raw: unknown): ReportResult {
  const r = object(raw, 'a report result');
  const checks = isObject(r.checks) ? r.checks : {};
  const strings = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : []);
  return {
    code: text(r.code, 'a report result'),
    name: text(r.name, 'a report result'),
    translations: translations(r.translations),
    definitionVersion: longText(r.definitionVersion),
    from: text(r.from, 'a report result'),
    to: text(r.to, 'a report result'),
    knownAt: nullableText(r.knownAt),
    dimensions: dimensions(r.dimensions),
    currency: typeof r.currency === 'string' ? r.currency : '',
    columns: list(r.columns, 'a report result').map((item) => {
      const c = object(item, 'a report column');
      return {
        code: text(c.code, 'a report column'),
        label: text(c.label, 'a report column'),
        // Kept as the server sent it (no page reads it): a newer server's column type must not refuse the report.
        type: (typeof c.type === 'string' ? c.type : '') as ReportResultColumn['type'],
        from: nullableText(c.from),
        to: nullableText(c.to),
        translations: translations(c.translations),
      };
    }),
    rows: list(r.rows, 'a report result').map((item) => {
      const row = object(item, 'a report row');
      if (typeof row.type !== 'string' || !ROW_TYPES.includes(row.type)) invalid('a report row');
      return {
        code: text(row.code, 'a report row'),
        label: text(row.label, 'a report row'),
        type: row.type as ReportResultRow['type'],
        account: nullableText(row.account),
        parent: nullableText(row.parent),
        cells: list(row.cells ?? [], 'a report row').map((cell) => {
          const c = object(cell, 'a report cell');
          return { column: text(c.column, 'a report cell'), amount: nullableAmount(c.amount, 'a report cell'), query: cellQuery(c.query) };
        }),
        translations: translations(row.translations),
      };
    }),
    journalPosition: longText(r.journalPosition),
    checks: {
      unmappedAccounts: strings(checks.unmappedAccounts),
      accountsMappedTwice: strings(checks.accountsMappedTwice),
      unbalancedColumns: strings(checks.unbalancedColumns),
    },
  };
}

/** A `GlDetailPage` (parsed with parseJsonExact). */
export function adaptGlDetailPage(raw: unknown): GlDetailPage {
  const p = object(raw, 'a G/L detail page');
  return {
    from: text(p.from, 'a G/L detail page'),
    to: text(p.to, 'a G/L detail page'),
    accounts: list(p.accounts, 'a G/L detail page').map((item) => {
      const a = object(item, 'a G/L detail account');
      return {
        account: text(a.account, 'a G/L detail account'),
        name: nullableText(a.name),
        opening: amount(a.opening, 'a G/L detail account'),
        debit: amount(a.debit, 'a G/L detail account'),
        credit: amount(a.credit, 'a G/L detail account'),
        closing: amount(a.closing, 'a G/L detail account'),
        lines: list(a.lines ?? [], 'a G/L detail account').map((line) => {
          const l = object(line, 'a G/L detail line');
          return {
            sequence: longText(l.sequence),
            index: int(l.index),
            postingDate: text(l.postingDate, 'a G/L detail line'),
            documentNo: nullableText(l.documentNo),
            description: nullableText(l.description),
            amount: amount(l.amount, 'a G/L detail line'),
            balance: amount(l.balance, 'a G/L detail line'),
            party: party(l.party),
            closing: l.closing === true,
          };
        }),
      };
    }),
    next: nullableText(p.next),
    journalPosition: longText(p.journalPosition),
  };
}

/** An `AgedReport` (parsed with parseJsonExact). */
export function adaptAgedReport(raw: unknown): AgedReport {
  const r = object(raw, 'an aged report');
  const amounts = (v: unknown) => list(v, 'an aged report').map((a) => amount(a, 'an aged report'));
  const kind = r.kind === 'payables' ? 'payables' : r.kind === 'receivables' ? 'receivables' : invalid('an aged report');
  return {
    kind,
    asOf: text(r.asOf, 'an aged report'),
    currency: typeof r.currency === 'string' ? r.currency : '',
    buckets: list(r.buckets, 'an aged report').map((item) => {
      const b = object(item, 'an aged bucket');
      return { code: text(b.code, 'an aged bucket'), label: typeof b.label === 'string' ? b.label : '', fromDays: nullableInt(b.fromDays), toDays: nullableInt(b.toDays) };
    }),
    parties: list(r.parties, 'an aged report').map((item) => {
      const p = object(item, 'an aged party');
      return {
        party: party(p.party) ?? invalid('an aged party'),
        name: typeof p.name === 'string' ? p.name : '',
        amounts: amounts(p.amounts),
        total: amount(p.total, 'an aged party'),
        items: list(p.items ?? [], 'an aged party').map((entry) => {
          const i = object(entry, 'an aged item');
          return {
            documentNo: text(i.documentNo, 'an aged item'),
            kind: typeof i.kind === 'string' ? i.kind : '',
            account: typeof i.account === 'string' ? i.account : '',
            postingDate: text(i.postingDate, 'an aged item'),
            dueDate: text(i.dueDate, 'an aged item'),
            daysOverdue: int(i.daysOverdue),
            bucket: int(i.bucket),
            currency: typeof i.currency === 'string' ? i.currency : '',
            remaining: amount(i.remaining, 'an aged item'),
            remainingAccounting: amount(i.remainingAccounting, 'an aged item'),
          };
        }),
      };
    }),
    totals: amounts(r.totals),
    total: amount(r.total, 'an aged report'),
    controlAccounts: list(r.controlAccounts ?? [], 'an aged report').map((item) => {
      const c = object(item, 'a control account check');
      return {
        account: text(c.account, 'a control account check'),
        ledger: amount(c.ledger, 'a control account check'),
        aged: amount(c.aged, 'a control account check'),
        difference: amount(c.difference, 'a control account check'),
      };
    }),
  };
}

/** A `CellExplanation` (parsed with parseJsonExact). */
export function adaptCellExplanation(raw: unknown): CellExplanation {
  const e = object(raw, 'a cell explanation');
  return {
    query: cellQuery(e.query),
    amount: amount(e.amount, 'a cell explanation'),
    accounts: list(e.accounts ?? [], 'a cell explanation').map((item) => {
      const a = object(item, 'an account total');
      return { account: text(a.account, 'an account total'), name: nullableText(a.name), amount: amount(a.amount, 'an account total') };
    }),
    lines: list(e.lines ?? [], 'a cell explanation').map((item) => {
      const l = object(item, 'an explained line');
      return {
        sequence: longText(l.sequence),
        index: int(l.index),
        postingDate: text(l.postingDate, 'an explained line'),
        documentNo: nullableText(l.documentNo),
        description: nullableText(l.description),
        account: text(l.account, 'an explained line'),
        amount: amount(l.amount, 'an explained line'),
        party: party(l.party),
        closing: l.closing === true,
      };
    }),
    truncated: e.truncated === true,
  };
}

function appendReadOptions(search: URLSearchParams, params: { knownAt?: string; dimensions?: DimensionFilter[] }) {
  if (params.knownAt !== undefined) search.set('knownAt', params.knownAt);
  for (const d of params.dimensions ?? []) search.append('dimension', `${d.dimension}:${d.value}`);
}

/** The query of a statement run: `from` (left out for an as-of statement), `to`, `knownAt`, repeatable `dimension`. */
export function statementSearch(params: StatementParams): URLSearchParams {
  const search = new URLSearchParams();
  if (params.from !== undefined) search.set('from', params.from);
  search.set('to', params.to);
  appendReadOptions(search, params);
  return search;
}

/** The query of a G/L detail page: `from`, `to`, `accounts`, `knownAt`, `dimension`, `limit`, `after`. */
export function glDetailSearch(params: GlDetailParams): URLSearchParams {
  const search = new URLSearchParams({ from: params.from, to: params.to });
  if (params.accounts !== undefined) search.set('accounts', params.accounts);
  appendReadOptions(search, params);
  if (params.limit !== undefined) search.set('limit', String(params.limit));
  if (params.after !== undefined) search.set('after', params.after);
  return search;
}

/** The query of an aged report: `asOf` and comma-separated `buckets`. */
export function agedSearch(params: AgedParams): URLSearchParams {
  const search = new URLSearchParams({ asOf: params.asOf });
  if (params.buckets !== undefined && params.buckets.length > 0) search.set('buckets', params.buckets.join(','));
  return search;
}
