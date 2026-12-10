import type { AgedBucket, ReportResultColumn, ReportResultRow, ReportText } from '../api/reports';
import type { Locale } from '../contracts/types';
import { interpolate } from '../i18n';
import { MESSAGES } from '../i18n/messages';

/*
 * Captions of report results in the UI language (spec docs/specs/reports-and-navigation-ui.md RN4, RN12, RN40): the
 * definition's own translations, never a translation table of the web app; English (the server's label) otherwise.
 */

/** `english` in `locale`: its translation when the result carries one, else the English text. */
export function translated(english: string, translations: readonly ReportText[], locale: Locale): string {
  if (locale === 'en') return english;
  return translations.find((t) => t.language === locale && t.text.trim() !== '')?.text ?? english;
}

/** A report's name in `locale`. */
export const reportName = (report: { name: string; translations: readonly ReportText[] }, locale: Locale) => translated(report.name, report.translations, locale);

/** A column's caption in `locale`. */
export const columnCaption = (column: ReportResultColumn, locale: Locale) => translated(column.label, column.translations, locale);

/** A row's caption: an expanded account row is `{account} {name}` (no translation), any other its definition caption. */
export function rowCaption(row: ReportResultRow, locale: Locale): string {
  if (row.account !== null) return `${row.account} ${row.label}`;
  return translated(row.label, row.translations, locale);
}

/**
 * The caption of an aged bucket from its day bounds (RN40), never the server's English label: no bounds is not due,
 * no upper bound is "Over {days}", else `{from}–{to}`.
 */
export function bucketCaption(bucket: AgedBucket, locale: Locale): string {
  const m = MESSAGES[locale];
  if (bucket.fromDays === null && bucket.toDays === null) return m['reports.notDue'];
  if (bucket.toDays === null) return interpolate(m['reports.over'], { days: (bucket.fromDays ?? 1) - 1 });
  return `${bucket.fromDays ?? 0}–${bucket.toDays}`;
}

export const agedColumnCaptions = (buckets: readonly AgedBucket[], locale: Locale) => buckets.map((b) => bucketCaption(b, locale));
