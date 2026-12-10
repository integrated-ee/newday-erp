/** The product name, last in every browser tab title. */
export const APP_NAME = 'New Day';

/**
 * The browser tab title (spec ui-polish U53): the non-empty parts, trimmed, then the product name, joined by ` · `,
 * e.g. `documentTitle('SI-2', 'Sales invoice')` is `SI-2 · Sales invoice · New Day`; no parts give `New Day`.
 */
export function documentTitle(...parts: (string | null | undefined)[]): string {
  return [...parts.map((p) => (p ?? '').trim()).filter((p) => p.length > 0), APP_NAME].join(' · ');
}
