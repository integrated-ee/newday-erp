import type { Locale } from '../contracts/types.ts';

// Money is never a binary float (CLAUDE.md). The web app carries decimals as canonical strings:
// optional "-", digits, optional "." and digits, no leading zeros except "0", no "+", no exponent,
// e.g. "1234.50", "-0.04", "0". These helpers parse, format and add them exactly (BigInt inside).

const NBSP = ' ';

/** A decimal as an integer number of units at `scale` decimals. */
interface Scaled {
  units: bigint;
  scale: number;
}

function toScaled(value: string): Scaled {
  if (!/^-?\d+(\.\d+)?$/.test(value)) throw new Error(`Not a decimal: "${value}"`);
  const negative = value.startsWith('-');
  const [whole = '0', fraction = ''] = (negative ? value.slice(1) : value).split('.');
  const units = BigInt(whole + fraction);
  return { units: negative ? -units : units, scale: fraction.length };
}

function rescale(value: Scaled, scale: number): bigint {
  return value.units * 10n ** BigInt(scale - value.scale);
}

function fromScaled(units: bigint, scale: number): string {
  const negative = units < 0n;
  const digits = (negative ? -units : units).toString().padStart(scale + 1, '0');
  const whole = scale === 0 ? digits : digits.slice(0, -scale);
  const fraction = scale === 0 ? '' : digits.slice(-scale);
  const text = fraction ? `${whole}.${fraction}` : whole;
  return negative && units !== 0n ? `-${text}` : text;
}

/** Strips leading zeros of the whole part ("007" → "7", "-00.5" → "-0.5"); "-0" becomes "0". */
function canonical(sign: string, whole: string, fraction: string | undefined): string {
  const trimmed = whole.replace(/^0+(?=\d)/, '');
  const text = fraction !== undefined ? `${trimmed}.${fraction}` : trimmed;
  const isZero = /^0+$/.test(trimmed) && (fraction === undefined || /^0*$/.test(fraction));
  return sign === '-' && !isZero ? `-${text}` : text;
}

