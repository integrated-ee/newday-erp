import type { Locale } from '../contracts/types';
import type { AgedReport, GlDetailAccount, ReportResult } from '../api/reports';
import type { VatReconciliationReport } from '../api/vatReconciliation';
import { MESSAGES, type MessageKey } from '../i18n/messages';
import { labelIn } from '../vatReturns/format';
import { agedColumnCaptions, columnCaption, rowCaption } from './captions';
import { ACCOUNT_COLUMNS, amendmentDue, checkName, markKey, PERIOD_COLUMNS, statusKey } from './vatReconciliationText';

/*
 * CSV export of the report pages (spec docs/specs/reports-and-navigation-ui.md RN51, #365). Built from the results,
 * never from the page's text. en: ',' between fields and '.' decimals; et: ';' and ','. No thousands separators, a
 * byte order mark first, lines ended by CRLF (RFC 4180), fields with the separator, a quote or a line break quoted.
 * Amounts are the server's text, padded to two decimals and never rounded (ADR 0004 §4: the page computes no amount).
 * Text fields (names, labels, document numbers, descriptions: some come from inbound e-invoices) that a spreadsheet
 * would read as a formula are neutralised with a leading apostrophe (CSV injection, OWASP); amounts are never touched.
 */

const BOM = String.fromCharCode(0xfeff);

const separatorOf = (locale: Locale) => (locale === 'et' ? ';' : ',');

/** An amount field: written as the number it is, never neutralised (a negative amount keeps its minus). */
interface AmountField {
  amount: string;
}

/** A field of a line: text (neutralised when it could be a formula) or an amount. */
type Field = string | AmountField;

/** An amount as CSV text: the server's digits, padded to two decimals, the language's decimal separator. */
function csvAmount(value: string | null, locale: Locale): AmountField {
  if (value === null || value === '') return { amount: '' };
  const m = /^(-?\d+)(?:\.(\d+))?$/.exec(value);
  if (!m) return { amount: value };
  const fraction = (m[2] ?? '').padEnd(2, '0');
  return { amount: `${m[1]}${locale === 'et' ? ',' : '.'}${fraction}` };
}

/** Characters a spreadsheet reads as the start of a formula. */
const FORMULA_START = /^[=+\-@\t\r]/;

/** One field: text that could be a formula gets a leading apostrophe; then quoted when it holds the separator, a quote or a line break (quotes doubled). */
function field(value: Field, separator: string): string {
  const text = typeof value === 'string' ? (FORMULA_START.test(value) ? `'${value}` : value) : value.amount;
  return text.includes(separator) || text.includes('"') || text.includes('\n') || text.includes('\r') ? `"${text.replace(/"/g, '""')}"` : text;
}

function file(lines: Field[][], locale: Locale): string {
  const separator = separatorOf(locale);
  return BOM + lines.map((line) => `${line.map((v) => field(v, separator)).join(separator)}\r\n`).join('');
}

/** The file of a statement: header (Description and the column captions), then one line per row. */
export function statementCsv(result: ReportResult, locale: Locale): string {
  const header = [MESSAGES[locale]['reports.description'], ...result.columns.map((c) => columnCaption(c, locale))];
  const lines = result.rows.map((row): Field[] => {
    const label = rowCaption(row, locale);
    if (row.type === 'heading') return [label, ...result.columns.map(() => '')];
    return [label, ...result.columns.map((c) => csvAmount(row.cells.find((cell) => cell.column === c.code)?.amount ?? null, locale))];
  });
  return file([header, ...lines], locale);
}

