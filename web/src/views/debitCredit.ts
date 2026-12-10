import type { FieldMeta } from '../contracts/types';
import { addDecimals, isCanonicalDecimal, multiplyDecimals } from '../format/decimal';
import { CREDIT_KEY, DEBIT_KEY, type FormValues } from './formValues';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/general-journal-ui.md §3 (#363): a signed line amount (debit positive, credit negative) entered in two
// cells, Debit and Credit, as in Business Central's general journal. The command keeps one signed amount (month-end
// decision 2); the view says so with the field hint `debitCredit` on the line field. Exact decimals throughout (BigInt
// inside the decimal helpers), never binary floating point.

const text = (value: unknown): string => (typeof value === 'string' ? value : typeof value === 'number' ? String(value) : '');
const negate = (value: string): string => multiplyDecimals(value, '-1');

/** The child field of `lines` the view enters as Debit and Credit, or undefined. */
export function debitCreditChild(lines: FieldMeta, view: ViewDefinition | undefined): FieldMeta | undefined {
  const hints = view?.fieldHints;
  if (!hints || lines.type !== 'lines') return undefined;
  return (lines.fields ?? []).find(
    (child) => (child.type === 'decimal' || child.type === 'money') && hints[`${lines.name}[].${child.name}`]?.debitCredit === true,
  );
}

/**
 * What a row's Debit and Credit cells hold: what was typed in them, or, for a row that came with a signed amount (a
 * prefill), the amount in Debit when positive and its negation in Credit when negative (GJU37).
 */
export function debitCreditOf(row: FormValues, amount: string): { debit: string; credit: string } {
  if (DEBIT_KEY in row || CREDIT_KEY in row) return { debit: text(row[DEBIT_KEY]), credit: text(row[CREDIT_KEY]) };
  const value = text(row[amount]);
  if (!isCanonicalDecimal(value)) return { debit: value, credit: '' };
  return value.startsWith('-') ? { debit: '', credit: negate(value) } : { debit: value, credit: '' };
}

/**
 * The row with its Debit and Credit cells set and its signed amount = debit − credit: the debit as it is, the credit
 * negated. A row with both has no amount (it is invalid, and nothing is simulated or sent for it, GJU36); a row with
 * neither has none either (blank, or "Required." as the amount was, F30).
 */
export function withDebitCredit(row: FormValues, amount: string, debit: string, credit: string): FormValues {
  // Text that is not a decimal (the number widgets never give one) is no amount on either side.
  const signed = debit !== '' && credit !== '' ? '' : isCanonicalDecimal(debit) ? debit : isCanonicalDecimal(credit) ? negate(credit) : '';
  return { ...row, [DEBIT_KEY]: debit, [CREDIT_KEY]: credit, [amount]: signed };
}

/** True when a row has a value in both cells. */
export function hasBoth(row: FormValues, amount: string): boolean {
  const { debit, credit } = debitCreditOf(row, amount);
  return debit !== '' && credit !== '';
}

/** The totals under the grid: total debit, total credit and their difference, exact (GJU34, GJU35). */
export function debitCreditTotals(rows: readonly FormValues[], amount: string): { debit: string; credit: string; difference: string } {
  let debit = '0';
  let credit = '0';
  for (const row of rows) {
    const cells = debitCreditOf(row, amount);
    if (isCanonicalDecimal(cells.debit)) debit = addDecimals(debit, cells.debit);
    if (isCanonicalDecimal(cells.credit)) credit = addDecimals(credit, cells.credit);
  }
  return { debit, credit, difference: addDecimals(debit, negate(credit)) };
}

/**
 * Why the form may not post (GJU34, GJU36): a row with both a debit and a credit, or a difference that is not zero. Null
 * when nothing stops it. The server still checks the balance (month-end G5); this is a guard on top of it.
 */
export function debitCreditBlock(rows: readonly FormValues[], amount: string): 'both' | 'unbalanced' | null {
  if (rows.some((row) => hasBoth(row, amount))) return 'both';
  return /^-?0(\.0+)?$/.test(debitCreditTotals(rows, amount).difference) ? null : 'unbalanced';
}
