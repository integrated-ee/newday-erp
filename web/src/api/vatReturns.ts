import type { TypedError } from '../contracts/types';
import { adaptError } from './adapt';

/*
 * The VAT returns client and its types (spec docs/specs/vat-returns-web.md, #373): the tax periods a company must file
 * and one period with its filings and the preview of its return, from the hosted routes `GET /vat/periods` and
 * `GET /vat/periods/{returnCode}/{periodStart}` (scope reporting.read). The types mirror the server's JSON
 * (ContractJson: camelCase, enums kebab-case, dates yyyy-MM-dd); amounts are kept as exact decimal text.
 */

/** Display names by language code, e.g. `{ en: 'VAT returns', et: 'Käibemaksudeklaratsioonid' }`. */
export type LabelsByLanguage = Record<string, string>;

export type TaxPeriodStatus = 'open' | 'filed' | 'amended';
export type TaxFilingKind = 'original' | 'amendment';
export type TaxFilingStatus = 'pending' | 'filed-by-hand' | 'accepted' | 'rejected' | 'failed';
export type TaxReturnNextStep = 'none' | 'file' | 'amend';
export type TaxReturnClamp = 'none' | 'positive-part' | 'negative-part';
export type TaxReturnAnnexGrouping = 'per-document' | 'per-party';

export interface TaxDocumentRef {
  /** `sales-invoice`, `sales-credit-memo`, `purchase-invoice` or `purchase-credit-memo` (also the record entity). */
  kind: string;
  no: string;
}

export interface TaxPeriodFilingSummary {
  filingNo: number;
  kind: TaxFilingKind;
  channel: string;
  status: TaxFilingStatus;
  reference: string | null;
}

/** One row of `GET /vat/periods`. */
export interface TaxPeriodSummary {
  returnCode: string;
  returnLabels: LabelsByLanguage;
  start: string;
  end: string;
  dueDate: string | null;
  status: TaxPeriodStatus;
  overdue: boolean;
  filingPending: boolean;
  lateDocuments: number;
  lastFiling: TaxPeriodFilingSummary | null;
  required: boolean;
  ended: boolean;
}

export interface TaxReturnSource {
  documentKind: string;
  documentNo: string;
  amount: string;
}

export interface TaxReturnBoxValue {
  code: string;
  amount: string;
  sources: TaxReturnSource[];
}

export interface TaxReturnAnnexRow {
  documentKind: string;
  documentNo: string;
  listedNo: string;
  documentDate: string;
  partyRegistrationNumber: string | null;
  partyName: string;
  documentNet: string;
  documentTotal: string;
  rate: string | null;
  base: string;
  tax: string;
  codes: string[];
}

export interface TaxReturnPartyAmount {
  column: string;
  amount: string;
  sources: TaxReturnSource[];
}

export interface TaxReturnPartyRow {
  vatNumber: string | null;
  partyName: string;
  amounts: TaxReturnPartyAmount[];
}

export interface TaxReturnAnnex {
  code: string;
  rows: TaxReturnAnnexRow[];
  partyRows: TaxReturnPartyRow[] | null;
}

export interface TaxReturn {
  returnCode: string;
  start: string;
  end: string;
  boxes: TaxReturnBoxValue[];
  annexes: TaxReturnAnnex[];
}

export interface TaxReturnFile {
  fileName: string;
  mediaType: string;
  content: string;
  hash: string;
}

export interface TaxReturnBoxChange {
  code: string;
  before: string;
  after: string;
  change: string;
}

export interface TaxReturnAnnexChange {
  code: string;
  added: TaxReturnAnnexRow[];
  removed: TaxReturnAnnexRow[];
  partyAdded: TaxReturnPartyRow[] | null;
  partyRemoved: TaxReturnPartyRow[] | null;
}

export interface TaxReturnDifference {
  boxes: TaxReturnBoxChange[];
  annexes: TaxReturnAnnexChange[];
}

/** One filing as filed (the period's state). */
export interface TaxReturnFiling {
  filingNo: number;
  kind: TaxFilingKind;
  channel: string;
  status: TaxFilingStatus;
  reference: string | null;
  problems: string[];
  return: TaxReturn;
  file: TaxReturnFile;
  difference: TaxReturnDifference | null;
  coveredLateDocuments: TaxDocumentRef[];
}

