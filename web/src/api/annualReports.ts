import type { TypedError } from '../contracts/types';
import { adaptError } from './adapt';
import type { components } from './generated/openapi';
import { amount, cellQuery, int, invalid, isObject, list, longText, nullableAmount, nullableText, object, text, type Exact, type ReportCellQuery } from './reports';

/*
 * The annual report client and its types (spec docs/specs/annual-report.md section 7, #89): the routes
 * `GET /annual-reports`, `GET /annual-reports/{definition}/{fiscalYearStart}?on=` and
 * `GET /annual-reports/{definition}/mapping?fiscalYearStart=` (scope reporting.read). The shapes are generated from the
 * module's public records; amounts are exact decimal text, a filing's number is a number.
 * The adapters refuse a body that is not the record they read, so the page never shows a report half-read.
 */

type Schemas = components['schemas'];

type List = Exact<Schemas['AnnualReportList'], 'filingNo'>;
type Year = List['fiscalYears'][number];

/** A filing of a year; numbers run per definition, so only filings of the same definition are compared (AR72). */
export type AnnualReportFilingSummary = Year['filings'][number] & { definition: string };
export type AnnualReportFiscalYear = Omit<Year, 'filings'> & { filings: AnnualReportFilingSummary[] };
export type AnnualReportList = Omit<List, 'fiscalYears'> & { fiscalYears: AnnualReportFiscalYear[] };
export type AnnualReportMapping = Exact<Schemas['AnnualReportMappingView']>;
export type AnnualReportMappingAccount = AnnualReportMapping['accounts'][number];

type Preview = Exact<Schemas['AnnualReportPreview']>;
type Statement = Preview['statements'][number];

/** An amount with the queries that explain it: none for a total and for an entered amount. */
export interface AnnualReportAmount {
  value: string;
  legs: ReportCellQuery[];
}

/** A line; `formula` (a total's, else null) is what the Comparatives tab computes with (AR64). */
export type AnnualReportLine = Omit<Statement['lines'][number], 'current' | 'prior'> & {
  current: AnnualReportAmount | null;
  prior: AnnualReportAmount | null;
  formula: string | null;
};

export type AnnualReportStatement = Omit<Statement, 'lines'> & { lines: AnnualReportLine[] };

/** Two lines that must be equal in every column. */
export interface AnnualReportCheck {
  code: string;
  left: string;
  right: string;
}

export interface AnnualReportFile {
  fileName: string;
  mediaType: string;
  content: string;
  sha256: string;
}

export type AnnualReportPreview = Omit<Preview, 'statements' | 'errors' | 'warnings' | 'file'> & {
  statements: AnnualReportStatement[];
  checks: AnnualReportCheck[];
  errors: TypedError[];
  warnings: TypedError[];
  file: AnnualReportFile | null;
};

/** What the Annual report page asks of the client. `HttpApiClient` implements it. */
export interface AnnualReportsClient {
  listAnnualReports(companyId: string, signal?: AbortSignal): Promise<AnnualReportList>;
  getAnnualReport(definition: string, fiscalYearStart: string, on: string, companyId: string, signal?: AbortSignal): Promise<AnnualReportPreview>;
  getAnnualReportMapping(definition: string, fiscalYearStart: string, companyId: string, signal?: AbortSignal): Promise<AnnualReportMapping>;
}

/** A read the server refused with typed errors (400, 403, 404, or 503 when it cannot read). */
export class AnnualReportRequestError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: TypedError[],
  ) {
    super(message);
    this.name = 'AnnualReportRequestError';
  }
}

/** True when `client` can read annual reports. */
export function isAnnualReportsClient(client: unknown): client is AnnualReportsClient {
  const c = client as Partial<AnnualReportsClient> | null;
  return typeof c?.listAnnualReports === 'function' && typeof c.getAnnualReport === 'function' && typeof c.getAnnualReportMapping === 'function';
}

