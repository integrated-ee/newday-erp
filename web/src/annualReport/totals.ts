import type { AnnualReportCheck, AnnualReportStatement } from '../api/annualReports';

/*
 * The comparatives' totals while the person types (spec docs/specs/annual-report.md AR64, #89): computed in the browser
 * from the definition's own formulas (`+ - *`, `sum(A..B)`, `sum(A, B)`, parentheses), exactly, on decimal text.
 * Signatures only (increment C, tests first).
 */

/** A check over the computed amounts. */
export interface CheckResult extends AnnualReportCheck {
  leftAmount: string;
  rightAmount: string;
  /** `leftAmount` − `rightAmount`. */
  difference: string;
  holds: boolean;
}

export interface ComputedTotals {
  /** Every line's amount but the headings', by code, as canonical decimal text with two decimals; a line not entered is 0.00. */
  amounts: Readonly<Record<string, string>>;
  checks: CheckResult[];
}

/** The totals and checks of `entered` (canonical decimal text by line code; a line left out is zero). */
export function computeTotals(statements: readonly AnnualReportStatement[], checks: readonly AnnualReportCheck[], entered: Readonly<Record<string, string>>): ComputedTotals {
  throw new Error(`Not implemented: totals of ${statements.length} statements, ${checks.length} checks and ${Object.keys(entered).length} amounts.`);
}
