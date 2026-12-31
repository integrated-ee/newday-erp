import type { CommandMeta, ExplainTarget, FieldMeta } from '../contracts/types';
import { isCanonicalDecimal } from '../format/decimal';
import type { CommandPayload } from './client';

const NUMBER_TYPES = new Set(['integer', 'decimal', 'money']);

/** A picked lookup option's id, or the value as it is. */
const referenceId = (value: unknown): unknown => (value && typeof value === 'object' && 'id' in value ? (value as { id: unknown }).id : value);

/** True for a value a person left empty. */
const isEmpty = (value: unknown) => value === '' || value === null || value === undefined;

/** The typed items of a text list: split at commas, spaces and line breaks, blanks dropped, order and duplicates kept. */
function listItems(value: unknown): string[] {
  const parts = Array.isArray(value) ? value.map((v) => (isEmpty(v) ? '' : String(v))) : typeof value === 'string' ? value.split(/[\s,]+/) : [];
  return parts.map((p) => p.trim()).filter((p) => p !== '');
}

/**
 * The JSON of a list field (production-web.md mechanism 1), or undefined to leave the member out (nothing filled and
 * the field optional): a text or date list in typed or picked order, an enum list (check boxes) in option order.
 */
function serializeList(field: FieldMeta, value: unknown): string | undefined {
  let items = field.type === 'text-list' || field.type === 'date-list' ? listItems(value) : (Array.isArray(value) ? value : [value]).filter((v) => !isEmpty(v)).map(String);
  if (field.type === 'enum' && field.options) {
    const order = new Map(field.options.map((o, i) => [o.value, i]));
    items = [...items].sort((a, b) => (order.get(a) ?? Number.MAX_SAFE_INTEGER) - (order.get(b) ?? Number.MAX_SAFE_INTEGER));
  }
  if (items.length === 0 && !field.required) return undefined;
  return JSON.stringify(items);
}

const isList = (field: FieldMeta | undefined): boolean =>
  field !== undefined && (field.type === 'text-list' || field.type === 'date-list' || (field.type === 'enum' && field.multiple === true));

/** True for a line whose every cell is empty (a blank row of the grid). */
function isBlankLine(fields: readonly FieldMeta[], line: unknown): boolean {
  if (!line || typeof line !== 'object') return true;
  const byName = new Map(fields.map((f) => [f.name, f]));
  return Object.entries(line as Record<string, unknown>).every(([key, value]) => {
    if (isEmpty(value)) return true;
    const field = byName.get(key);
    if (isList(field)) return listItems(value).length === 0;
    return Array.isArray(value) && value.length === 0;
  });
}

/** True for text that reads as JSON. */
function isJson(text: string): boolean {
  try {
    JSON.parse(text);
    return true;
  } catch {
    return false;
  }
}

function serializeValue(field: FieldMeta | undefined, value: unknown): string {
  if (!field) return JSON.stringify(value ?? null);
  // Any JSON value, typed as JSON text: it goes out as typed, so its numbers do not pass through a binary float (#1102).
  if (field.json && typeof value === 'string' && isJson(value)) return value.trim();
  if (field.type === 'reference' && field.multiple && (value === '' || value === null || value === undefined)) return '[]';
  if (field.type === 'lines') {
    if (!Array.isArray(value)) return '[]';
    // A line's nested lists (`nested`, e.g. a proposal's cuts) are serialized with their own fields' types.
    const lineFields = [...(field.fields ?? []), ...(field.nested ?? [])];
    return `[${value.map((line) => serializeRecord(lineFields, (line ?? {}) as Record<string, unknown>)).join(',')}]`;
  }
  if (isList(field)) return serializeList(field, value) ?? '[]';
  // A required text left empty goes out as "", so the server answers with the command's own typed
  // error (e.g. customer.name-required) instead of a schema refusal of null.
  if ((value === '' || value === null || value === undefined) && field.required && field.type === 'text') return '""';
  if (value === '' || value === null || value === undefined) return 'null';
  if (NUMBER_TYPES.has(field.type)) {
    // A line-number picker's option (production-web.md mechanism 6) is sent as its id, a JSON number.
    const raw = referenceId(value);
    const text = typeof raw === 'number' ? String(raw) : raw;
    if (typeof text !== 'string' || !isCanonicalDecimal(text)) {
      throw new Error(`Field "${field.name}" must be a decimal number, got ${JSON.stringify(value)}.`);
    }
    // The literal goes out exactly as typed: no binary float on the way.
    return text;
  }
  if (field.type === 'boolean') {
    if (value === true || value === 'true') return 'true';
    if (value === false || value === 'false') return 'false';
    throw new Error(`Field "${field.name}" must be true or false.`);
  }
  if (field.type === 'reference' && field.multiple) {
    // Several picked records: always an array of ids, one pick included.
    const picked = Array.isArray(value) ? value : [value];
    return JSON.stringify(picked.filter((v) => v !== '' && v !== null && v !== undefined).map(referenceId));
  }
  if (field.type === 'reference' && typeof value === 'object' && 'id' in (value as object)) {
    return JSON.stringify((value as { id: unknown }).id);
  }
  return JSON.stringify(value);
}