/** The address of a report, for the reads and the download. */
const reportPath = (definition: string, fiscalYearStart: string) => `/annual-reports/${encodeURIComponent(definition)}/${encodeURIComponent(fiscalYearStart)}`;

/** The address of a report of a filing date. */
export function annualReportPath(definition: string, fiscalYearStart: string, on: string): string {
  return `${reportPath(definition, fiscalYearStart)}?on=${encodeURIComponent(on)}`;
}

/** The address of the mapping with a fiscal year's amounts. */
export function annualReportMappingPath(definition: string, fiscalYearStart: string): string {
  return `${reportPath(definition, 'mapping')}?fiscalYearStart=${encodeURIComponent(fiscalYearStart)}`;
}

/** The address of a report's file, for `DownloadClient.download`. */
export function annualReportFilePath(definition: string, fiscalYearStart: string, on: string): string {
  return `${reportPath(definition, fiscalYearStart)}/file?on=${encodeURIComponent(on)}`;
}

/** The value when it is one of `known`; a newer server's value refuses the body rather than showing it wrongly. */
function oneOf<T extends string>(raw: unknown, known: readonly T[], what: string): T {
  return known.includes(raw as T) ? (raw as T) : invalid(what);
}

/** Labels by language code. */
function labels(raw: unknown, what: string): Record<string, string> {
  return Object.fromEntries(Object.entries(object(raw, what)).filter((e): e is [string, string] => typeof e[1] === 'string'));
}

const strings = (raw: unknown, what: string): string[] => list(raw ?? [], what).map((v) => text(v, what));

const errors = (raw: unknown, what: string): TypedError[] => list(raw ?? [], what).map((e) => adaptError(e) ?? invalid(what));

const LIST = 'a list of annual reports';

/** The JSON of `GET /annual-reports` (parsed with `parseJsonExact`). */
export function adaptAnnualReportList(raw: unknown): AnnualReportList {
  const r = object(raw, LIST);
  return {
    definitions: list(r.definitions, LIST).map((item) => {
      const d = object(item, LIST);
      return {
        code: text(d.code, LIST),
        labels: labels(d.labels, LIST),
        versions: list(d.versions, LIST).map((v) => {
          const version = object(v, LIST);
          return { validFrom: text(version.validFrom, LIST), taxonomy: text(version.taxonomy, LIST) };
        }),
      };
    }),
    fiscalYears: list(r.fiscalYears, LIST).map((item) => {
      const y = object(item, LIST);
      return {
        start: text(y.start, LIST),
        end: text(y.end, LIST),
        ended: y.ended === true,
        ledgerStatus: nullableText(y.ledgerStatus),
        filings: list(y.filings ?? [], LIST).map((f) => {
          const filing = object(f, LIST);
          return { definition: text(filing.definition, LIST), filingNo: int(filing.filingNo), on: text(filing.on, LIST), sha256: text(filing.sha256, LIST) };
        }),
        latestHash: nullableText(y.latestHash),
      };
    }),
  };
}

const PREVIEW = 'an annual report';

/** A file as the report or a filing carries it; its content exactly as the server wrote it. */
export function adaptAnnualReportFile(raw: unknown): AnnualReportFile {
  const f = object(raw, PREVIEW);
  return { fileName: text(f.fileName, PREVIEW), mediaType: text(f.mediaType, PREVIEW), content: text(f.content, PREVIEW), sha256: text(f.sha256, PREVIEW) };
}

function lineAmount(raw: unknown): AnnualReportAmount | null {
  if (raw === null || raw === undefined) return null;
  const a = object(raw, PREVIEW);
  // A leg goes back to explain exactly as the server sent it (AR61).
  return { value: amount(a.value, PREVIEW), legs: list(a.legs ?? [], PREVIEW).map(cellQuery) };
}

