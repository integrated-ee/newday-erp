import type { Locale } from '../contracts/types';
import { formatDate } from '../format/date';
import { formatAmount } from '../records/ExplainableAmount';
import type { LabelsByLanguage } from '../api/vatReturns';

/*
 * How the VAT returns pages show the server's values (spec vat-returns-web §6): labels in the UI language, periods,
 * box codes as on the form and amounts formatted, never computed (ADR 0004 §4).
 */

/** The label in `locale`, else English, else `fallback`. */
export function labelIn(labels: LabelsByLanguage, locale: Locale, fallback: string): string {
  return labels[locale] ?? labels.en ?? fallback;
}

/** A period as `2026-11-01 – 2026-11-30` (et `01.11.2026 – 30.11.2026`). */
export function periodText(start: string, end: string, locale: Locale): string {
  return `${formatDate(start, locale)} – ${formatDate(end, locale)}`;
}

const SUPERSCRIPTS: Readonly<Record<string, string>> = { '0': '⁰', '1': '¹', '2': '²', '3': '³', '4': '⁴', '5': '⁵', '6': '⁶', '7': '⁷', '8': '⁸', '9': '⁹' };

/** A box code as on the form: `1^1` shows as `1¹`. */
export function boxCode(code: string): string {
  return code.replace(/\^(\d+)/g, (_whole, digits: string) => [...digits].map((d) => SUPERSCRIPTS[d] ?? d).join(''));
}

/** An amount as the server sent it, formatted with two decimals at least. */
export function money(amount: string, locale: Locale): string {
  return formatAmount(amount, locale, 2);
}

/** A change with its sign: `+500.00`, `-120.00`. */
export function signedMoney(amount: string, locale: Locale): string {
  const text = money(amount, locale);
  return amount.startsWith('-') || /^0(\.0*)?$/.test(amount) ? text : `+${text}`;
}