export interface TaxReturnTerm {
  box: string;
  factor: string;
}

export interface TaxReturnBoxLayout {
  code: string;
  labels: LabelsByLanguage;
  formula: TaxReturnTerm[] | null;
  clamp: TaxReturnClamp;
}

export interface TaxReturnAnnexColumnLayout {
  code: string;
  labels: LabelsByLanguage;
}

export interface TaxReturnAnnexLayout {
  code: string;
  labels: LabelsByLanguage;
  grouping: TaxReturnAnnexGrouping;
  columns: TaxReturnAnnexColumnLayout[];
}

export interface TaxReturnLayout {
  boxes: TaxReturnBoxLayout[];
  annexes: TaxReturnAnnexLayout[];
}

export interface TaxReconciliationCheck {
  code: string;
  labels: LabelsByLanguage;
  boxes: TaxReturnTerm[];
  accounts: string[];
  declared: string;
  booked: string;
  ledger: string;
  allowance: string;
  reconciles: boolean;
  /** False when the server could not read the ledger side (too many lines); `ledger` is then not a figure to show. */
  ledgerKnown: boolean;
}

export interface TaxFilingChannelInfo {
  code: string;
  electronic: boolean;
  formats: string[] | null;
}

export interface TaxReturnPreview {
  return: TaxReturn;
  file: TaxReturnFile | null;
  errors: TypedError[];
  next: TaxReturnNextStep;
  difference: TaxReturnDifference | null;
  reconciliation: TaxReconciliationCheck[];
  warnings: TypedError[];
  /**
   * Per annex warning, in the same order, the party it is about with its current name (spec command-warnings section 7,
   * CW56): the warning names the party by kind, id and number only; the page shows the name read now.
   */
  warningParties: TaxWarningParty[];
  channels: TaxFilingChannelInfo[];
}

/** The party of an annex warning (`preview.warningParties`), matched to its warning by `confirmKey`. */
export interface TaxWarningParty {
  confirmKey: string;
  partyKind: string;
  partyId: string;
  name: string;
}

/** `GET /vat/periods/{returnCode}/{periodStart}`. */
export interface TaxPeriodDetail {
  returnCode: string;
  returnLabels: LabelsByLanguage;
  start: string;
  end: string;
  dueDate: string | null;
  status: TaxPeriodStatus;
  overdue: boolean;
  filingPending: boolean;
  required: boolean;
  ended: boolean;
  filings: TaxReturnFiling[];
  lateDocuments: TaxDocumentRef[];
  layout: TaxReturnLayout;
  preview: TaxReturnPreview;
}

/** What the VAT returns pages ask the server; `HttpApiClient` implements it (company header, token, exact decimals). */
export interface VatReturnsClient {
  /** `GET /vat/periods`. */
  listTaxPeriods(companyId: string, signal?: AbortSignal): Promise<TaxPeriodSummary[]>;
  /** `GET /vat/periods/{returnCode}/{periodStart}`. */
  getTaxPeriod(returnCode: string, periodStart: string, companyId: string, signal?: AbortSignal): Promise<TaxPeriodDetail>;
}

/** A refused read: 400, 403, 404 or 503 with the server's typed errors. */
export class VatReturnsRequestError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: TypedError[],
  ) {
    super(message);
    this.name = 'VatReturnsRequestError';
  }
}

/** True when `client` can read VAT returns. */
export function isVatReturnsClient(client: unknown): client is VatReturnsClient {
  return typeof client === 'object' && client !== null && typeof (client as VatReturnsClient).listTaxPeriods === 'function' && typeof (client as VatReturnsClient).getTaxPeriod === 'function';
}

type Json = Record<string, unknown>;

const isObject = (v: unknown): v is Json => typeof v === 'object' && v !== null && !Array.isArray(v);
const text = (v: unknown, fallback = ''): string => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : fallback);
const nullableText = (v: unknown): string | null => (typeof v === 'string' ? v : typeof v === 'number' ? String(v) : null);
const flag = (v: unknown): boolean => v === true;
const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);
const objects = <T>(v: unknown, adapt: (raw: Json) => T): T[] => list(v).filter(isObject).map(adapt);
const strings = (v: unknown): string[] => list(v).filter((s): s is string => typeof s === 'string');
const integer = (v: unknown): number => {
  const n = typeof v === 'number' ? v : typeof v === 'string' ? Number(v) : NaN;
  return Number.isFinite(n) ? n : 0;
};