/** The sign and the digits-and-separators body of typed text, without group spaces; null when not number-shaped. */
function numberBody(text: string): { sign: string; body: string } | null {
  let sign = '';
  let body = text.trim();
  if (body.startsWith('-') || body.startsWith('−')) {
    sign = '-';
    body = body.slice(1).trimStart();
  }
  // Group separators that are never decimal separators.
  body = body.replace(/[\s  ']/g, '');
  if (!/^[\d.,]+$/.test(body) || !/\d/.test(body)) return null;
  return { sign, body };
}

/** Digits grouped with `separator` in groups of three after a first group of one to three: "1,234,567" → "1234567". */
function ungroup(text: string, separator: string): string | null {
  const groups = text.split(separator);
  if (!/^\d{1,3}$/.test(groups[0]!) || groups.slice(1).some((g) => !/^\d{3}$/.test(g))) return null;
  return groups.join('');
}

/**
 * The two readings of an ambiguous number, or null when `text` is not ambiguous in `locale`
 * (spec slice-1-hardening H4 and its decision 3). In `en` a comma groups thousands, so a single comma
 * followed by exactly three digits after a non-zero part of one to three digits ("1,500") is either
 * 1.5 or 1500. In `et` a comma is always the decimal separator; mirrored, a single dot followed by
 * exactly three digits after a non-zero part of one to three digits ("1.500") is ambiguous there.
 * "0,125" and "0.125" are never ambiguous. `small` is the decimal reading, `large` the grouped one,
 * both canonical ("1.5" with trailing zeros dropped, "1500").
 */
export function ambiguousDecimal(text: string, locale: Locale): { small: string; large: string } | null {
  const parsed = numberBody(text);
  if (!parsed) return null;
  const match = (locale === 'en' ? /^(\d{1,3}),(\d{3})$/ : /^(\d{1,3})\.(\d{3})$/).exec(parsed.body);
  if (!match || /^0+$/.test(match[1]!)) return null;
  return {
    small: trimDecimal(canonical(parsed.sign, match[1]!, match[2]!)),
    large: canonical(parsed.sign, match[1]! + match[2]!, undefined),
  };
}

/**
 * Parses what a person typed into a canonical decimal string, or null when it is not a number
 * (spec slice-1-hardening §1). Both languages accept both separators: a single "," or "." followed
 * by digits is the decimal separator; with both, the last one is and the other groups thousands; a
 * separator repeated with groups of three groups ("1,234,567"). Spaces, no-break spaces and
 * apostrophes group too. A leading "-" and surrounding whitespace are allowed. An ambiguous number
 * ("1,500" in en, "1.500" in et; see `ambiguousDecimal`) returns null, never a guess, so no caller can
 * misread it; the number field names both readings. Keeps the decimals as typed
 * ("1,50" → "1.50"); empty or whitespace input returns "".
 */
export function parseDecimalInput(text: string, locale: Locale): string | null {
  if (text.trim() === '') return '';
  const parsed = numberBody(text);
  if (!parsed) return null;
  const { sign, body } = parsed;
  const commas = body.split(',').length - 1;
  const dots = body.split('.').length - 1;

  if (commas > 0 && dots > 0) {
    // Both: the last one is the decimal separator, once; the other groups the whole part.
    const decimal = body.lastIndexOf(',') > body.lastIndexOf('.') ? ',' : '.';
    const groupSeparator = decimal === ',' ? '.' : ',';
    if ((decimal === ',' ? commas : dots) !== 1) return null;
    const [grouped = '', fraction = ''] = body.split(decimal);
    const whole = ungroup(grouped, groupSeparator);
    if (whole === null || !/^\d+$/.test(fraction)) return null;
    return canonical(sign, whole, fraction);
  }

  const separator = commas > 0 ? ',' : dots > 0 ? '.' : null;
  const count = commas + dots;
  if (separator === null) return canonical(sign, body, undefined);
  if (count > 1) {
    // Repeated: grouping only.
    const whole = ungroup(body, separator);
    return whole === null ? null : canonical(sign, whole, undefined);
  }
  if (ambiguousDecimal(text, locale)) return null; // "1,500" in en, "1.500" in et: never a guess
  const [whole = '', fraction = ''] = body.split(separator);
  if (fraction === '') return null; // "5." is not accepted: ambiguous to read back
  return canonical(sign, whole === '' ? '0' : whole, fraction);
}

/** Groups the whole part with `separator` every three digits. */
function group(whole: string, separator: string): string {
  return whole.replace(/\B(?=(\d{3})+(?!\d))/g, separator);
}

/**
 * Formats a canonical decimal for display: `et` groups with a no-break space (U+00A0) and uses ","
 * as decimal separator; `en` groups with "," and uses ".". With `scale`, pads or rounds (half away
 * from zero) to that many decimals. "" formats as "".
 */
export function formatDecimal(value: string, locale: Locale, scale?: number): string {
  if (value === '') return '';
  const text = scale === undefined ? value : roundDecimal(value, scale);
  const negative = text.startsWith('-');
  const [whole = '0', fraction] = (negative ? text.slice(1) : text).split('.');
  const groupSep = locale === 'et' ? NBSP : ',';
  const decimalSep = locale === 'et' ? ',' : '.';
  const out = group(whole, groupSep) + (fraction !== undefined ? decimalSep + fraction : '');
  return negative ? `-${out}` : out;
}

/** Exact sum of canonical decimals; the result has the largest scale of the inputs. */
export function addDecimals(...values: string[]): string {
  const parsed = values.map(toScaled);
  const scale = Math.max(0, ...parsed.map((p) => p.scale));
  const total = parsed.reduce((sum, p) => sum + rescale(p, scale), 0n);
  return fromScaled(total, scale);
}

/** -1, 0 or 1. */
export function compareDecimals(a: string, b: string): number {
  const x = toScaled(a);
  const y = toScaled(b);
  const scale = Math.max(x.scale, y.scale);
  const d = rescale(x, scale) - rescale(y, scale);
  return d < 0n ? -1 : d > 0n ? 1 : 0;
}

/** Rounds half away from zero to `scale` decimals, padding with zeros. */
export function roundDecimal(value: string, scale: number): string {
  const parsed = toScaled(value);
  if (parsed.scale <= scale) return fromScaled(rescale(parsed, scale), scale);
  const divisor = 10n ** BigInt(parsed.scale - scale);
  const magnitude = parsed.units < 0n ? -parsed.units : parsed.units;
  let quotient = magnitude / divisor;
  if ((magnitude % divisor) * 2n >= divisor) quotient += 1n;
  return fromScaled(parsed.units < 0n ? -quotient : quotient, scale);
}

/** Multiplies two canonical decimals exactly; the result's scale is the sum of the scales. */
export function multiplyDecimals(a: string, b: string): string {
  const x = toScaled(a);
  const y = toScaled(b);
  return fromScaled(x.units * y.units, x.scale + y.scale);
}

/** True for a canonical decimal string. */
export function isCanonicalDecimal(value: string): boolean {
  return /^-?(0|[1-9]\d*)(\.\d+)?$/.test(value) && value !== '-0' && !/^-0(\.0+)?$/.test(value);
}

/**
 * Drops trailing zeros of the fraction, and the separator when nothing is left: "3.000" → "3",
 * "2.50" → "2.5", "-0.00" → "0". Exact: the value is unchanged. For quantities, which show the
 * decimals they have, not a fixed number of them.
 */
export function trimDecimal(value: string): string {
  if (!value.includes('.')) return value;
  const [whole = '0', fraction = ''] = value.split('.');
  const kept = fraction.replace(/0+$/, '');
  const text = kept === '' ? whole : `${whole}.${kept}`;
  return text === '-0' ? '0' : text;
}