const CUSTOM_PREFIX = 'custom.';

/** The object a member field belongs to (`forUnit` of `forUnit.serial`), or undefined for a plain field. */
const objectOf = (field: FieldMeta | undefined): string | undefined =>
  field && field.objectRequired !== undefined && field.name.includes('.') && !field.custom ? field.name.slice(0, field.name.indexOf('.')) : undefined;

function serializeRecord(fields: readonly FieldMeta[], record: Record<string, unknown>): string {
  const byName = new Map(fields.map((f) => [f.name, f]));
  const parts: string[] = [];
  const custom: string[] = [];
  // Object members (production-web.md mechanism 2): filled members only, gathered under their object at the place of
  // its first member; a required object with nothing filled is sent as {}.
  const objects = new Map<string, { index: number; members: string[] }>();
  const objectAt = (name: string) => {
    let entry = objects.get(name);
    if (!entry) {
      entry = { index: parts.length, members: [] };
      objects.set(name, entry);
      parts.push('');
    }
    return entry;
  };
  // A prefilled object value of an object field (`{ receipt: { orderNo, lineNo } }`) is taken member by member, as its
  // `{object}.{member}` fields hold it, so each member is sent with its type.
  const entries = Object.entries(record).flatMap(([key, value]): [string, unknown][] =>
    !byName.has(key) && value !== null && typeof value === 'object' && !Array.isArray(value) && fields.some((f) => objectOf(f) === key)
      ? Object.entries(value as Record<string, unknown>).map(([member, v]): [string, unknown] => [`${key}.${member}`, v])
      : [[key, value]],
  );
  for (const [key, value] of entries) {
    const field = byName.get(key);
    if (field?.custom && key.startsWith(CUSTOM_PREFIX)) {
      // A company's custom field goes inside the `custom` object (spec slice-4/custom-fields CF56). Left empty it is
      // left out (a create fills its default); on a change command an emptied one is sent as null and clears.
      if (value === undefined || (isEmpty(value) && !field.nullClears)) continue;
      custom.push(`${JSON.stringify(key.slice(CUSTOM_PREFIX.length))}:${isEmpty(value) ? 'null' : serializeValue({ ...field, required: false }, value)}`);
      continue;
    }
    const object = objectOf(field);
    if (object !== undefined && field) {
      const entry = objectAt(object);
      if (isList(field)) {
        const list = serializeList(field, value);
        if (list !== undefined) entry.members.push(`${JSON.stringify(key.slice(object.length + 1))}:${list}`);
        continue;
      }
      if (!isEmpty(value)) entry.members.push(`${JSON.stringify(key.slice(object.length + 1))}:${serializeValue(field, value)}`);
      continue;
    }
    if (value === undefined && !field) continue;
    if (field && isList(field)) {
      // Nothing typed or picked: the member is left out (the server keeps its default).
      const list = serializeList(field, value);
      if (list !== undefined) parts.push(`${JSON.stringify(key)}:${list}`);
      continue;
    }
    if (field?.type === 'lines' && field.keepWhenEmpty) {
      // keepWhenEmpty (mechanism 3): blank lines are dropped; no line left leaves the member out (keep the stored lines).
      const filled = Array.isArray(value) ? value.filter((line) => !isBlankLine(field.fields ?? [], line)) : [];
      if (filled.length === 0) continue;
      parts.push(`${JSON.stringify(key)}:${serializeValue(field, filled)}`);
      continue;
    }
    // An optional member that may not be null (a server default such as a production order's cost sharing) left empty
    // is left out, so the server fills its default; null would be refused as missing (production-web PW12).
    if (field?.omitWhenEmpty && isEmpty(value)) continue;
    parts.push(`${JSON.stringify(key)}:${serializeValue(field, value)}`);
  }
  // A required object none of whose members the record holds is still sent ({}): the server answers with its own error.
  for (const field of fields) {
    const object = objectOf(field);
    if (object !== undefined && field.objectRequired) objectAt(object);
  }
  for (const [name, entry] of objects) {
    const required = fields.some((f) => objectOf(f) === name && f.objectRequired);
    parts[entry.index] = entry.members.length > 0 || required ? `${JSON.stringify(name)}:{${entry.members.join(',')}}` : '';
  }
  const kept = parts.filter((p) => p !== '');
  if (custom.length > 0) kept.push(`"custom":{${custom.join(',')}}`);
  return `{${kept.join(',')}}`;
}