/** An amount as the exact text the server wrote (parseJsonExact keeps a number's literal). */
const amount = (v: unknown): string => text(v, '0');

function labels(v: unknown): LabelsByLanguage {
  const out: LabelsByLanguage = {};
  if (isObject(v)) for (const [k, value] of Object.entries(v)) if (typeof value === 'string') out[k] = value;
  return out;
}

function oneOf<T extends string>(v: unknown, values: readonly T[], fallback: T): T {
  return typeof v === 'string' && (values as readonly string[]).includes(v) ? (v as T) : fallback;
}

const PERIOD_STATUSES = ['open', 'filed', 'amended'] as const;
const FILING_KINDS = ['original', 'amendment'] as const;
const FILING_STATUSES = ['pending', 'filed-by-hand', 'accepted', 'rejected', 'failed'] as const;
const NEXT_STEPS = ['none', 'file', 'amend'] as const;
const CLAMPS = ['none', 'positive-part', 'negative-part'] as const;
const GROUPINGS = ['per-document', 'per-party'] as const;

const typedErrors = (v: unknown): TypedError[] => list(v).map(adaptError).filter((e): e is TypedError => e !== null);

const source = (raw: Json): TaxReturnSource => ({ documentKind: text(raw.documentKind), documentNo: text(raw.documentNo), amount: amount(raw.amount) });

const box = (raw: Json): TaxReturnBoxValue => ({ code: text(raw.code), amount: amount(raw.amount), sources: objects(raw.sources, source) });

const annexRow = (raw: Json): TaxReturnAnnexRow => ({
  documentKind: text(raw.documentKind),
  documentNo: text(raw.documentNo),
  listedNo: text(raw.listedNo),
  documentDate: text(raw.documentDate),
  partyRegistrationNumber: nullableText(raw.partyRegistrationNumber),
  partyName: text(raw.partyName),
  documentNet: amount(raw.documentNet),
  documentTotal: amount(raw.documentTotal),
  rate: nullableText(raw.rate),
  base: amount(raw.base),
  tax: amount(raw.tax),
  codes: strings(raw.codes),
});

const partyRow = (raw: Json): TaxReturnPartyRow => ({
  vatNumber: nullableText(raw.vatNumber),
  partyName: text(raw.partyName),
  amounts: objects(raw.amounts, (a) => ({ column: text(a.column), amount: amount(a.amount), sources: objects(a.sources, source) })),
});

const partyRows = (v: unknown): TaxReturnPartyRow[] | null => (Array.isArray(v) ? objects(v, partyRow) : null);

function taxReturn(raw: unknown): TaxReturn {
  const r = isObject(raw) ? raw : {};
  return {
    returnCode: text(r.returnCode),
    start: text(r.start),
    end: text(r.end),
    boxes: objects(r.boxes, box),
    annexes: objects(r.annexes, (a) => ({ code: text(a.code), rows: objects(a.rows, annexRow), partyRows: partyRows(a.partyRows) })),
  };
}

function file(raw: unknown): TaxReturnFile | null {
  if (!isObject(raw)) return null;
  return { fileName: text(raw.fileName), mediaType: text(raw.mediaType), content: text(raw.content), hash: text(raw.hash) };
}

function difference(raw: unknown): TaxReturnDifference | null {
  if (!isObject(raw)) return null;
  return {
    boxes: objects(raw.boxes, (b) => ({ code: text(b.code), before: amount(b.before), after: amount(b.after), change: amount(b.change) })),
    annexes: objects(raw.annexes, (a) => ({
      code: text(a.code),
      added: objects(a.added, annexRow),
      removed: objects(a.removed, annexRow),
      partyAdded: partyRows(a.partyAdded),
      partyRemoved: partyRows(a.partyRemoved),
    })),
  };
}

const documentRef = (raw: Json): TaxDocumentRef => ({ kind: text(raw.kind), no: text(raw.no) });

const term = (raw: Json): TaxReturnTerm => ({ box: text(raw.box), factor: amount(raw.factor) });

