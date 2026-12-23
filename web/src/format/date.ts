import type { Locale } from '../contracts/types';

// Dates are calendar dates (DateOnly on the server), carried as ISO strings "YYYY-MM-DD".

const pad = (n: number, width = 2) => String(n).padStart(width, '0');

function isValid(year: number, month: number, day: number): boolean {
  if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1) return false;
  const days = new Date(Date.UTC(2000, month, 0)).getUTCDate(); // days in month, leap year base
  if (day > days) return false;
  if (month === 2 && day === 29) return (year % 4 === 0 && year % 100 !== 0) || year % 400 === 0;
  return true;
}

function iso(year: number, month: number, day: number): string | null {
  return isValid(year, month, day) ? `${pad(year, 4)}-${pad(month)}-${pad(day)}` : null;
}

function daysInMonth(year: number, month: number): number {
  return new Date(Date.UTC(2000, month, 0)).getUTCDate() - (month === 2 && !isValid(year, 2, 29) ? 1 : 0);
}

/** `today` shifted by whole days, weeks or months; a day past the target month's end becomes its last day. */
function shift(today: string, amount: number, unit: '' | 'w' | 'm'): string | null {
  const [y = 0, m = 0, d = 0] = today.split('-').map(Number);
  if (!Number.isSafeInteger(amount) || !isValid(y, m, d)) return null;
  if (unit === 'm') {
    const months = y * 12 + (m - 1) + amount;
    const year = Math.floor(months / 12);
    const month = (months % 12) + 1;
    return iso(year, month, Math.min(d, daysInMonth(year, month)));
  }
  const date = new Date(Date.UTC(y, m - 1, d + (unit === 'w' ? amount * 7 : amount)));
  if (Number.isNaN(date.getTime())) return null;
  return iso(date.getUTCFullYear(), date.getUTCMonth() + 1, date.getUTCDate());
}

const fullYear = (digits: string) => (digits.length === 2 ? 2000 + Number(digits) : Number(digits));

/**
 * Parses a typed date into ISO "YYYY-MM-DD", or null when it is not a valid calendar date.
 * Accepts, in both locales: ISO "2026-11-05"; day first "5.11.2026", "05.11.26" (20yy), "5/11/2026",
 * "5-11-2026"; "5.11" or "5.11." (year of `today`); and "5" (day in the month of `today`).
 * Shortcuts (#222), case-insensitive: `t` today; `+3` / `-1` days; `+1w` / `-1w` weeks; `+1m` / `-1m`
 * months (31 Jan + 1m is 28 Feb); digits only: `15` (day), `1511` (day and month), `151126` and
 * `15112026` (day, month, year; eight digits only for years 1900-2099).
 * `today` is an ISO date supplied by the caller, so the function is pure. Empty input returns "".
 */
export function parseDateInput(text: string, today: string): string | null {
  const input = text.trim().toLowerCase();
  if (input === '') return '';
  const [ty = 0, tm = 0] = today.split('-').map(Number);

  if (input === 't') return isValid(ty, tm, Number(today.split('-')[2])) ? today : null;

  let m = /^([+-])(\d{1,6})([wm]?)$/.exec(input);
  if (m) return shift(today, (m[1] === '-' ? -1 : 1) * Number(m[2]), m[3] as '' | 'w' | 'm');

  m = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(input);
  if (m) return iso(Number(m[1]), Number(m[2]), Number(m[3]));

  m = /^(\d{1,2})[./-](\d{1,2})[./-](\d{2}|\d{4})$/.exec(input);
  if (m) return iso(fullYear(m[3]!), Number(m[2]), Number(m[1]));

  m = /^(\d{1,2})[./-](\d{1,2})[./-]?$/.exec(input);
  if (m) return iso(ty, Number(m[2]), Number(m[1]));

  m = /^(\d{1,2})$/.exec(input);
  if (m) return iso(ty, tm, Number(m[1]));

  // Digits only: ddmm, ddmmyy, ddmmyyyy. Eight digits are day first only for years 1900-2099, so a
  // year-first "20121105" is an error, not 20 Dec 1105.
  m = /^(\d{2})(\d{2})(\d{2}|\d{4})?$/.exec(input);
  if (m) {
    const year = m[3] ? fullYear(m[3]) : ty;
    if (m[3]?.length === 4 && (year < 1900 || year > 2099)) return null;
    return iso(year, Number(m[2]), Number(m[1]));
  }

  return null;
}

