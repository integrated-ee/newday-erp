import { createContext } from 'react';
import type { ContractCatalog, ErrorTexts, EventMeta, ExplainFact, Locale, LocalizedText, MessageCatalog, RuleProviderMeta, StoredError, TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { formatDecimal } from '../format/decimal';
import { MESSAGES, type MessageKey } from './messages';

/**
 * Server texts in the UI language (docs/specs/explain-palette-et.md decisions 6 and 7). The catalogue comes with
 * the UI metadata (`messages` of GET /contracts); the session provides it, ErrorDisplay and the explain panel read it.
 */
export const ServerTextContext = createContext<MessageCatalog | null>(null);

/** The event contracts with their labels, so a command's result names its events in the UI language (E21). */
export const EventLabelsContext = createContext<readonly EventMeta[]>([]);

/** The decision rules' named providers, so a line marker names its rule by title (spec price-rules PR55, PR56). */
export const RuleProvidersContext = createContext<readonly RuleProviderMeta[]>([]);

/** How to name commands and scopes inside a message: `{command:command}` and `{scope:scope}` placeholders. */
export interface ServerTextNames {
  /** The localized label of a contract name. */
  commandLabel?: (command: string) => string;
}

/** A refusal as a person reads it in `locale`. */
export interface LocalizedError {
  message: string;
  /** The next step's text, or null when the error suggests nothing. */
  nextStep: string | null;
}

const PLACEHOLDER = /\{([A-Za-z][A-Za-z0-9]*)(?::([a-z]+))?\}/g;
/** An optional part of a text: shown only when the error has every argument it names (`Account[ {account}] …`). */
const OPTIONAL = /\[([^[\]]*)\]/g;

/** The text in `locale`, else in English; undefined when neither exists. */
function pick(texts: Partial<LocalizedText> | undefined, locale: Locale): string | undefined {
  const local = texts?.[locale];
  if (local && local.trim() !== '') return local;
  const english = texts?.en;
  return english && english.trim() !== '' ? english : undefined;
}

/**
 * What a command is called on screen: its label, also of a command that no form offers but a history or an approval names
 * (`messages.commands`, explain-palette-et E38); the contract name when the server sends none.
 */
export function commandLabelIn(catalog: ContractCatalog, name: string, locale: Locale): string {
  return pick(catalog.commands.find((c) => c.name === name)?.label ?? catalog.messages?.commands?.[name], locale) ?? name;
}

const isCanonicalNumber = (value: string) => /^-?\d+(\.\d+)?$/.test(value);

/** One argument formatted like the rest of the screen, by the placeholder's kind. */
function formatArg(value: string, kind: string | undefined, locale: Locale, catalog: MessageCatalog, names: ServerTextNames | undefined): string {
  switch (kind) {
    case 'date':
      return formatDate(value, locale);
    case 'number':
    case 'amount':
      return isCanonicalNumber(value) ? formatDecimal(value, locale) : value;
    case 'command':
      return names?.commandLabel?.(value) ?? value;
    case 'scope':
      return pick(catalog.scopes?.[value], locale) ?? value;
    default:
      return value;
  }
}

const hasArg = (args: Record<string, string> | null | undefined, name: string) => args?.[name] !== undefined && args?.[name] !== null;

/**
 * The template filled from `args`; null when it names an argument `args` lacks outside an optional part. An optional
 * part `[…]` is kept, without its brackets, when `args` has every argument it names, and left out otherwise. Square
 * brackets around text that names no argument are not an optional part (the generator refuses such a part) and are
 * shown as written. An argument named without a kind is shown by its words in `words` when its value has any.
 */
function fill(
  template: string,
  args: Record<string, string> | null | undefined,
  locale: Locale,
  catalog: MessageCatalog,
  names: ServerTextNames | undefined,
  words?: ErrorTexts['args'],
): string | null {
  const resolved = template.replace(OPTIONAL, (whole: string, part: string) => {
    const named = [...part.matchAll(PLACEHOLDER)];
    if (named.length === 0) return whole;
    return named.every((m) => hasArg(args, m[1] ?? '')) ? part : '';
  });
  let missing = false;
  const text = resolved.replace(PLACEHOLDER, (_whole, name: string, kind: string | undefined) => {
    const value = args?.[name];
    if (value === undefined || value === null) {
      missing = true;
      return '';
    }
    if (kind === undefined) return pick(words?.[name]?.[value], locale) ?? value;
    return formatArg(value, kind, locale, catalog, names);
  });
  return missing ? null : text;
}

/**
 * The error's message and next step in `locale` (spec decision 7, as amended after the review of #272).
 *
 * Message: the catalogue entry of its code in `locale`, else in English, with placeholders filled from `error.args`
 * and formatted for `locale`, in every language; the server's message (English, for logs and agents) only when there
 * is no entry or an argument the text names is missing. The frequent refusals carry their values as arguments, so
 * the catalogue text stays specific.
 *
 * Next step: the entry's `nextStep` in `locale` the same way, in every language. Without one, English shows the
 * suggestion's reason; any other language never shows English: it names the suggested command in a neutral sentence
 * of the UI language. Never returns a raw placeholder.
 */
/** Errors the web app itself stands in for a server answer (no catalogue entry), by code: their text in the UI language. */
const WEB_ERRORS: Readonly<Record<string, MessageKey>> = { 'client.not-committed': 'error.notCommitted' };

export function localizeError(error: TypedError, catalog: MessageCatalog | null | undefined, locale: Locale, names?: ServerTextNames): LocalizedError {
  const entry = catalog?.errors?.[error.code];
  const template = pick(entry?.message, locale);
  const own = WEB_ERRORS[error.code];
  const message = (catalog && template !== undefined ? fill(template, error.args, locale, catalog, names, entry?.args) : null) ?? (own ? MESSAGES[locale][own] : error.message);
  if (!error.suggestion) return { message, nextStep: null };

  if (locale === 'en') {
    const nextTemplate = pick(entry?.nextStep, 'en');
    const filled = catalog && nextTemplate !== undefined ? fill(nextTemplate, error.args, locale, catalog, names, entry?.args) : null;
    return { message, nextStep: filled ?? error.suggestion.reason };
  }

  const localTemplate = entry?.nextStep?.[locale];
  const filled = catalog && localTemplate && localTemplate.trim() !== '' ? fill(localTemplate, error.args, locale, catalog, names, entry?.args) : null;
  const command = names?.commandLabel?.(error.suggestion.command) ?? error.suggestion.command;
  return { message, nextStep: filled ?? MESSAGES[locale]['error.suggestedCommand'].replace('{command}', command) };
}

/**
 * A stored error (a refusal a record keeps, #748; spec contracts C54, C68) as a person reads it in `locale`. It has no
 * message and no reason (spec currencies §8.1 decision 1): its text is the catalogue entry of its code, filled from its
 * args by the same filler as `localizeError`, else its code. Next step: the entry's `nextStep` in `locale` (in English,
 * the English one), filled the same way; without one, a suggested command is named in a neutral sentence of the UI
 * language; null when the error suggests nothing. Never returns a raw placeholder.
 */
export function localizeStoredError(error: StoredError, catalog: MessageCatalog | null | undefined, locale: Locale, names?: ServerTextNames): LocalizedError {
  const entry = catalog?.errors?.[error.code];
  const template = pick(entry?.message, locale);
  const message = (catalog && template !== undefined ? fill(template, error.args, locale, catalog, names, entry?.args) : null) ?? error.code;
  const nextTemplate = locale === 'en' ? pick(entry?.nextStep, 'en') : entry?.nextStep?.[locale];
  const filled = catalog && nextTemplate && nextTemplate.trim() !== '' ? fill(nextTemplate, error.args, locale, catalog, names, entry?.args) : null;
  if (filled !== null) return { message, nextStep: filled };
  const command = error.suggestedCommand;
  if (!command) return { message, nextStep: null };
  return { message, nextStep: MESSAGES[locale]['error.suggestedCommand'].replace('{command}', names?.commandLabel?.(command) ?? command) };
}

/**
 * A warning as a person reads it in `locale` (spec command-warnings decision 13): its text as `localizeError` gives it
 * (the catalogue's by code, else the `message` as sent, in every language), and the next step whenever the catalogue
 * has a `[NextStep]` text for the code, with or without a suggestion; a code without one has no next step. A next step
 * is never shown in another language than the UI's.
 */
export function localizeWarning(warning: TypedError, catalog: MessageCatalog | null | undefined, locale: Locale, names?: ServerTextNames): LocalizedError {
  const { message } = localizeError({ ...warning, suggestion: null }, catalog, locale, names);
  const entry = catalog?.errors?.[warning.code];
  const template = entry?.nextStep?.[locale];
  const nextStep = catalog && template && template.trim() !== '' ? fill(template, warning.args, locale, catalog, names, entry?.args) : null;
  return { message, nextStep };
}

/** A fact's label in `locale`: the catalogue's, else English, else the fact's own label. */
export function factLabel(fact: ExplainFact, catalog: MessageCatalog | null | undefined, locale: Locale): string {
  return pick(catalog?.facts?.[fact.code]?.label, locale) ?? fact.label;
}

/** A fact's value in `locale`, formatted by the catalogue's kind (date, number, amount, enum label); else as given. */
export function factValue(fact: ExplainFact, catalog: MessageCatalog | null | undefined, locale: Locale): string {
  switch (catalog?.facts?.[fact.code]?.kind) {
    case 'date':
      return formatDate(fact.value, locale);
    case 'number':
    case 'amount':
      return isCanonicalNumber(fact.value) ? formatDecimal(fact.value, locale) : fact.value;
    case 'enum':
      return pick(catalog.values?.[fact.code]?.[fact.value], locale) ?? fact.value;
    default:
      return fact.value;
  }
}
