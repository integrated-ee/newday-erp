import type { VatReconciliationCheckRow, VatReconciliationPeriod, VatReconciliationReport } from '../api/vatReconciliation';
import type { Locale, TypedError } from '../contracts/types';
import type { MessageKey } from '../i18n/messages';
import { labelIn } from '../vatReturns/format';

/*
 * What the VAT reconciliation page and its CSV file both say (docs/specs/standard-reports.md SRG5, SRG10, #95): one
 * source, so the file's fields are the shown ones.
 */

/** The captions of the rows per period and check, and of the totals (SR71). */
export const PERIOD_COLUMNS = [
  'vat.period',
  'vat.status',
  'vat.check',
  'vat.declared',
  'vat.changeFiled',
  'vat.booked',
  'vat.ledger',
  'vat.boxDifference',
  'vat.ledgerDifference',
  'vat.allowance',
  'vat.reconciles',
] as const satisfies readonly MessageKey[];

/** The captions of the movement on the tax accounts. */
export const ACCOUNT_COLUMNS = [
  'vat.check',
  'reports.accounts',
  'reports.opening',
  'vat.movement',
  'vat.settlements',
  'reports.closing',
  'vat.ledger',
  'vat.taxDateDifference',
] as const satisfies readonly MessageKey[];

const STATUS = {
  open: 'vat.status.open',
  filed: 'vat.status.filed',
  amended: 'vat.status.amended',
} as const satisfies Record<VatReconciliationPeriod['status'], MessageKey>;

/** The caption of a period's status. */
export const statusKey = (period: VatReconciliationPeriod): MessageKey => STATUS[period.status];

/** The period a warning is about (`periods[i]`); undefined for a warning about anything else. */
export function warnedPeriod(report: VatReconciliationReport, warning: TypedError): VatReconciliationPeriod | undefined {
  const index = /^periods\[(\d+)\]$/.exec(warning.field ?? '')?.[1];
  return index === undefined ? undefined : report.periods[Number(index)];
}

/** Whether an amendment of the period is due: the server names such a period in a warning. */
export const amendmentDue = (report: VatReconciliationReport, period: VatReconciliationPeriod): boolean =>
  report.warnings.some((warning) => warnedPeriod(report, warning) === period);

/** A check's mark. One whose ledger is not known was compared in part only, so it never says a plain yes. */
export function markKey(check: VatReconciliationCheckRow): MessageKey {
  if (!check.reconciles) return 'widget.no';
  return check.ledger === null ? 'vat.reconcilesPartly' : 'widget.yes';
}

/** A check's name in `locale`, by its code: the totals and the accounts carry the code only. */
export function checkName(report: VatReconciliationReport, code: string, locale: Locale): string {
  const check = report.periods.flatMap((period) => period.checks).find((c) => c.code === code);
  return labelIn(check?.labels ?? {}, locale, code);
}