/** Display format: `et` "05.11.2026", `en` "2026-11-05". "" formats as "". */
export function formatDate(isoDate: string, locale: Locale): string {
  if (isoDate === '') return '';
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(isoDate);
  if (!m) return isoDate;
  return locale === 'et' ? `${m[3]}.${m[2]}.${m[1]}` : isoDate;
}

/** Today's date in the browser's time zone, as ISO. Not pure: only UI code calls it. */
export function todayIso(now: Date = new Date()): string {
  const y = now.getFullYear();
  const m = String(now.getMonth() + 1).padStart(2, '0');
  const d = String(now.getDate()).padStart(2, '0');
  return `${y}-${m}-${d}`;
}

/**
 * Today's date in `timeZone` (an IANA zone, the company's), as ISO "YYYY-MM-DD" (#222): at 23:30 UTC on
 * 9 Nov it is already 10 Nov in Europe/Tallinn. Date shortcuts (`t`, `+3`) resolve against this, never
 * against the browser's zone.
 */
export function todayInTimeZone(timeZone: string, now: Date = new Date()): string {
  let parts: Intl.DateTimeFormatPart[];
  try {
    parts = new Intl.DateTimeFormat('en-GB', { year: 'numeric', month: '2-digit', day: '2-digit', timeZone }).formatToParts(now);
  } catch {
    // An unknown zone must not break the form: fall back to the browser's today.
    return todayIso(now);
  }
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? '';
  return `${part('year').padStart(4, '0')}-${part('month')}-${part('day')}`;
}

/**
 * The company's today (spec company-time-zone W1–W6): the date in its IANA zone; a company without one uses the
 * browser's zone (forms with a date field then say so, W4).
 */
export function companyToday(timeZone?: string | null, now: Date = new Date()): string {
  return timeZone ? todayInTimeZone(timeZone, now) : todayIso(now);
}

/**
 * True when the browser's Intl knows `timeZone`. A company zone it does not know falls back to the browser's date, and
 * forms then show the fallback note as for a company without a zone (spec company-time-zone W7).
 */
export function isKnownTimeZone(timeZone: string | null | undefined): timeZone is string {
  if (!timeZone) return false;
  try {
    new Intl.DateTimeFormat('en-GB', { timeZone });
    return true;
  } catch {
    return false;
  }
}

/** The browser's IANA time zone, e.g. `Europe/Tallinn`, as the fallback note names it (W4). */
export function browserTimeZone(): string {
  return Intl.DateTimeFormat().resolvedOptions().timeZone;
}

/**
 * A UTC timestamp (ISO 8601) as date and time in `timeZone` (default: the browser's), 24-hour clock,
 * minutes: `et` "05.11.2026 10:12", `en` "2026-11-05 10:12" (dates as `formatDate`). Text that is not
 * a timestamp is returned unchanged.
 */
export function formatDateTime(timestamp: string, locale: Locale, timeZone?: string): string {
  if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(timestamp)) return timestamp;
  const date = new Date(timestamp);
  if (Number.isNaN(date.getTime())) return timestamp;
  const parts = new Intl.DateTimeFormat('en-GB', {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
    ...(timeZone ? { timeZone } : {}),
  }).formatToParts(date);
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? '';
  const iso = `${part('year')}-${part('month')}-${part('day')}`;
  return `${formatDate(iso, locale)} ${part('hour')}:${part('minute')}`;
}

/** The time of day of a UTC timestamp in `timeZone` (default: the browser's), 24-hour clock, minutes: "10:12". */
export const formatTime = (timestamp: string, timeZone?: string): string => formatDateTime(timestamp, 'en', timeZone).slice(-5);