/**
 * Serializes a form payload to the JSON body of a command, using the command's metadata:
 * - a required `text` field that is empty is written as "" (the server refuses it with its own typed error);
 * - `integer`, `decimal` and `money` values (canonical decimal strings) are written as JSON number
 *   literals exactly as given ("100.10" → 100.10), never through a binary float;
 * - "" , null and undefined become null; `boolean` "true"/"false" (or booleans) become true/false;
 * - `lines` are arrays serialized with the line fields' metadata; a lines value that is not an array
 *   (including null) becomes [];
 * - `reference` values may be a lookup option `{ id, label }`; only the id is written; a `multiple` reference is
 *   written as an array of ids (empty: []);
 * - a `json` text (any JSON value) is written as the JSON that was typed; text that is not JSON as a string;
 * - other types and keys not in the metadata are written with JSON.stringify;
 * - a company's custom fields (`custom.<name>`) go inside one `custom` object, empty ones left out (or null on a
 *   change command, where it clears);
 * - a text list (typed comma, space or line separated) and a date list are arrays in typed or picked order, an enum
 *   list (check boxes) an array in option order; nothing filled leaves an optional list out (production-web.md
 *   mechanism 1);
 * - the members of an object field (`{object}.{member}`) go inside one `{object}` with the filled members only; none
 *   filled leaves it out, or sends {} when the object is required (mechanism 2);
 * - a `keepWhenEmpty` lines field drops its blank lines and is left out when none is left (mechanism 3).
 * Throws when a number field holds a value that is not a canonical decimal (the form validates first).
 */
export function serializeCommand(command: CommandMeta, payload: CommandPayload): string {
  return serializeRecord(command.fields, payload);
}

/**
 * The body of POST /explain: `{ "target": …, "maxEntries": n, "after": n, "includeFreeText": true }`.
 * Sequences (`target.sequence`, `after`) and `line` are written as JSON number literals (the server
 * refuses numbers in strings); `maxEntries` and `after` only when given.
 */
export function serializeExplainRequest(target: ExplainTarget, page?: { after?: string; maxEntries?: number }): string {
  const integer = (value: string | number, name: string): string => {
    const text = String(value);
    if (!/^-?\d+$/.test(text)) throw new Error(`${name} must be a whole number, got ${JSON.stringify(value)}.`);
    return text;
  };
  const parts: string[] = [];
  switch (target.kind) {
    case 'balance': {
      parts.push('"kind":"balance"');
      if (target.account) parts.push(`"account":${JSON.stringify(target.account)}`);
      if (target.party) parts.push(`"party":${JSON.stringify({ kind: target.party.kind, id: target.party.id })}`);
      if (target.from) parts.push(`"from":${JSON.stringify(target.from)}`);
      if (target.to) parts.push(`"to":${JSON.stringify(target.to)}`);
      if (target.withoutCostObject) parts.push('"withoutCostObject":true');
      break;
    }
    case 'entry':
      parts.push('"kind":"entry"', `"sequence":${integer(target.sequence, 'sequence')}`);
      break;
    case 'line':
      parts.push('"kind":"line"', `"sequence":${integer(target.sequence, 'sequence')}`, `"line":${integer(target.line, 'line')}`);
      break;
    case 'document':
      parts.push('"kind":"document"', `"documentNo":${JSON.stringify(target.documentNo)}`);
      break;
  }
  const body = [`"target":{${parts.join(',')}}`];
  if (page?.maxEntries !== undefined) body.push(`"maxEntries":${integer(page.maxEntries, 'maxEntries')}`);
  if (page?.after !== undefined) body.push(`"after":${integer(page.after, 'after')}`);
  body.push('"includeFreeText":true');
  return `{${body.join(',')}}`;
}