/** The JSON of `GET /annual-reports/{definition}/{fiscalYearStart}` (parsed with `parseJsonExact`). */
export function adaptAnnualReportPreview(raw: unknown): AnnualReportPreview {
  const p = object(raw, PREVIEW);
  const year = object(p.fiscalYear, PREVIEW);
  const prior = object(p.priorYear, PREVIEW);
  return {
    definition: text(p.definition, PREVIEW),
    version: text(p.version, PREVIEW),
    taxonomy: text(p.taxonomy, PREVIEW),
    on: text(p.on, PREVIEW),
    fiscalYear: { start: text(year.start, PREVIEW), end: text(year.end, PREVIEW) },
    priorYear: { start: nullableText(prior.start), end: nullableText(prior.end), source: oneOf(prior.source, ['books', 'entered', 'none'], PREVIEW) },
    statements: list(p.statements, PREVIEW).map((item) => {
      const s = object(item, PREVIEW);
      return {
        code: text(s.code, PREVIEW),
        labels: labels(s.labels, PREVIEW),
        kind: oneOf(s.kind, ['balance-at-end', 'change-over-year'], PREVIEW),
        lines: list(s.lines, PREVIEW).map((entry) => {
          const l = object(entry, PREVIEW);
          return {
            code: text(l.code, PREVIEW),
            labels: labels(l.labels, PREVIEW),
            element: nullableText(l.element),
            kind: oneOf(l.kind, ['mapped', 'total', 'year-result', 'heading'], PREVIEW),
            sign: oneOf(l.sign, ['debit', 'credit'], PREVIEW),
            required: l.required === true,
            current: lineAmount(l.current),
            prior: lineAmount(l.prior),
            operands: strings(l.operands, PREVIEW),
            members: list(l.members ?? [], PREVIEW).map((m) => {
              const member = object(m, PREVIEW);
              return { dimension: text(member.dimension, PREVIEW), member: text(member.member, PREVIEW) };
            }),
            formula: nullableText(l.formula),
          };
        }),
      };
    }),
    checks: list(p.checks ?? [], PREVIEW).map((item) => {
      const c = object(item, PREVIEW);
      return { code: text(c.code, PREVIEW), left: text(c.left, PREVIEW), right: text(c.right, PREVIEW) };
    }),
    errors: errors(p.errors, PREVIEW),
    warnings: errors(p.warnings, PREVIEW),
    file: p.file === null || p.file === undefined ? null : adaptAnnualReportFile(p.file),
    journalPosition: longText(p.journalPosition),
    readAt: text(p.readAt, PREVIEW),
  };
}

const MAPPING = "an annual report's mapping";

/** The JSON of `GET /annual-reports/{definition}/mapping` (parsed with `parseJsonExact`). */
export function adaptAnnualReportMapping(raw: unknown): AnnualReportMapping {
  const m = object(raw, MAPPING);
  return {
    definition: text(m.definition, MAPPING),
    version: text(m.version, MAPPING),
    fiscalYearStart: nullableText(m.fiscalYearStart),
    accounts: list(m.accounts, MAPPING).map((item) => {
      const a = object(item, MAPPING);
      return {
        account: text(a.account, MAPPING),
        name: text(a.name, MAPPING),
        category: oneOf(a.category, ['asset', 'liability', 'equity', 'income', 'expense'], MAPPING),
        line: nullableText(a.line),
        source: oneOf(a.source, ['company', 'default', 'rule', 'none'], MAPPING),
        companyLine: nullableText(a.companyLine),
        current: nullableAmount(a.current, MAPPING),
        prior: nullableAmount(a.prior, MAPPING),
        unmappedWithAmount: a.unmappedWithAmount === true,
      };
    }),
  };
}

/** The files of a year's filings from the record `annual-report-year`, by filing number (AR71): each exactly as filed. */
export function filedFiles(values: Readonly<Record<string, unknown>>): ReadonlyMap<number, AnnualReportFile> {
  const filings = Array.isArray(values.filings) ? values.filings.filter(isObject) : [];
  return new Map(filings.map((f) => [int(f.filingNo), adaptAnnualReportFile(f.file)]));
}
