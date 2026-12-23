import type { CommandMeta, ExplainHint, ExplainTarget, FieldMeta, Locale, LocalizedText, RecordAction, RecordData, RecordMeta } from '../contracts/types';
import { formatDate } from '../format/date';
import { formatDecimal, isCanonicalDecimal, trimDecimal } from '../format/decimal';
import { localize } from '../i18n';

// Pure helpers of the record engine. No business rules: they only read metadata and values.

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);
const isEmpty = (v: unknown) => v === null || v === undefined || v === '';

/** Text of a scalar value; a reference `{ id, label }` gives its label. */
function asText(value: unknown): string {
  if (isEmpty(value)) return '';
  if (isObject(value)) return typeof value.label === 'string' ? value.label : typeof value.id === 'string' ? value.id : '';
  return String(value);
}

/** The record's title: the value of `meta.titleField` as text ("" when missing). */
export function recordTitle(meta: RecordMeta, record: RecordData): string {
  return asText(record.values[meta.titleField]);
}

/**
 * The explain target of an amount with an explain hint, for a record or a grid row:
 * `balance` → `{ kind: 'balance', party: { kind: hint.party, id } }`;
 * `document` → `{ kind: 'document', documentNo: values[hint.numberField] }`, or null when that value is empty.
 */
export function explainTargetFor(hint: ExplainHint, id: string, values: Record<string, unknown>): ExplainTarget | null {
  if (hint.kind === 'balance') return id ? { kind: 'balance', party: { kind: hint.party, id } } : null;
  const documentNo = asText(values[hint.numberField]);
  return documentNo ? { kind: 'document', documentNo } : null;
}

/**
 * The record's actions that apply now: those without `when`, or whose `when.field` value equals `when.equals`,
 * and not those whose `unless.field` has a value, nor those whose `whenPresent.field` is empty. With `permitted`, only actions whose command it allows
 * (docs/specs/explain-palette-et.md E26: an action the user may not run is not offered).
 */
export function actionsFor(meta: RecordMeta, record: RecordData, permitted?: (command: string) => boolean): RecordAction[] {
  return (meta.actions ?? []).filter(
    (action) =>
      (!permitted || permitted(action.command)) &&
      (!action.when || asText(record.values[action.when.field]) === action.when.equals) && (!action.unless || isEmpty(record.values[action.unless.field])) &&
      (!action.whenPresent || !isEmpty(record.values[action.whenPresent.field])),
  );
}

/**
 * Initial form values of an action's command: for each `prefill` entry, `$self` gives
 * `{ id: record.id, label: <number field value, else title> }` (the plain `record.id` for a text field without a
 * reference whose label is the id itself), `$version` gives `record.version` (a number),
 * `$historyVersion` gives `historyVersion` (the History row a restore was chosen on), `$today` gives `today`, `=text` gives
 * the literal text after the equals sign (e.g. `=sales-invoice`), and a field name
 * gives the record's value of that field. A plain value given to a `reference` field of the command
 * becomes `{ id: value, label: value }`; a reference value (`{ id, label }`) is kept. Missing values are left out.
 */
/** The fields a record action fills with the record's version (`$version`): what changes when the record does. */
export function versionFieldsOf(action: RecordAction): string[] {
  return Object.entries(action.prefill)
    .filter(([, source]) => source === '$version')
    .map(([name]) => name);
}

export function prefillFor(
  action: RecordAction,
  command: CommandMeta,
  meta: RecordMeta,
  record: RecordData,
  today: string,
  historyVersion?: number,
): Record<string, unknown> {
  const values: Record<string, unknown> = {};
  for (const [name, source] of Object.entries(action.prefill)) {
    let value: unknown;
    if (source === '$self') {
      // An enum field always takes the record's id as its option value (tax.set-treatment-mapping's treatment, #58).
      // A plain text field takes the record's id as text when the record shows nothing else for it (journal.reverse's
      // journalNo GJ-1, spec general-journal-ui GJU27). Otherwise the reference with its label, so a locked field shows
      // the record's title rather than a raw id (an inbox item's itemId); buildPayload sends its id.
      const target = command.fields.find((f) => f.name === name);
      const label = (meta.numberField ? asText(record.values[meta.numberField]) : '') || recordTitle(meta, record) || record.id;
      value = target?.type === 'enum' || (target?.type === 'text' && !target.reference && label === record.id)
        ? record.id
        : { id: record.id, label };
    } else if (source === '$version') {
      value = record.version;
    } else if (source === '$historyVersion') {
      value = historyVersion;
    } else if (source === '$today') {
      value = today;
    } else if (source.startsWith('=')) {
      value = source.slice(1);
    } else {
      value = record.values[source];
    }
    if (isEmpty(value)) continue;
    const field = command.fields.find((f) => f.name === name);
    if (field?.type === 'lines') {
      // A record's lines (e.g. a quote's) prefill a command's lines with the line fields the command has;
      // what the record adds (amounts, tax) is left out, as the server refuses members it does not know.
      if (!Array.isArray(value)) continue;
      value = value.filter(isObject).map((line) => commandValues(field.fields ?? [], line));
    } else {
      value = asCommandValue(field, value);
    }
    values[name] = value;
  }
  return values;
}

