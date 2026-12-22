import type { TypedError } from '../contracts/types';
import { adaptError } from './adapt';
import type { components } from './generated/openapi';
import { amount, invalid, isObject, list, nullableAmount, object, text, type Exact } from './reports';
import type { LabelsByLanguage } from './vatReturns';

/*
 * The VAT reconciliation across periods as the web app reads it (docs/specs/standard-reports.md section 5, #95):
 * `GET /vat/reconciliation/{returnCode}?from&to`, scope reporting.read. The shapes are generated from the module's public
 * records; every amount is the server's exact text. A refused read rejects with ReportRequestError (./reports), also a
 * busy server (503 `vat.reconciliation-busy`), with the seconds of its Retry-After.
 */

/** The reconciliation of one return over a range of periods. */
export type VatReconciliationReport = Omit<Exact<components['schemas']['VatReconciliationReport']>, 'warnings'> & { warnings: TypedError[] };

export type VatReconciliationPeriod = VatReconciliationReport['periods'][number];

export type VatReconciliationCheckRow = VatReconciliationPeriod['checks'][number];

export type VatReconciliationTotal = VatReconciliationReport['totals'][number];

export type VatReconciliationAccounts = VatReconciliationReport['accounts'][number];

/** The range: every period that starts on or after `from` and on or before `to`. */
export interface VatReconciliationParams {
  from: string;
  to: string;
}

/** What the VAT reconciliation page asks the server, next to `VatReturnsClient` for the returns to choose from. */
export interface VatReconciliationClient {
  /** `GET /vat/reconciliation/{returnCode}?from&to`. */
  vatReconciliation(returnCode: string, params: VatReconciliationParams, companyId: string, signal?: AbortSignal): Promise<VatReconciliationReport>;
}

/** True when the client also reads VAT reconciliations (`HttpApiClient` does; a test double may not). */
export function isVatReconciliationClient(client: unknown): client is VatReconciliationClient {
  return isObject(client) && typeof (client as Partial<VatReconciliationClient>).vatReconciliation === 'function';
}

/** The route's path and query. */
export const vatReconciliationPath = (returnCode: string, { from, to }: VatReconciliationParams): string =>
  `/vat/reconciliation/${encodeURIComponent(returnCode)}?${new URLSearchParams({ from, to }).toString()}`;

const WHAT = 'a VAT reconciliation';

const labels = (raw: unknown): LabelsByLanguage =>
  Object.fromEntries(Object.entries(object(raw, WHAT)).filter((label): label is [string, string] => typeof label[1] === 'string'));

/** A yes or no; anything else is refused, so a verdict is never assumed. */
const flag = (raw: unknown): boolean => (typeof raw === 'boolean' ? raw : invalid(WHAT));

function oneOf<T extends string>(raw: unknown, values: readonly T[]): T {
  return values.find((value) => value === raw) ?? invalid(WHAT);
}

function period(raw: unknown): VatReconciliationPeriod {
  const p = object(raw, WHAT);
  return {
    start: text(p.start, WHAT),
    end: text(p.end, WHAT),
    status: oneOf(p.status, ['open', 'filed', 'amended']),
    next: oneOf(p.next, ['none', 'file', 'amend']),
    checks: list(p.checks, WHAT).map(check),
  };
}

function check(raw: unknown): VatReconciliationCheckRow {
  const c = object(raw, WHAT);
  return {
    code: text(c.code, WHAT),
    labels: labels(c.labels),
    declared: amount(c.declared, WHAT),
    filed: nullableAmount(c.filed, WHAT),
    booked: amount(c.booked, WHAT),
    ledger: nullableAmount(c.ledger, WHAT),
    boxDifference: amount(c.boxDifference, WHAT),
    ledgerDifference: nullableAmount(c.ledgerDifference, WHAT),
    allowance: amount(c.allowance, WHAT),
    reconciles: flag(c.reconciles),
  };
}

function total(raw: unknown): VatReconciliationTotal {
  const t = object(raw, WHAT);
  return {
    code: text(t.code, WHAT),
    declared: amount(t.declared, WHAT),
    filed: amount(t.filed, WHAT),
    booked: amount(t.booked, WHAT),
    ledger: nullableAmount(t.ledger, WHAT),
  };
}

function accounts(raw: unknown): VatReconciliationAccounts {
  const a = object(raw, WHAT);
  return {
    code: text(a.code, WHAT),
    accounts: list(a.accounts, WHAT).map((account) => text(account, WHAT)),
    sign: amount(a.sign, WHAT),
    opening: amount(a.opening, WHAT),
    movement: nullableAmount(a.movement, WHAT),
    settlements: nullableAmount(a.settlements, WHAT),
    closing: amount(a.closing, WHAT),
    ledger: nullableAmount(a.ledger, WHAT),
    taxDateDifference: nullableAmount(a.taxDateDifference, WHAT),
  };
}

/** The server's JSON (parsed with `parseJsonExact`); refuses a body that is not a VAT reconciliation. */
export function adaptVatReconciliation(raw: unknown): VatReconciliationReport {
  const r = object(raw, WHAT);
  return {
    returnCode: text(r.returnCode, WHAT),
    returnLabels: labels(r.returnLabels),
    from: text(r.from, WHAT),
    to: text(r.to, WHAT),
    periods: list(r.periods, WHAT).map(period),
    totals: list(r.totals, WHAT).map(total),
    accounts: list(r.accounts, WHAT).map(accounts),
    reconciles: flag(r.reconciles),
    warnings: list(r.warnings, WHAT).map((warning) => adaptError(warning) ?? invalid(WHAT)),
  };
}