function filingSummary(raw: Json): TaxPeriodFilingSummary {
  return {
    filingNo: integer(raw.filingNo),
    kind: oneOf(raw.kind, FILING_KINDS, 'original'),
    channel: text(raw.channel),
    status: oneOf(raw.status, FILING_STATUSES, 'pending'),
    reference: nullableText(raw.reference),
  };
}

function filing(raw: Json): TaxReturnFiling {
  return {
    ...filingSummary(raw),
    problems: strings(raw.problems),
    return: taxReturn(raw.return),
    file: file(raw.file) ?? { fileName: '', mediaType: '', content: '', hash: '' },
    difference: difference(raw.difference),
    coveredLateDocuments: objects(raw.coveredLateDocuments, documentRef),
  };
}

function summary(raw: Json): TaxPeriodSummary {
  return {
    returnCode: text(raw.returnCode),
    returnLabels: labels(raw.returnLabels),
    start: text(raw.start),
    end: text(raw.end),
    dueDate: nullableText(raw.dueDate),
    status: oneOf(raw.status, PERIOD_STATUSES, 'open'),
    overdue: flag(raw.overdue),
    filingPending: flag(raw.filingPending),
    lateDocuments: integer(raw.lateDocuments),
    lastFiling: isObject(raw.lastFiling) ? filingSummary(raw.lastFiling) : null,
    required: raw.required !== false,
    ended: flag(raw.ended),
  };
}

/** The server's JSON of `GET /vat/periods` (parsed with `parseJsonExact`): the rows in the server's order. */
export function adaptTaxPeriodList(raw: unknown): TaxPeriodSummary[] {
  return objects(raw, summary);
}

/** The server's JSON of `GET /vat/periods/{returnCode}/{periodStart}` (parsed with `parseJsonExact`). */
export function adaptTaxPeriodDetail(raw: unknown): TaxPeriodDetail {
  const r = isObject(raw) ? raw : {};
  const layout = isObject(r.layout) ? r.layout : {};
  const preview = isObject(r.preview) ? r.preview : {};
  return {
    returnCode: text(r.returnCode),
    returnLabels: labels(r.returnLabels),
    start: text(r.start),
    end: text(r.end),
    dueDate: nullableText(r.dueDate),
    status: oneOf(r.status, PERIOD_STATUSES, 'open'),
    overdue: flag(r.overdue),
    filingPending: flag(r.filingPending),
    required: r.required !== false,
    ended: flag(r.ended),
    filings: objects(r.filings, filing),
    lateDocuments: objects(r.lateDocuments, documentRef),
    layout: {
      boxes: objects(layout.boxes, (b) => ({
        code: text(b.code),
        labels: labels(b.labels),
        formula: Array.isArray(b.formula) ? objects(b.formula, term) : null,
        clamp: oneOf(b.clamp, CLAMPS, 'none'),
      })),
      annexes: objects(layout.annexes, (a) => ({
        code: text(a.code),
        labels: labels(a.labels),
        grouping: oneOf(a.grouping, GROUPINGS, 'per-document'),
        columns: objects(a.columns, (c) => ({ code: text(c.code), labels: labels(c.labels) })),
      })),
    },
    preview: {
      return: taxReturn(preview.return),
      file: file(preview.file),
      errors: typedErrors(preview.errors),
      next: oneOf(preview.next, NEXT_STEPS, 'none'),
      difference: difference(preview.difference),
      reconciliation: objects(preview.reconciliation, (c) => ({
        code: text(c.code),
        labels: labels(c.labels),
        boxes: objects(c.boxes, term),
        accounts: strings(c.accounts),
        declared: amount(c.declared),
        booked: amount(c.booked),
        ledger: amount(c.ledger),
        allowance: amount(c.allowance),
        reconciles: flag(c.reconciles),
        ledgerKnown: c.ledgerKnown !== false,
      })),
      warnings: typedErrors(preview.warnings),
      warningParties: objects(preview.warningParties, (p) => ({
        confirmKey: text(p.confirmKey),
        partyKind: text(p.partyKind),
        partyId: text(p.partyId),
        name: text(p.name),
      })),
      channels: objects(preview.channels, (c) => ({
        code: text(c.code),
        electronic: flag(c.electronic),
        formats: Array.isArray(c.formats) ? strings(c.formats) : null,
      })),
    },
  };
}
