import type { components } from './generated/openapi';
import type { Exact } from './reports';

/*
 * The VAT reconciliation across periods as the web app reads it (docs/specs/standard-reports.md section 5, #95):
 * `GET /vat/reconciliation/{returnCode}?from&to`, scope reporting.read. The shapes are generated from the module's public
 * records; every amount is the server's exact text. A refused read rejects with ReportRequestError (./reports), also a
 * busy server (503 `vat.reconciliation-busy`), with the seconds of its Retry-After.
 */

/** The reconciliation of one return over a range of periods. */
export type VatReconciliationReport = Exact<components['schemas']['VatReconciliationReport']>;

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

/** The server's JSON (parsed with `parseJsonExact`); refuses a body that is not a VAT reconciliation. */
export function adaptVatReconciliation(_raw: unknown): VatReconciliationReport {
  throw new Error('Not implemented (#95, increment G).');
}