/** The file of the G/L detail: per account an opening line, its journal lines and a closing line. */
export function glDetailCsv(accounts: readonly GlDetailAccount[], locale: Locale): string {
  const m = MESSAGES[locale];
  const header = [m['reports.account'], m['reports.date'], m['reports.document'], m['reports.lineDescription'], m['reports.debit'], m['reports.credit'], m['reports.balance']];
  const lines: Field[][] = [header];
  for (const account of accounts) {
    const label = account.name ? `${account.account} ${account.name}` : account.account;
    lines.push([label, '', '', m['reports.opening'], '', '', csvAmount(account.opening, locale)]);
    for (const line of account.lines) {
      const credit = line.amount.startsWith('-');
      const unsigned = credit ? line.amount.slice(1) : line.amount;
      lines.push([
        label,
        line.postingDate,
        line.documentNo ?? '',
        line.description ?? '',
        credit ? '' : csvAmount(unsigned, locale),
        credit ? csvAmount(unsigned, locale) : '',
        csvAmount(line.balance, locale),
      ]);
    }
    lines.push([label, '', '', m['reports.closing'], csvAmount(account.debit, locale), csvAmount(account.credit, locale), csvAmount(account.closing, locale)]);
  }
  return file(lines, locale);
}

/** The file of an aged report: one line per party, then the total. */
export function agedCsv(report: AgedReport, locale: Locale): string {
  const m = MESSAGES[locale];
  const header = [report.kind === 'payables' ? m['reports.vendor'] : m['reports.customer'], ...agedColumnCaptions(report.buckets, locale), m['reports.total']];
  const lines = report.parties.map((p): Field[] => [p.name, ...p.amounts.map((a) => csvAmount(a, locale)), csvAmount(p.total, locale)]);
  lines.push([m['reports.total'], ...report.totals.map((a) => csvAmount(a, locale)), csvAmount(report.total, locale)]);
  return file([header, ...lines], locale);
}

/**
 * The file of the VAT reconciliation (spec standard-reports SR117, SRG10): one line per period and check, then the totals,
 * then the tax accounts after a header line of their own. Every line has as many fields as the first header; the missing
 * ones are empty. A period is one field, its dates yyyy-MM-dd in both languages.
 */
export function vatReconciliationCsv(report: VatReconciliationReport, locale: Locale): string {
  const m = MESSAGES[locale];
  const captions = (keys: readonly MessageKey[]): Field[] => keys.map((key) => m[key]);
  const amounts = (...values: (string | null)[]): Field[] => values.map((value) => csvAmount(value, locale));
  const lines: Field[][] = [captions(PERIOD_COLUMNS)];
  for (const period of report.periods) {
    const status = m[statusKey(period)];
    const standing: Field[] = [`${period.start} – ${period.end}`, amendmentDue(report, period) ? `${status} (${m['vat.status.amendmentDue']})` : status];
    if (period.checks.length === 0) lines.push(standing);
    for (const c of period.checks) {
      const figures = amounts(c.declared, c.filed, c.booked, c.ledger, c.boxDifference, c.ledgerDifference, c.allowance);
      lines.push([...standing, labelIn(c.labels, locale, c.code), ...figures, m[markKey(c)]]);
    }
  }
  for (const total of report.totals) {
    lines.push([m['reports.total'], '', checkName(report, total.code, locale), ...amounts(total.declared, total.filed, total.booked, total.ledger)]);
  }
  if (report.accounts.length > 0) lines.push(captions(ACCOUNT_COLUMNS));
  for (const a of report.accounts) {
    const figures = amounts(a.opening, a.movement, a.settlements, a.closing, a.ledger, a.taxDateDifference);
    lines.push([checkName(report, a.code, locale), a.accounts.join(', '), ...figures]);
  }
  return file(
    lines.map((line) => [...line, ...Array.from({ length: PERIOD_COLUMNS.length - line.length }, () => '')]),
    locale,
  );
}

/** The download's file name: `TB-2026-03-01-2026-03-31.csv`, `gl-detail-….csv`, `aged-receivables-2026-11-30.csv`, `vat-reconciliation-KMD-….csv`. */
export function csvFileName(report: { code: string; from?: string | null; to: string }): string {
  return report.from ? `${report.code}-${report.from}-${report.to}.csv` : `${report.code}-${report.to}.csv`;
}

/** Saves `csv` as `name` (type text/csv, UTF-8) through a temporary link; the URL is revoked once the download began. */
export function downloadCsv(csv: string, name: string): void {
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.style.display = 'none';
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}
