import type { Locale, LocalizedText } from '../contracts/types';

export type PaletteItemKind = 'command' | 'view' | 'navigation' | 'company' | 'setting';

/** Something the command palette can find and run. Structured search, no AI (design doc, "Palette"). */
export interface PaletteItem {
  id: string;
  kind: PaletteItemKind;
  label: LocalizedText;
  /** Extra words per language, e.g. { en: ['new customer'], et: ['uus klient'] }. */
  keywords?: { et?: string[]; en?: string[] };
  /** Shown dimmed after the label, e.g. the contract name `customer.create`. */
  detail?: string;
}

/** Lowercases and strips diacritics. */
export function foldText(text: string): string {
  return text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
}

const splitWords = (text: string) => foldText(text).split(/[\s./_-]+/).filter(Boolean);
const tokensOf = (query: string) => splitWords(query);

/** Optimal string alignment distance between a and b is at most 1 (stops early once every cell exceeds 1). */
function withinOneEdit(a: string, b: string): boolean {
  if (Math.abs(a.length - b.length) > 1) return false;
  let prev2: number[] = [];
  let prev: number[] = Array.from({ length: b.length + 1 }, (_, j) => j);
  for (let i = 1; i <= a.length; i++) {
    const row: number[] = [i];
    let rowMin = i;
    for (let j = 1; j <= b.length; j++) {
      const cost = a[i - 1] === b[j - 1] ? 0 : 1;
      let v = Math.min((prev[j] ?? Infinity) + 1, (row[j - 1] ?? Infinity) + 1, (prev[j - 1] ?? Infinity) + cost);
      if (i > 1 && j > 1 && a[i - 1] === b[j - 2] && a[i - 2] === b[j - 1]) v = Math.min(v, (prev2[j - 2] ?? Infinity) + 1);
      row.push(v);
      rowMin = Math.min(rowMin, v);
    }
    if (rowMin > 1) return false;
    prev2 = prev;
    prev = row;
  }
  return (prev[b.length] ?? Infinity) <= 1;
}

const MIN_INSIDE = 3;
const MIN_TYPO = 5;

/** How a query word matches a word: 0 prefix, 1 inside the word, 2 one typo against a beginning, undefined no match. */
function matchWord(token: string, word: string): number | undefined {
  if (word.startsWith(token)) return 0;
  if (token.length >= MIN_INSIDE && word.includes(token)) return 1;
  if (token.length >= MIN_TYPO) {
    const n = token.length;
    for (let len = n - 1; len <= Math.min(n + 1, word.length); len++) {
      if (withinOneEdit(token, word.slice(0, len))) return 2;
    }
  }
  return undefined;
}

/** The best (lowest) match of a query word against any of the words, or undefined. */
function bestMatch(token: string, words: readonly string[]): number | undefined {
  let best: number | undefined;
  for (const w of words) {
    const m = matchWord(token, w);
    if (m === 0) return 0;
    if (m !== undefined && (best === undefined || m < best)) best = m;
  }
  return best;
}

/** Every token is a prefix of some word. */
const matchesAll = (tokens: readonly string[], words: readonly string[]) => tokens.every((t) => words.some((w) => w.startsWith(t)));

/**
 * Filters and ranks palette items for a query (spec explain-palette-et, decisions 8 and 8a, E29-E33).
 * - Matching ignores case and diacritics (õ ä ö ü š ž match o a o u s z).
 * - The query and the item's texts are split into words on whitespace and on . - _ /. The item's words are
 *   those of its label and keywords in both languages, its id and its detail. Every query word must match
 *   some word of the item:
 *   - as a prefix ("customer.cr" finds `customer.create`, "post-inv" finds `sales.post-invoice`); else
 *   - inside the word, when the query word has at least 3 letters ("arve" finds Müügiarved); else
 *   - with one typo, when the query word has at least 5 letters: optimal string alignment distance at most 1
 *     (one letter wrong, missing, extra, or two neighbouring letters swapped) against some beginning of the
 *     word, the whole word included ("inovice" and "invoce" find Invoices). Only beginnings one letter
 *     shorter to one letter longer than the query word are compared.
 * - Ranking, ties keeping input order: (1) the current-locale label starts with the whole query; (2) every
 *   query word is a prefix of a word of the current-locale label or keywords; (3) every query word is a
 *   prefix of any of the item's words; (4) every query word matches by prefix or inside a word; (5) some
 *   query word needs a typo.
 * - An empty or whitespace query returns all items in input order.
 */
export function searchPalette(items: readonly PaletteItem[], query: string, locale: Locale): PaletteItem[] {
  const tokens = tokensOf(query);
  if (tokens.length === 0) return [...items];
  const whole = foldText(query.trim()).replace(/\s+/g, ' ');
  const other: Locale = locale === 'et' ? 'en' : 'et';

  const ranked: { item: PaletteItem; rank: number; index: number }[] = [];
  items.forEach((item, index) => {
    const localWords = [...splitWords(item.label[locale]), ...(item.keywords?.[locale] ?? []).flatMap(splitWords)];
    const allWords = [
      ...localWords,
      ...splitWords(item.label[other]),
      ...(item.keywords?.[other] ?? []).flatMap(splitWords),
      ...splitWords(item.id),
      ...(item.detail ? splitWords(item.detail) : []),
    ];
    let worst = 0;
    for (const t of tokens) {
      const m = bestMatch(t, allWords);
      if (m === undefined) return;
      worst = Math.max(worst, m);
    }
    const label = foldText(item.label[locale]).replace(/\s+/g, ' ');
    const rank =
      worst === 2 ? 4 : worst === 1 ? 3 : label.startsWith(whole) ? 0 : matchesAll(tokens, localWords) ? 1 : 2;
    ranked.push({ item, rank, index });
  });
  return ranked.sort((a, b) => a.rank - b.rank || a.index - b.index).map((r) => r.item);
}
