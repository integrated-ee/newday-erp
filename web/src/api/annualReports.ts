import type { TypedError } from '../contracts/types';
import type { components } from './generated/openapi';
import type { Exact, ReportCellQuery } from './reports';

/*
 * The annual report client and its types (spec docs/specs/annual-report.md section 7, #89): the routes
 * `GET /annual-reports`, `GET /annual-reports/{definition}/{fiscalYearStart}?on=` and
 * `GET /annual-reports/{definition}/mapping?fiscalYearStart=` (scope reporting.read). The shapes are generated from the
 * module's public records; amounts are exact decimal text, a filing's number is a number.
 *
 * Signatures only (increment C, tests first): the adapters and HttpApiClient's methods are the implementation's.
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

/** A read the server refused with typed errors (400, 403 or 404). */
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

/** The address of a report's file, for `DownloadClient.download`. */
export function annualReportFilePath(definition: string, fiscalYearStart: string, on: string): string {
  throw new Error(`Not implemented: the file path of ${definition} ${fiscalYearStart} on ${on}.`);
}

/** The JSON of `GET /annual-reports` (parsed with `parseJsonExact`). */
export function adaptAnnualReportList(raw: unknown): AnnualReportList {
  throw new Error(`Not implemented: adapting ${typeof raw}.`);
}

/** The JSON of `GET /annual-reports/{definition}/{fiscalYearStart}` (parsed with `parseJsonExact`). */
export function adaptAnnualReportPreview(raw: unknown): AnnualReportPreview {
  throw new Error(`Not implemented: adapting ${typeof raw}.`);
}

/** The JSON of `GET /annual-reports/{definition}/mapping` (parsed with `parseJsonExact`). */
export function adaptAnnualReportMapping(raw: unknown): AnnualReportMapping {
  throw new Error(`Not implemented: adapting ${typeof raw}.`);
}