/** A plain value given to a `reference` field becomes `{ id: value, label: value }`; anything else is kept. */
function asCommandValue(field: FieldMeta | undefined, value: unknown): unknown {
  return field?.type === 'reference' && !isObject(value) ? { id: String(value), label: String(value) } : value;
}

/**
 * One line of a record as a line of the command: the members the command's line `fields` declare, plus nested
 * lists the line editor does not show (a line's `dimensions`, which the server's line contract has but the
 * form metadata leaves out), carried as they are. Read-only members (line number, amounts, tax) are left
 * out, and so are empty values, except a required, nullable member, which is kept as null, and a required text
 * member stored empty, which is kept as "".
 */
function commandValues(fields: readonly FieldMeta[], source: Record<string, unknown>): Record<string, unknown> {
  const values: Record<string, unknown> = {};
  for (const field of fields) {
    const value = source[field.name];
    if (!isEmpty(value)) values[field.name] = asCommandValue(field, value);
    // A member the command requires but allows null (a budget line's optional resource, #352) is kept as null: the
    // line goes out as it is, with the member, as a blank cell does.
    else if (field.required && field.nullable) values[field.name] = null;
    // A required text the record holds empty (a budget line's description, #360 item 3) is kept as "": an Edit saved
    // unchanged sends the line as it is stored, rather than without the member the command requires.
    else if (field.required && field.type === 'text' && value === '') values[field.name] = '';
  }
  for (const [name, value] of Object.entries(source)) {
    if (!(name in values) && Array.isArray(value) && value.length > 0 && value.every(isObject)) values[name] = value;
  }
  return values;
}

/** The company part of a server stream key (`{companyId}:`). */
const COMPANY_PREFIX = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}:(?=.)/i;

/**
 * The record a list of streams (`category/key`) leads to: the first stream whose category is some
 * record type's `stream`, as `{ entity, id: key }`; null when none. The server keys a company's streams
 * `{companyId}:{id}` (e.g. `sales.invoice/<uuid>:SI-1`); the record's id is the part after the company
 * (`companyId`, when given, is that company).
 */
export function recordForStreams(streams: readonly string[], records: readonly RecordMeta[], companyId?: string): { entity: string; id: string } | null {
  for (const stream of streams) {
    const slash = stream.indexOf('/');
    if (slash <= 0) continue;
    const category = stream.slice(0, slash);
    const meta = records.find((r) => r.stream === category);
    if (!meta) continue;
    // The caller's company, when known, is the prefix whatever its form; else a company id in its usual form.
    const key = stream.slice(slash + 1);
    const own = companyId ? `${companyId}:` : undefined;
    return { entity: meta.entity, id: own && key.startsWith(own) && key.length > own.length ? key.slice(own.length) : key.replace(COMPANY_PREFIX, '') };
  }
  return null;
}

/** "paymentTermsDays" → "Payment terms days". */
function humanize(name: string): string {
  const words = name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** The label of a record field by its path (`name`, `address.city` → the top-level field), or the path made readable ("paymentTermsDays" → "Payment terms days"). */
export function fieldLabel(meta: RecordMeta, path: string): LocalizedText {
  const top = path.split(/[.[]/)[0] ?? path;
  const field = meta.fields.find((f) => f.name === top);
  if (field) return field.label;
  const readable = humanize(top);
  return { et: readable, en: readable };
}

/**
 * A field value as display text, without business rules:
 * money → formatted and padded to `scale` (default 2); decimal and integer → formatted, trailing zeros
 * of the fraction dropped (3.000 → "3"); date → `formatDate`; enum → the option's label; reference →
 * the value's `label` (or the id when it is a plain value); boolean → Yes/No (`yes`, `no` are given);
 * text → as is. Null, undefined and "" → "". A value that is not a canonical decimal or ISO date is shown as is.
 */
export function formatFieldValue(field: FieldMeta | undefined, value: unknown, locale: Locale, words: { yes: string; no: string }): string {
  if (isEmpty(value)) return '';
  // A text, date or enum list shows its values (an enum's option labels) joined by ", " (production-web.md mechanism 1).
  if (Array.isArray(value) && field && field.type !== 'lines') {
    const item: FieldMeta = { ...field, type: field.type === 'text-list' ? 'text' : field.type === 'date-list' ? 'date' : field.type };
    return value
      .filter((v) => !isEmpty(v) && typeof v !== 'object')
      .map((v) => formatFieldValue(item, v, locale, words))
      .join(', ');
  }
  if (!field) return asText(value);
  const text = typeof value === 'number' ? String(value) : asText(value);
  switch (field.type) {
    case 'money': {
      if (!isCanonicalDecimal(text)) return text;
      const scale = field.scale ?? 2;
      const decimals = text.includes('.') ? text.length - text.indexOf('.') - 1 : 0;
      // Pad, never round: the screen shows the exact value.
      return formatDecimal(text, locale, Math.max(scale, decimals));
    }
    case 'decimal':
    case 'integer':
      return isCanonicalDecimal(text) ? formatDecimal(trimDecimal(text), locale) : text;
    case 'date':
      return /^\d{4}-\d{2}-\d{2}$/.test(text) ? formatDate(text, locale) : text;
    case 'enum': {
      const option = field.options?.find((o) => o.value === text);
      return option ? localize(option.label, locale) : text;
    }
    case 'boolean':
      return value === true || text === 'true' ? words.yes : value === false || text === 'false' ? words.no : text;
    default:
      return text;
  }
}

/**
 * The fields of a record action's form that are read-only: the record's own reference (`$self`) and, for
 * a restore, the version being restored (`$historyVersion`) (spec slice-1-hardening H15, H17). An Edit of
 * one record can then never be saved onto another. With `prefilled`, only fields that hold a value are locked.
 */
export function lockedFieldsFor(action: RecordAction, prefilled?: Record<string, unknown>): string[] {
  return Object.entries(action.prefill)
    .filter(([, source]) => source === '$self' || source === '$historyVersion')
    .map(([name]) => name)
    // A field is locked only with a value in it (review minor 5): an empty locked field could never be filled.
    .filter((name) => prefilled === undefined || (prefilled[name] !== undefined && prefilled[name] !== null && prefilled[name] !== ''));
}

/**
 * Whether an action prefills the record's content: a prefill source that names a record field (not `$self`, `$version`,
 * `$historyVersion`, `$today` or a `=literal`). Its form shows the content as loaded, so the version it checks against is
 * that content's, not the one the record page showed (review of #876; see `actionSearch`).
 */
export function prefillsContent(action: RecordAction): boolean {
  return Object.values(action.prefill).some((source) => !source.startsWith('$') && !source.startsWith('='));
}

/**
 * The query string of a record action's page: `version` = the History row a restore was chosen on (H17) and
 * `expected` = the record version on screen, so the form checks against what the person saw, never a version
 * loaded later (review minor 4). An action that prefills the record's content shows the content loaded on its page, so
 * that page checks against the version loaded instead (`prefillsContent`). Empty when the action uses neither.
 */
export function actionSearch(action: RecordAction, prefill: Record<string, unknown>): string {
  const fieldOf = (source: string) => Object.entries(action.prefill).find(([, s]) => s === source)?.[0];
  const params = new URLSearchParams();
  const historyField = fieldOf('$historyVersion');
  const versionField = fieldOf('$version');
  const version = historyField !== undefined ? prefill[historyField] : undefined;
  const expected = versionField !== undefined ? prefill[versionField] : undefined;
  if (typeof version === 'number') params.set('version', String(version));
  if (typeof expected === 'number') params.set('expected', String(expected));
  return params.size > 0 ? `?${params.toString()}` : '';
}

/** What a row's query says about the record it opens: its `openField` and its columns (for the `link` hint). */
export interface RowOpening {
  openField?: string;
  columns: readonly FieldMeta[];
}

/**
 * The record a row opens (spec list-usability LU56; operations-web "OpenField", OW17, OW19): without the query's
 * `openField`, `row.id` of `entity`; with it, the value of `row[openField]` (empty: none). When the `openField` column
 * has a `link` hint, the entity is `row[link.entityField]` and the id `row[link.idField]` (an empty entity: none).
 */
export function rowRecord(entity: string, row: Record<string, unknown>, query?: RowOpening): { entity: string; id: string } | undefined {
  const text = (value: unknown) => (typeof value === 'string' && value !== '' ? value : typeof value === 'number' ? String(value) : undefined);
  const openField = query?.openField;
  if (!openField) {
    return typeof row.id === 'string' && row.id !== '' ? { entity, id: row.id } : undefined;
  }
  const link = query.columns.find((c) => c.name === openField)?.hints?.link;
  if (link) {
    const target = text(row[link.entityField]);
    const id = text(row[link.idField]);
    return target && id ? { entity: target, id } : undefined;
  }
  const id = text(row[openField]);
  return id ? { entity, id } : undefined;
}

/** The address of a record's page. */
export const recordPath = (entity: string, id: string): string => `/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`;

/** The address of a row's record (spec list-usability LU56, LU64; operations-web OW17), or undefined when it has none. */
export function recordHref(entity: string, row: Record<string, unknown>, query?: RowOpening): string | undefined {
  const target = rowRecord(entity, row, query);
  return target ? recordPath(target.entity, target.id) : undefined;
}
