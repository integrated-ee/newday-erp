// Adapts the server's wire format to the client model in contracts/types.ts. The preferred wire
// shape is that model itself (see docs/adr/0004-web-ui-shell.md); for commands that arrive as a
// JSON Schema with x- annotations instead, the fields are derived from the schema here, so the
// contract still has one definition (the C# record) and the UI reads whatever is generated from it.

import type {
  CommandMeta,
  CommandResult,
  ContractCatalog,
  ContractSchema,
  FieldGroup,
  FieldHints,
  FieldMeta,
  FieldType,
  Importance,
  WidgetType,
  JournalLine,
  LocalizedText,
  MessageCatalog,
  NumberDrawn,
  QueryMeta,
  TypedError,
  ActorRef,
  CommandTrace,
  ExplainedLine,
  ExplainTarget,
  Explanation,
  RecordData,
  RecordHistory,
  RecordMeta,
  RecordActionEach,
  RuleProviderMeta,
} from '../contracts/types';
import { isNumber, numberText } from './exactJson';
import type { PlanOutcome } from './plans';

type Json = Record<string, unknown>;
const isObject = (v: unknown): v is Json => typeof v === 'object' && v !== null && !Array.isArray(v);
const str = (v: unknown): string | undefined => (typeof v === 'string' ? v : undefined);
/** An error's named arguments: string values only (dates, decimals and names as invariant text). */
const stringArgs = (v: Json): Record<string, string> =>
  Object.fromEntries(Object.entries(v).filter((e): e is [string, string] => typeof e[1] === 'string'));

/** JSON.parse that keeps number literals' exact text (decimals stay exact) where the runtime supports source access. */
export function parseJsonExact(text: string): unknown {
  if (text.trim() === '') return null;
  const reviver = (_key: string, value: unknown, context?: { source?: string }) =>
    typeof value === 'number' && context?.source !== undefined ? context.source : typeof value === 'number' ? String(value) : value;
  return JSON.parse(text, reviver as (key: string, value: unknown) => unknown);
}

/** A localized label from `{et,en}`, a plain string, or the name as last resort. */
export function adaptLabel(value: unknown, fallback: string): LocalizedText {
  if (isObject(value)) {
    const et = str(value.et) ?? str(value.en) ?? fallback;
    const en = str(value.en) ?? str(value.et) ?? fallback;
    return { et, en };
  }
  if (typeof value === 'string' && value !== '') return { et: value, en: value };
  return { et: fallback, en: fallback };
}

/** Readable fallback label from a camelCase name: "postingDate" → "Posting date". */
function humanize(name: string): string {
  const words = name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

const IMPORTANCES: readonly Importance[] = ['primary', 'secondary', 'tertiary'];
const WIDGETS: readonly WidgetType[] = ['text', 'number', 'money', 'date', 'lookup', 'grid', 'journal-lines', 'form-section', 'error-display', 'record-header', 'tag'];

/**
 * The generated form hints of a field (`ui` / `x-ui`, from the C# record's attributes, spec ui-hints decision 4): group,
 * importance, widget and hidden. An importance or widget the client does not know is left out, so the layout uses
 * its defaults. Undefined when nothing is left.
 */
function adaptUi(raw: unknown): FieldHints | undefined {
  if (!isObject(raw)) return undefined;
  const hints: FieldHints = {
    ...(str(raw.group) ? { group: str(raw.group) } : {}),
    ...(IMPORTANCES.includes(raw.importance as Importance) ? { importance: raw.importance as Importance } : {}),
    ...(WIDGETS.includes(raw.widget as WidgetType) ? { widget: raw.widget as WidgetType } : {}),
    ...(raw.hidden === true ? { hidden: true } : {}),
  };
  return Object.keys(hints).length > 0 ? hints : undefined;
}

/** The id of the record a command creates (`newId` / `x-new-id`): the client draws it per intent, like commandId, and never shows it. */
const newIdField = (name: string, required: boolean, label: LocalizedText): FieldMeta => ({ name, type: 'id', required, label, hints: { hidden: true } });

function fieldFromSchema(name: string, schema: Json, required: boolean): FieldMeta {
  const types = Array.isArray(schema.type) ? schema.type.filter((t) => t !== 'null') : [schema.type];
  const type0 = str(types[0]);
  const format = str(schema.format);
  const label = adaptLabel(schema['x-labels'] ?? schema['x-label'] ?? schema.title, humanize(name));
  if (schema['x-new-id'] === true) return newIdField(name, required, label);
  let type: FieldType = 'text';
  let fields: FieldMeta[] | undefined;
  if (str(schema['x-type'])) type = schema['x-type'] as FieldType;
  else if (schema['x-reference'] !== undefined) type = 'reference';
  else if (Array.isArray(schema.enum)) type = 'enum';
  else if (type0 === 'integer') type = 'integer';
  else if (type0 === 'number') type = schema['x-money'] ? 'money' : 'decimal';
  else if (type0 === 'boolean') type = 'boolean';
  else if (type0 === 'string' && format === 'date') type = 'date';
  else if (type0 === 'string' && format === 'uuid' && name === 'commandId') type = 'id';
  else if (type0 === 'array' && isObject(schema.items)) {
    type = 'lines';
    fields = fieldsFromSchema(schema.items);
  }
  const ref = schema['x-reference'];
  const hints = adaptUi(schema['x-ui']);
  return {
    name,
    type,
    required,
    label,
    ...(typeof schema.maxLength === 'number' ? { maxLength: schema.maxLength } : {}),
    // Money shows at least two decimals and never rounds what was typed: the client model carries no scale for it.
    ...(typeof schema['x-scale'] === 'number' && type !== 'money' ? { scale: schema['x-scale'] } : {}),
    ...(type === 'money' && str(schema['x-currency-field']) ? { currencyField: str(schema['x-currency-field']) } : {}),
    ...(ref !== undefined ? { reference: { entity: isObject(ref) ? (str(ref.entity) ?? name) : String(ref) } } : {}),
    // An array with x-reference is several picked ids (a multi-picker).
    ...(ref !== undefined && type === 'reference' && type0 === 'array' ? { multiple: true } : {}),
    ...(Array.isArray(schema.enum)
      ? { options: schema.enum.map((v) => ({ value: String(v), label: adaptLabel(isObject(schema['x-enum-labels']) ? schema['x-enum-labels'][String(v)] : undefined, String(v)) })) }
      : {}),
    ...(fields ? { fields } : {}),
    ...(hints ? { hints } : {}),
    ...(isObject(schema['x-hints']) ? { help: adaptLabel(schema['x-hints'], '') } : {}),
    ...(schema['x-null-clears'] === true ? { nullClears: true } : {}),
  };
}

function fieldsFromSchema(schema: Json): FieldMeta[] {
  const properties = isObject(schema.properties) ? schema.properties : {};
  const required = new Set(Array.isArray(schema.required) ? schema.required.map(String) : []);
  return Object.entries(properties)
    .filter(([, s]) => isObject(s))
    .map(([name, s]) => fieldFromSchema(name, s as Json, required.has(name)));
}

/** A whole number given as a number or as its exact text; undefined otherwise. */
function metaNumber(value: unknown): number | undefined {
  if (typeof value === 'number' && Number.isInteger(value)) return value;
  if (typeof value === 'string' && /^\d+$/.test(value)) return Number(value);
  return undefined;
}

function adaptFields(raw: unknown): FieldMeta[] {
  if (!Array.isArray(raw)) return [];
  return raw.filter(isObject).map((f) => {
    const name = str(f.name) ?? '';
    // Metadata numbers stay numbers even when the body was read with parseJsonExact (numbers as text).
    const scale = metaNumber(f.scale);
    const maxLength = metaNumber(f.maxLength);
    return {
      ...(f as unknown as FieldMeta),
      name,
      required: Boolean(f.required),
      label: adaptLabel(f.label, humanize(name)),
      ...(scale !== undefined ? { scale } : {}),
      ...(maxLength !== undefined ? { maxLength } : {}),
      ...(Array.isArray(f.fields) ? { fields: adaptFields(f.fields) } : {}),
    };
  });
}

const SERVER_KINDS: Record<string, FieldType> = {
  text: 'text',
  integer: 'integer',
  number: 'decimal',
  boolean: 'boolean',
  date: 'date',
  'date-time': 'text',
  enum: 'enum',
  array: 'lines',
  any: 'text',
};

/**
 * One flattened server field (path, kind, labels, hints, scale, options and the UI hints generated from the C# record:
 * money, currencyField, ui, newId) as FieldMeta. Nothing is guessed from the field's or the command's name.
 */
function fromServerField(raw: Json, name: string): FieldMeta {
  const kind = str(raw.kind) ?? 'text';
  const required = Boolean(raw.required);
  const label = adaptLabel(raw.labels, humanize(name));
  if (raw.newId === true) return newIdField(name, required, label);
  // A field is a picker when the contract says so: `reference` is generated from [Reference] on the
  // command record (ADR 0008 item 2, ADR 0009 item 9), for codes and ids alike.
  const reference = typeof raw.reference === 'string' && raw.reference !== '' ? raw.reference : undefined;
  // [Money] on the record: an amount, in the currency of `currencyField` or the base currency.
  const money = !reference && kind === 'number' && raw.money === true;
  const list = scalarList(raw);
  const options = list === 'enum' && isObject(raw.items) ? raw.items.options : raw.options;
  const type: FieldType = reference
    ? 'reference'
    : money
      ? 'money'
      : list === 'text'
        ? 'text-list'
        : list === 'date'
          ? 'date-list'
          : list === 'enum'
            ? 'enum'
            : kind === 'uuid'
              ? 'text'
              : (SERVER_KINDS[kind] ?? 'text');
  const help = isObject(raw.hints) && Object.keys(raw.hints).length > 0 ? adaptLabel(raw.hints, '') : undefined;
  const hints = adaptUi(raw.ui);
  return {
    name,
    type,
    required,
    label,
    ...(help ? { help } : {}),
    ...(kind === 'any' && type === 'text' ? { json: true as const } : {}),
    // Money shows at least two decimals and never rounds what was typed: the client model carries no scale for it.
    ...(!money && metaNumber(raw.scale) !== undefined ? { scale: metaNumber(raw.scale) } : {}),
    ...(money && str(raw.currencyField) ? { currencyField: str(raw.currencyField) } : {}),
    ...(reference ? { reference: { entity: reference } } : {}),
    // An array with a reference is several picked ids (e.g. a count's countedBy): a multi-picker, sent as an array.
    ...(reference && kind === 'array' ? { multiple: true } : {}),
    ...(Array.isArray(options) ? { options: adaptOptions(options) } : {}),
    ...(list === 'enum' ? { multiple: true } : {}),
    ...(hints ? { hints } : {}),
    ...(raw.nullClears === true ? { nullClears: true } : {}),
    ...(raw.nullable === true ? { nullable: true } : {}),
    // An optional member the server does not take as null (it has a default, e.g. cost sharing): left out when empty.
    ...(raw.required === false && raw.nullable === false ? { omitWhenEmpty: true } : {}),
    ...(raw.keepWhenEmpty === true ? { keepWhenEmpty: true } : {}),
    // Required while none of these members of the same record has a value (#468).
    ...(Array.isArray(raw.requiredUnless) && raw.requiredUnless.length > 0 ? { requiredUnless: raw.requiredUnless.filter((n): n is string => typeof n === 'string') } : {}),
  };
}

/** Options as plain values or as `{ value, label: { en, et } }` (the generated option labels, #517). */
function adaptOptions(raw: unknown[]): { value: string; label: LocalizedText }[] {
  return raw.map((o) => (isObject(o) ? { value: String(o.value), label: adaptLabel(o.label, String(o.value)) } : { value: String(o), label: { et: String(o), en: String(o) } }));
}

/**
 * The kind of a scalar array by its `items` (docs/specs/production-web.md mechanism 1): a text list, a date list, a
 * group of check boxes (`enum`), or `hidden` (ids without a lookup: never shown, never sent). Undefined for a lines
 * array (no `items`) and for an array with a reference (the multi-picker).
 */
function scalarList(raw: Json): 'text' | 'date' | 'enum' | 'hidden' | undefined {
  if (str(raw.kind) !== 'array' || !isObject(raw.items)) return undefined;
  if (typeof raw.reference === 'string' && raw.reference !== '') return undefined;
  const kind = str(raw.items.kind);
  return kind === 'text' || kind === 'date' || kind === 'enum' ? kind : 'hidden';
}

/** The widget type of a company's custom field (spec slice-4/custom-fields, "Contract") by its field type. */
const CUSTOM_TYPES: Record<string, FieldType> = {
  text: 'text',
  number: 'decimal',
  money: 'money',
  date: 'date',
  'yes-no': 'boolean',
  option: 'enum',
  link: 'reference',
};

/**
 * A company's custom field (`custom.<name>`, spec slice-4/custom-fields CF55): typed by its field type, option labels
 * from `optionLabels`, and placed by its group: `main` with the command's own fields (after them), `more` behind
 * "More fields". The form keeps its path as the name; the serializer nests it into the `custom` object.
 */
function fromCustomField(raw: Json, path: string): FieldMeta {
  const base = fromServerField(raw, path);
  const custom = raw.custom as Json;
  const customType = str(custom.type) ?? 'text';
  const group = str(custom.group) === 'more' ? 'more' : 'main';
  const order = metaNumber(custom.order) ?? 0;
  const optionLabels = isObject(raw.optionLabels) ? raw.optionLabels : {};
  const maxLength = metaNumber(raw.maxLength);
  const type = CUSTOM_TYPES[customType] ?? base.type;
  return {
    ...base,
    type,
    ...(maxLength !== undefined && type === 'text' ? { maxLength } : {}),
    ...(base.options ? { options: base.options.map((o) => ({ value: o.value, label: adaptLabel(optionLabels[o.value], o.value) })) } : {}),
    custom: { type: customType, group, order },
    ...(group === 'more' ? { hints: { ...base.hints, importance: 'tertiary' as const } } : {}),
  };
}

/** Placement order of custom fields: `main` before `more`, then order, then name. */
function byPlacement(a: FieldMeta, b: FieldMeta): number {
  const group = (f: FieldMeta) => (f.custom?.group === 'more' ? 1 : 0);
  return group(a) - group(b) || (a.custom?.order ?? 0) - (b.custom?.order ?? 0) || (a.name < b.name ? -1 : a.name > b.name ? 1 : 0);
}

/** "{object}: {member}" in each language (docs/specs/production-web.md mechanism 2). */
function objectLabel(object: LocalizedText, member: LocalizedText): LocalizedText {
  return { en: `${object.en}: ${member.en}`, et: `${object.et}: ${member.et}` };
}

/**
 * The declared scalar members of an object field (`{prefix}{object}.{member}`) as fields named `{object}.{member}`
 * (docs/specs/production-web.md mechanism 2): labelled "{object}: {member}", required only when the object is, and
 * tertiary in a line unless the object is required. Nested objects and arrays of objects inside the object are left
 * out (they stay optional on the server); a map (no declared members) and a hidden object give none.
 */
function objectMembers(raw: Json[], prefix: string, object: Json, inLine: boolean): FieldMeta[] {
  // A hidden object (`[Hidden]`, e.g. a sales line's personText, invoice-line-person-names IL19f) is never shown, and
  // neither are its members: the server sets it, forms leave it out.
  if (isObject(object.ui) && object.ui.hidden === true) return [];
  const objectPath = str(object.path) ?? '';
  const name = objectPath.slice(prefix.length);
  const objectRequired = Boolean(object.required);
  const objectText = adaptLabel(object.labels, humanize(name));
  const members: FieldMeta[] = [];
  for (const entry of raw) {
    const path = str(entry.path) ?? '';
    if (!path.startsWith(`${objectPath}.`)) continue;
    const member = path.slice(objectPath.length + 1);
    if (!/^[^.[\]]+$/.test(member)) continue;
    const kind = str(entry.kind);
    if (kind === 'object' || (kind === 'array' && !isObject(entry.items) && !(typeof entry.reference === 'string' && entry.reference !== ''))) continue;
    if (scalarList(entry) === 'hidden') continue;
    const field = fromServerField({ ...entry, required: objectRequired && Boolean(entry.required) }, `${name}.${member}`);
    const tertiary = inLine && !objectRequired;
    members.push({
      ...field,
      objectRequired,
      label: objectLabel(objectText, adaptLabel(entry.labels, humanize(member))),
      ...(tertiary ? { hints: { ...field.hints, importance: 'tertiary' as const } } : {}),
    });
  }
  return members;
}

/**
 * A list of objects inside a line (`lines[].cuts`) as a `lines` field: its scalar members and the members of its objects
 * (`{object}.{member}`); lists deeper inside are left out.
 */
function nestedLines(raw: Json[], entry: Json, name: string): FieldMeta {
  const path = str(entry.path) ?? '';
  const fields: FieldMeta[] = [];
  for (const child of raw) {
    const m = new RegExp(`^${path.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\[\\]\\.([^.[\\]]+)$`).exec(str(child.path) ?? '');
    if (!m) continue;
    const kind = str(child.kind);
    if (kind === 'object') {
      fields.push(...objectMembers(raw, `${path}[].`, child, true));
      continue;
    }
    if (kind === 'array' || scalarList(child) === 'hidden') continue;
    fields.push(fromServerField(child, m[1]!));
  }
  return { ...fromServerField({ ...entry, kind: 'array' }, name), type: 'lines', fields };
}

/**
 * The server's flat field list (lines[].quantity under lines) as a FieldMeta tree. Scalar arrays are lists by their
 * `items` (ids without a lookup are left out), the declared members of an object are `{object}.{member}` fields
 * (production-web.md mechanisms 1 and 2), and a company's custom fields (`custom.<name>`) follow the command's own
 * fields in placement order. Arrays of objects inside a line or an object are not edited by the widgets; they are
 * optional on the server.
 */
function fromServerFields(raw: Json[]): FieldMeta[] {
  const top: FieldMeta[] = [];
  for (const entry of raw) {
    const path = str(entry.path) ?? '';
    if (!/^[^.[\]]+$/.test(path)) continue;
    if (str(entry.kind) === 'object') {
      if (path !== 'custom') top.push(...objectMembers(raw, '', entry, false));
      continue;
    }
    if (scalarList(entry) === 'hidden') continue;
    top.push(fromServerField(entry, path));
  }
  const custom = raw
    .filter((entry) => /^custom\.[^.[\]]+$/.test(str(entry.path) ?? '') && isObject(entry.custom))
    .map((entry) => fromCustomField(entry, str(entry.path)!))
    .sort(byPlacement);
  top.push(...custom);
  for (const entry of raw) {
    const m = /^([^.[\]]+)\[\]\.([^.[\]]+)$/.exec(str(entry.path) ?? '');
    const parent = m ? top.find((f) => f.name === m[1] && f.type === 'lines') : undefined;
    if (!m || !parent) continue;
    const kind = str(entry.kind);
    if (kind === 'object') {
      (parent.fields ??= []).push(...objectMembers(raw, `${m[1]}[].`, entry, true));
      continue;
    }
    // A scalar list in a line is a cell (lines[].serials); arrays of objects (lines[].dimensions) are not edited, but
    // their fields are kept as the line's `nested` lines so a prefilled line is sent with its types.
    const list = scalarList(entry);
    if (kind === 'array' && list === undefined && !(typeof entry.reference === 'string' && entry.reference !== '')) {
      (parent.nested ??= []).push(nestedLines(raw, entry, m[2]!));
      continue;
    }
    if (kind === 'array' && list === 'hidden' && !(typeof entry.reference === 'string' && entry.reference !== '')) continue;
    if (list === 'hidden') continue;
    (parent.fields ??= []).push(fromServerField(entry, m[2]!));
  }
  return top;
}

export function adaptCommand(raw: Json): CommandMeta {
  const name = str(raw.name) ?? '';
  const rawFields = Array.isArray(raw.fields) ? raw.fields.filter(isObject) : null;
  let fields: FieldMeta[];
  // The server's shape: flattened fields with paths, or none at all for a command whose only member is its command id
  // (`company.archive`, spec company-archive CA59), which still gets the command id below.
  const serverShape = rawFields !== null && (rawFields.some((f) => 'path' in f) || (rawFields.length === 0 && isObject(raw.schema)));
  if (rawFields && serverShape) {
    fields = fromServerFields(rawFields);
    // The server lists commandId only in the schema; the client fills it (idempotency key).
    const schemaProps = isObject(raw.schema) && isObject(raw.schema.properties) ? raw.schema.properties : {};
    if ('commandId' in schemaProps) fields.unshift({ name: 'commandId', type: 'id', required: true, label: { et: 'Käsu id', en: 'Command id' } });
  } else if (rawFields) {
    fields = adaptFields(rawFields);
  } else {
    fields = isObject(raw.schema) ? fieldsFromSchema(raw.schema) : [];
  }
  const { groups: _groups, keywords: _keywords, hint: _hint, ...rest } = raw;
  const groups = adaptGroups(raw.groups);
  const keywords = adaptKeywords(raw.keywords);
  const hint = adaptHint(raw.hints ?? raw.hint);
  return {
    ...(rest as unknown as CommandMeta),
    name,
    module: str(raw.module) ?? name.split('.')[0] ?? '',
    label: adaptLabel(raw.label ?? raw.labels ?? raw.title, name),
    // The command's own hint ([Hint] on the record, `hints`), per language: a form with nothing to fill in shows it
    // under its title in the person's language (company-archive CA59).
    ...(hint ? { hint } : {}),
    fields,
    // The form's field groups, in the order the record's members use them ([FieldGroup] / [GroupLabel]).
    ...(groups ? { groups } : {}),
    simulate: raw.simulate !== false,
    // The scopes the server's catalog requires (#221); the UI hides a create button the user may not use.
    ...(Array.isArray(raw.scopes) ? { scopes: raw.scopes.filter((scope): scope is string => typeof scope === 'string') } : {}),
    // Palette words exactly as generated from the C# record ([Keywords], docs/specs/explain-palette-et.md decision 8).
    ...(keywords ? { keywords } : {}),
  };
}

/**
 * The command's hint in each language it is written in, with no fallback to the other language (company-archive CA59:
 * the form shows it only in the person's language); undefined when it has none. A plain string is English, the base
 * language.
 */
function adaptHint(raw: unknown): Partial<LocalizedText> | undefined {
  const own = (value: unknown) => (typeof value === 'string' && value.trim() !== '' ? value : undefined);
  const en = isObject(raw) ? own(raw.en) : own(raw);
  const et = isObject(raw) ? own(raw.et) : undefined;
  if (en === undefined && et === undefined) return undefined;
  return { ...(en !== undefined ? { en } : {}), ...(et !== undefined ? { et } : {}) };
}

/** The command's field groups: `{ id, labels }` from the server (Estonian falls back to English), or the client's `{ id, label }`. */
function adaptGroups(raw: unknown): FieldGroup[] | undefined {
  if (!Array.isArray(raw)) return undefined;
  const groups = raw
    .filter(isObject)
    .filter((g) => str(g.id))
    .map((g) => ({ id: str(g.id)!, label: adaptLabel(g.labels ?? g.label, str(g.id)!) }));
  return groups.length > 0 ? groups : undefined;
}

/** The command's palette words per language; undefined when there are none. */
function adaptKeywords(raw: unknown): { en?: string[]; et?: string[] } | undefined {
  const words = (language: 'en' | 'et'): string[] =>
    isObject(raw) && Array.isArray(raw[language]) ? (raw[language] as unknown[]).filter((w): w is string => typeof w === 'string') : [];
  const en = words('en');
  const et = words('et');
  if (en.length === 0 && et.length === 0) return undefined;
  return { ...(en.length > 0 ? { en } : {}), ...(et.length > 0 ? { et } : {}) };
}

/** The server texts catalogue (`messages` of GET /contracts); undefined on an older server without one. */
function adaptMessages(raw: unknown): MessageCatalog | undefined {
  if (!isObject(raw)) return undefined;
  const section = <T>(value: unknown): Record<string, T> => (isObject(value) ? (value as Record<string, T>) : {});
  return {
    errors: section(raw.errors),
    facts: section(raw.facts),
    values: section(raw.values),
    scopes: section(raw.scopes),
    ...(isObject(raw.records) ? { records: Object.fromEntries(Object.entries(raw.records).map(([category, label]) => [category, adaptLabel(label, category)])) } : {}),
    ...(isObject(raw.commands) ? { commands: Object.fromEntries(Object.entries(raw.commands).map(([name, label]) => [name, adaptLabel(label, name)])) } : {}),
  };
}

export function adaptQuery(raw: Json): QueryMeta {
  const name = str(raw.name) ?? '';
  return {
    name,
    label: adaptLabel(raw.label, name),
    entity: str(raw.entity) ?? name.split('.')[0] ?? '',
    columns: Array.isArray(raw.columns) ? adaptFields(raw.columns) : [],
    // What the list can search, sort and filter (spec list-usability LU1); an older server sends none of them.
    filters: names(raw.filters),
    ranges: names(raw.ranges),
    search: names(raw.search),
    sortable: names(raw.sortable),
    ...(str(raw.defaultSort) ? { defaultSort: str(raw.defaultSort)! } : {}),
    ...withFilterLookups(filterLookups(raw.filterLookups, names(raw.filters))),
    ...withNames('filterMultiple', names(raw.filterMultiple).filter((f) => names(raw.filters).includes(f))),
    ...withNames('filterRequired', names(raw.filterRequired).filter((f) => names(raw.filters).includes(f))),
    ...(str(raw.openField) ? { openField: str(raw.openField)! } : {}),
  };
}

/** The kernel's limits (spec operations-web OW59); absent unless the metadata gives a positive whole `planMaxSteps`. */
function adaptLimits(raw: unknown): { limits?: { planMaxSteps: number } } {
  if (!isObject(raw)) return {};
  const max = raw.planMaxSteps;
  return typeof max === 'number' && Number.isInteger(max) && max > 0 ? { limits: { planMaxSteps: max } } : {};
}

/** A record action's `each` (spec operations-web "Each", OW55); undefined unless it names a query. */
function adaptEach(raw: unknown): RecordActionEach | undefined {
  if (!isObject(raw) || !str(raw.query)) return undefined;
  const texts = (value: unknown): Record<string, string> =>
    isObject(value) ? Object.fromEntries(Object.entries(value).filter((e): e is [string, string] => typeof e[1] === 'string')) : {};
  return { query: str(raw.query)!, filters: texts(raw.filters), rowPrefill: texts(raw.rowPrefill), asked: names(raw.asked) };
}

/** The `filterLookups` member when the query has pickers; absent otherwise (as an older server). */
function withFilterLookups(lookups: Record<string, string>): { filterLookups?: Record<string, string> } {
  return Object.keys(lookups).length > 0 ? { filterLookups: lookups } : {};
}

/** A list member of a query (FP70, LV80) when it names any filter; absent otherwise (as an older server). */
function withNames<K extends 'filterMultiple' | 'filterRequired'>(key: K, list: string[]): Partial<Record<K, string[]>> {
  return list.length > 0 ? ({ [key]: list } as Partial<Record<K, string[]>>) : {};
}

/**
 * The reference filters of a query and their lookups (spec filter-pickers FP3, FP43): only text entries that name a
 * filter of the query; an older server without them, or anything else, is no pickers.
 */
function filterLookups(value: unknown, filters: string[]): Record<string, string> {
  if (!isObject(value)) return {};
  return Object.fromEntries(
    Object.entries(value).filter((entry): entry is [string, string] => typeof entry[1] === 'string' && entry[1] !== '' && filters.includes(entry[0])),
  );
}

/** A list of names from the metadata: only the texts of an array; anything else is no names. */
function names(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string' && v !== '') : [];
}

/** A record type from the metadata; its fields read like a command's. */
export function adaptRecordMeta(raw: Json): RecordMeta {
  const entity = str(raw.entity) ?? '';
  type Related = NonNullable<RecordMeta['related']>[number];
  type Action = NonNullable<RecordMeta['actions']>[number];
  const { sections: _rawSections, fieldOrder: _rawFieldOrder, hiddenFields: _rawHiddenFields, ...rest } = raw;
  return {
    ...(rest as unknown as RecordMeta),
    entity,
    label: adaptLabel(raw.label, entity),
    stream: str(raw.stream) ?? entity,
    titleField: str(raw.titleField) ?? 'name',
    fields: adaptFields(raw.fields),
    ...(Array.isArray(raw.related)
      ? {
          related: raw.related.filter(isObject).map((r) => ({
            ...(r as unknown as Related),
            label: adaptLabel(r.label, str(r.id) ?? ''),
          })),
        }
      : {}),
    ...(Array.isArray(raw.sections)
      ? {
          sections: raw.sections
            .filter(isObject)
            .filter((s) => typeof s.id === 'string' && Array.isArray(s.fields))
            .map((s) => ({
              id: s.id as string,
              label: adaptLabel(s.label, s.id as string),
              fields: (s.fields as unknown[]).filter((f): f is string => typeof f === 'string'),
              ...(typeof s.order === 'number' ? { order: s.order } : {}),
              ...(s.collapsed === true ? { collapsed: true } : {}),
            })),
        }
      : {}),
    ...(Array.isArray(raw.fieldOrder)
      ? { fieldOrder: raw.fieldOrder.filter((f): f is string => typeof f === 'string') }
      : {}),
    ...(Array.isArray(raw.hiddenFields)
      ? { hiddenFields: raw.hiddenFields.filter((f): f is string => typeof f === 'string') }
      : {}),
    ...(Array.isArray(raw.actions)
      ? {
          actions: raw.actions.filter(isObject).map((a) => {
            const { each: rawEach, ...rest } = a;
            const each = adaptEach(rawEach);
            return {
              ...(rest as unknown as Action),
              prefill: isObject(a.prefill) ? (a.prefill as Record<string, string>) : {},
              ...(a.label !== undefined ? { label: adaptLabel(a.label, str(a.command) ?? '') } : {}),
              ...(each ? { each } : {}),
            };
          }),
        }
      : {}),
  };
}

/** The fields with what their lookup's options are codes of, so that a form knows it without the catalogue (#1014). */
function withCodes(fields: FieldMeta[], codes: ReadonlyMap<string, string>): FieldMeta[] {
  return fields.map((field) => {
    const codesOf = field.reference && codes.get(field.reference.entity);
    return codesOf ? { ...field, reference: { ...field.reference!, codesOf } } : field;
  });
}

export function adaptCatalog(raw: unknown): ContractCatalog {
  const body = isObject(raw) ? raw : {};
  const codes = new Map((Array.isArray(body.lookups) ? body.lookups : []).filter(isObject).flatMap((l) => (str(l.codesOf) ? [[str(l.entity) ?? '', str(l.codesOf)!] as const] : [])));
  return {
    version: str(body.version) ?? '0',
    commands: (Array.isArray(body.commands) ? body.commands : []).filter(isObject).map(adaptCommand).map((c) => (codes.size > 0 ? { ...c, fields: withCodes(c.fields, codes) } : c)),
    queries: (Array.isArray(body.queries) ? body.queries : []).filter(isObject).map(adaptQuery),
    records: (Array.isArray(body.records) ? body.records : []).filter(isObject).map(adaptRecordMeta),
    ...(adaptMessages(body.messages) ? { messages: adaptMessages(body.messages) } : {}),
    ...(Array.isArray(body.events)
      ? {
          events: [
            ...body.events.filter(isObject).map((e) => ({
              name: str(e.name) ?? '',
              label: adaptLabel(e.label ?? e.labels, str(e.name) ?? ''),
              ...(str(e.module) ? { module: str(e.module)! } : {}),
              ...(e.partner === true ? { partner: true } : {}),
              ...(isObject(e.schema) ? { schema: e.schema as ContractSchema } : {}),
            })),
            // The kernel's own events have only a label (explain-palette-et E38).
            ...Object.entries(isObject(body.messages) && isObject(body.messages.events) ? body.messages.events : {}).map(([name, label]) => ({
              name,
              label: adaptLabel(label, name),
            })),
          ],
        }
      : {}),
    ...(Array.isArray(body.lookups)
      ? {
          lookups: body.lookups
            .filter(isObject)
            .filter((l) => typeof l.entity === 'string')
            .map((l) => ({ entity: l.entity as string, filters: (Array.isArray(l.filters) ? l.filters : []).filter((f): f is string => typeof f === 'string'), ...(str(l.codesOf) ? { codesOf: str(l.codesOf) } : {}) })),
        }
      : {}),
    ...adaptLimits(body.limits),
    ...(Array.isArray(body.rules) ? { ruleProviders: adaptRuleProviders(body.rules) } : {}),
  };
}

/** The providers of every decision rule slot, flattened (spec price-rules: the line marker's title). */
function adaptRuleProviders(rules: unknown[]): RuleProviderMeta[] {
  return rules.filter(isObject).flatMap((rule) =>
    (Array.isArray(rule.providers) ? rule.providers : [])
      .filter(isObject)
      .filter((p) => typeof p.name === 'string' && p.name !== '')
      .map((p) => ({ slot: str(rule.slot) ?? '', name: p.name as string, label: adaptLabel(p.label ?? p.labels, p.name as string) })),
  );
}

export function adaptError(raw: unknown): TypedError | null {
  if (!isObject(raw) || !str(raw.code)) return null;
  const s = raw.suggestion;
  return {
    code: str(raw.code)!,
    message: str(raw.message) ?? str(raw.detail) ?? str(raw.code)!,
    field: str(raw.field) ?? null,
    rule: str(raw.rule) ?? null,
    suggestion: isObject(s) && str(s.command) ? { command: str(s.command)!, reason: str(s.reason) ?? '' } : null,
    ...(isObject(raw.args) ? { args: stringArgs(raw.args) } : {}),
  };
}

/** A list of typed errors (warnings or refusals) from a wire array; anything else is an empty list. */
function typedErrors(list: unknown): TypedError[] {
  return (Array.isArray(list) ? list : []).map(adaptError).filter((e): e is TypedError => e !== null);
}

/**
 * The warnings of a result body (spec command-warnings section 9): its own top-level `warnings` when it has the member,
 * else every step's in step order (a duplicate answers with the stored ones, the same).
 */
function resultWarnings(body: Json): TypedError[] {
  if (Array.isArray(body.warnings)) return typedErrors(body.warnings);
  return (Array.isArray(body.steps) ? body.steps : []).filter(isObject).flatMap((s) => typedErrors(s.warnings));
}

const decimal = (v: unknown): string => (typeof v === 'string' && v !== '' ? v : isNumber(v) ? numberText(v) : '0');

/** A line of a journal entry, from an answer read in either way (`parseJsonExact`, `parseJsonKept`). */
export function adaptLine(raw: Json): JournalLine {
  // Either debit/credit, or one signed amount (positive = debit).
  let debit = decimal(raw.debit);
  let credit = decimal(raw.credit);
  if (raw.debit === undefined && raw.credit === undefined && raw.amount !== undefined) {
    const amount = decimal(raw.amount);
    if (amount.startsWith('-')) {
      debit = '0';
      credit = amount.slice(1);
    } else {
      debit = amount;
      credit = '0';
    }
  }
  return {
    account: str(raw.account) ?? str(raw.accountNumber) ?? '',
    ...(str(raw.accountName) ? { accountName: str(raw.accountName) } : {}),
    ...(str(raw.description) ? { description: str(raw.description) } : {}),
    debit,
    credit,
    currency: str(raw.currency) ?? '',
  };
}

function adaptNumbers(raw: unknown, simulated: boolean): NumberDrawn[] {
  if (!Array.isArray(raw)) return [];
  return raw.filter(isObject).map((n) => ({
    series: str(n.series) ?? '',
    // The kernel's DrawnNumber is { series, sequence, value }.
    number: str(n.number) ?? str(n.value) ?? String(n.number ?? n.sequence ?? ''),
    preview: typeof n.preview === 'boolean' ? n.preview : simulated,
  }));
}

/**
 * The refusal an execute answer stands for when it says `committed: false` and names no approval (review of #871): the
 * screens show it as any refusal; `localizeError` gives its text in the person's language (`error.notCommitted`).
 */
export const NOT_COMMITTED = { code: 'client.not-committed', message: 'Not done: the server answered that nothing was committed.' } as const;

/** The commands a plan-shaped result ran, each once, in order; empty for any other body. */
export function stepCommands(raw: unknown): string[] {
  const steps = isObject(raw) && Array.isArray(raw.steps) ? raw.steps.filter(isObject) : [];
  return [...new Set(steps.map((s) => str(s.command)).filter((command) => command !== undefined))];
}

/**
 * The server's plan-shaped result { committed, succeeded, steps: [{ events, journalEntries, numbers,
 * errors }], errors } flattened to the single-command shape: events, journal lines and numbers of
 * every step in order. Signed line amounts (debit positive) become debit and credit.
 */
function flattenSteps(body: Json, fallback: CommandResult['status']): Json {
  const steps = (body.steps as unknown[]).filter(isObject);
  const simulated = /^simulate$/i.test(str(body.mode) ?? '') || (body.mode === undefined && fallback === 'simulated');
  const errors = Array.isArray(body.errors) ? body.errors : steps.flatMap((s) => (Array.isArray(s.errors) ? s.errors : []));
  // An executed plan a policy rule held for approval (#812, policy-engine decisions 5, 10): not committed, with the
  // approval it waits for. A simulate's previewed approval is only a preview: the result stays simulated.
  const approvalId = isObject(body.policy) ? str(body.policy.approvalId) : undefined;
  const held = !simulated && body.committed !== true && approvalId !== undefined;
  // An execute answered `committed: false` without an approval to wait for is not done either (review of #871): never
  // reported as committed, it is told as a refusal that says so.
  const notCommitted = !simulated && body.committed === false && approvalId === undefined && errors.length === 0 && body.succeeded !== false;
  const status =
    errors.length > 0 || body.succeeded === false || notCommitted
      ? 'refused'
      : body.committed === true
        ? 'committed'
        : held
          ? 'pending-approval'
          : simulated
            ? 'simulated'
            : fallback;
  return {
    status,
    ...(status === 'pending-approval' ? { approvalId } : {}),
    commandId: str(steps[0]?.commandId) ?? str(body.planId),
    errors: notCommitted ? [NOT_COMMITTED] : errors,
    // A saved master-data version (a customer) publishes no event; list it after the events, as a
    // `record.saved` on the record's stream, so the result can open the record it created or changed.
    events: steps.flatMap((s) => [
      ...(Array.isArray(s.events) ? s.events : []),
      ...(Array.isArray(s.records) ? s.records : [])
        .filter(isObject)
        .map((r) => ({ type: 'record.saved', stream: r.record, data: isObject(r.data) ? r.data : {} })),
    ]),
    journalLines: steps.flatMap((s) =>
      (Array.isArray(s.journalEntries) ? s.journalEntries : []).filter(isObject).flatMap((entry) =>
        (Array.isArray(entry.lines) ? entry.lines : []).filter(isObject).map((line) => ({ currency: entry.currency, ...line })),
      ),
    ),
    numbers: steps
      .flatMap((s) => (Array.isArray(s.numbers) ? s.numbers : []))
      .filter(isObject)
      .map((n) => ({ ...n, preview: status !== 'committed' })),
  };
}

/**
 * A plan's result (POST /simulate, POST /plans; spec operations-web OW55, OW56): the server's CommandResult with its steps
 * kept apart, or a refusal of the whole plan (`{ errors }` or one error). Not succeeded when anything was refused.
 */
export function adaptPlanResult(raw: unknown): PlanOutcome {
  const body = isObject(raw) ? raw : {};
  const typed = (list: unknown) => (Array.isArray(list) ? list : []).map(adaptError).filter((e): e is TypedError => e !== null);
  const steps = (Array.isArray(body.steps) ? body.steps : []).filter(isObject).map((s) => {
    const errors = typed(s.errors);
    return {
      command: str(s.command) ?? str(s.commandName) ?? '',
      commandId: str(s.commandId) ?? '',
      succeeded: s.succeeded !== false && errors.length === 0,
      journalLines: (Array.isArray(s.journalEntries) ? s.journalEntries : [])
        .filter(isObject)
        .flatMap((entry) => (Array.isArray(entry.lines) ? entry.lines : []).filter(isObject).map((line) => adaptLine({ currency: entry.currency, ...line }))),
      errors,
      warnings: typedErrors(s.warnings),
    };
  });
  const errors = [...typed(body.errors), ...(isObject(body.error) ? typed([body.error]) : []), ...(str(body.code) ? typed([body]) : [])];
  const all = errors.length > 0 ? errors : steps.flatMap((s) => s.errors);
  // A plan held for approval names the approval it waits for (#812, policy-engine PE57).
  const approvalId = body.committed !== true && isObject(body.policy) ? str(body.policy.approvalId) : undefined;
  return {
    succeeded: body.succeeded !== false && all.length === 0 && steps.every((s) => s.succeeded),
    committed: body.committed === true,
    ...(approvalId !== undefined ? { approvalId } : {}),
    steps,
    errors: all,
    warnings: Array.isArray(body.warnings) ? typedErrors(body.warnings) : steps.flatMap((s) => s.warnings),
  };
}

/** Adapts a command or simulate response (success or refusal) to a CommandResult. */
export function adaptResult(raw: unknown, fallback: CommandResult['status'], commandId: string): CommandResult {
  const original = isObject(raw) ? raw : {};
  const body = Array.isArray(original.steps) ? flattenSteps(original, fallback) : original;
  const errors = [
    ...(Array.isArray(body.errors) ? body.errors : []),
    ...(isObject(body.error) ? [body.error] : []),
    ...(str(body.code) ? [body] : []),
  ]
    .map(adaptError)
    .filter((e): e is TypedError => e !== null);
  const status: CommandResult['status'] =
    body.status === 'committed' || body.status === 'simulated' || body.status === 'refused' || body.status === 'pending-approval'
      ? body.status
      : errors.length > 0
        ? 'refused'
        : fallback;
  const approvalId = status === 'pending-approval' ? str(body.approvalId) : undefined;
  // An answer from what the server keeps under the id (review 2 of #871): the plan-shaped body says so, a flat one too.
  // Only a commit is kept so: what waits for approval, or was refused, is never a duplicate.
  const duplicate = (status === 'committed' || status === 'simulated') && original.duplicate === true;
  return {
    status,
    ...(approvalId !== undefined ? { approvalId } : {}),
    ...(duplicate ? { duplicate } : {}),
    commandId: str(body.commandId) ?? commandId,
    events: (Array.isArray(body.events) ? body.events : []).filter(isObject).map((e) => ({
      type: str(e.type) ?? '',
      data: isObject(e.data) ? e.data : {},
      ...(streamText(e.stream) ? { stream: streamText(e.stream) } : {}),
    })),
    journalLines: (Array.isArray(body.journalLines) ? body.journalLines : Array.isArray(body.lines) ? body.lines : []).filter(isObject).map(adaptLine),
    numbers: adaptNumbers(body.numbers, status === 'simulated'),
    errors,
    warnings: resultWarnings(original),
  };
}

const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';

/** A wire number (already exact text after parseJsonExact, or a JS number from a plain parse) as a canonical decimal string. */
function exactDecimal(value: unknown, fallback = '0'): string {
  if (typeof value === 'string' && value !== '') return canonicalText(value);
  if (typeof value === 'number' && Number.isFinite(value)) return canonicalText(String(value));
  return fallback;
}

/** "1e2" or "+5" are not expected from the server; keep the text when it is not a plain decimal. */
function canonicalText(text: string): string {
  const m = /^(-?)(\d+)(\.\d+)?$/.exec(text.trim());
  if (!m) return text;
  const whole = m[2]!.replace(/^0+(?=\d)/, '');
  const fraction = m[3] ?? '';
  const zero = /^0+$/.test(whole) && /^\.?0*$/.test(fraction);
  return `${m[1] && !zero ? '-' : ''}${whole}${fraction}`;
}

/** A wire integer (a long sequence) as a digit string, never through a float when the text is exact. */
function integerText(value: unknown): string {
  if (typeof value === 'string' && /^-?\d+$/.test(value.trim())) return value.trim();
  if (typeof value === 'number' && Number.isInteger(value)) return String(value);
  return '0';
}

function smallInteger(value: unknown): number {
  const n = typeof value === 'number' ? value : typeof value === 'string' ? Number(value) : NaN;
  return Number.isFinite(n) ? n : 0;
}

const nullableStr = (v: unknown): string | null => (typeof v === 'string' ? v : null);

/** A stream as "category/key": the wire sends text; an object { category, key } is accepted too. */
function streamText(value: unknown): string {
  if (typeof value === 'string') return value;
  if (isObject(value) && str(value.category) && str(value.key)) return `${str(value.category)}/${str(value.key)}`;
  return '';
}

function adaptActor(raw: unknown): ActorRef | null {
  if (!isObject(raw) || !str(raw.id)) return null;
  const kind = (str(raw.kind) ?? 'person').toLowerCase();
  return { id: str(raw.id)!, kind: kind === 'agent' || kind === 'plugin' || kind === 'system' ? kind : 'person' };
}

function adaptParty(raw: unknown): { kind: string; id: string } | null {
  if (isObject(raw) && str(raw.kind) && str(raw.id)) return { kind: str(raw.kind)!, id: str(raw.id)! };
  return null;
}

/** Values of a record: numbers become canonical decimal strings, nested objects and lines keep their shape. */
function adaptValues(raw: unknown): Record<string, unknown> {
  if (!isObject(raw)) return {};
  const convert = (value: unknown): unknown => {
    if (typeof value === 'number') return exactDecimal(value);
    if (Array.isArray(value)) return value.map(convert);
    if (isObject(value)) return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, convert(v)]));
    return value;
  };
  return convert(raw) as Record<string, unknown>;
}

/**
 * The body of GET /records/{entity}/{id} (`{ id, entity, stream, version, values }`) as RecordData;
 * numbers in `values` become canonical decimal strings.
 */
export function adaptRecord(raw: unknown): RecordData {
  const body = isObject(raw) ? raw : {};
  return {
    id: str(body.id) ?? String(body.id ?? ''),
    entity: str(body.entity) ?? '',
    stream: streamText(body.stream),
    version: smallInteger(body.version),
    values: adaptValues(body.values),
  };
}

function adaptTarget(raw: unknown): ExplainTarget {
  const t = isObject(raw) ? raw : {};
  switch (str(t.kind)) {
    case 'entry':
      return { kind: 'entry', sequence: integerText(t.sequence) };
    case 'line':
      return { kind: 'line', sequence: integerText(t.sequence), line: smallInteger(t.line) };
    case 'document':
      return { kind: 'document', documentNo: str(t.documentNo) ?? '' };
    default: {
      const party = adaptParty(t.party);
      return {
        kind: 'balance',
        ...(str(t.account) ? { account: str(t.account) } : {}),
        ...(party ? { party } : {}),
        ...(str(t.from) ? { from: str(t.from) } : {}),
        ...(str(t.to) ? { to: str(t.to) } : {}),
        ...(t.withoutCostObject === true ? { withoutCostObject: true } : {}),
      };
    }
  }
}

function adaptExplainedLine(raw: Json): ExplainedLine {
  const amount = exactDecimal(raw.amount);
  const negative = amount.startsWith('-');
  return {
    index: smallInteger(raw.index),
    account: str(raw.account) ?? '',
    // The name as the account was when the entry was posted (spec chart-of-accounts A13, A14); absent without one.
    ...(str(raw.accountName) ? { accountName: str(raw.accountName) } : {}),
    amount,
    debit: negative ? '0' : amount,
    credit: negative ? amount.slice(1) : '0',
    currency: str(raw.currency) ?? '',
    description: nullableStr(raw.description),
    party: adaptParty(raw.party),
    facts: (Array.isArray(raw.facts) ? raw.facts : []).filter(isObject).map((f) => ({
      code: str(f.code) ?? '',
      label: str(f.label) ?? str(f.code) ?? '',
      value: typeof f.value === 'number' ? exactDecimal(f.value) : (str(f.value) ?? ''),
      source: f.source === null || f.source === undefined ? null : streamText(f.source) || null,
    })),
  };
}

function adaptTrace(raw: unknown): CommandTrace {
  const c = isObject(raw) ? raw : {};
  return {
    commandId: str(c.commandId) ?? '',
    command: str(c.command) ?? str(c.commandName) ?? '',
    actor: adaptActor(c.actor) ?? { id: '', kind: 'system' },
    onBehalfOf: adaptActor(c.onBehalfOf),
    committedAt: str(c.committedAt) ?? '',
    reason: nullableStr(c.reason),
    sources: (Array.isArray(c.sources) ? c.sources : []).filter(isObject).map((s) => ({
      kind: str(s.kind) ?? '',
      id: str(s.id) ?? '',
      contentHash: nullableStr(s.contentHash),
      label: nullableStr(s.label),
    })),
    streams: (Array.isArray(c.events) ? c.events : [])
      .filter(isObject)
      .map((e) => streamText(e.stream))
      .filter((s) => s !== ''),
    warnings: typedErrors(c.warnings),
  };
}

/**
 * The body of POST /explain (the server's ExplanationResponse, see docs/adr/0005-record-and-explain-ui.md)
 * as an Explanation: decimals as canonical strings, sequences as digit strings, a line's signed amount
 * also split into debit and credit, command events reduced to their streams.
 */
export function adaptExplanation(raw: unknown): Explanation {
  const body = isObject(raw) ? raw : {};
  return {
    target: adaptTarget(body.target),
    amount: exactDecimal(body.amount),
    currency: nullableStr(body.currency),
    entryCount: smallInteger(body.entryCount),
    truncated: body.truncated === true || body.truncated === 'true',
    entries: (Array.isArray(body.entries) ? body.entries : []).filter(isObject).map((e) => ({
      sequence: integerText(e.sequence),
      postingDate: str(e.postingDate) ?? '',
      documentNo: nullableStr(e.documentNo),
      description: nullableStr(e.description),
      amount: exactDecimal(e.amount),
      lines: (Array.isArray(e.lines) ? e.lines : []).filter(isObject).map(adaptExplainedLine),
      command: adaptTrace(e.command),
    })),
  };
}

/** A canonical value text of a field change (the server sends text; a number from a plain parse is kept exact). */
function changeValue(value: unknown): string | null {
  if (value === null || value === undefined) return null;
  if (typeof value === 'number') return exactDecimal(value);
  return typeof value === 'string' ? value : JSON.stringify(value);
}

/**
 * The body of GET /history/{category}/{key} (the server's HistoryResponse) as a RecordHistory; an empty
 * command id (00000000-…) becomes null.
 */
export function adaptHistory(raw: unknown): RecordHistory {
  const body = isObject(raw) ? raw : {};
  return {
    record: streamText(body.record),
    version: smallInteger(body.version),
    changes: (Array.isArray(body.changes) ? body.changes : []).filter(isObject).map((c) => {
      const commandId = str(c.commandId);
      return {
        fromVersion: smallInteger(c.fromVersion),
        toVersion: smallInteger(c.toVersion),
        commandId: commandId && commandId !== EMPTY_GUID ? commandId : null,
        command: nullableStr(c.command) ?? nullableStr(c.commandName),
        actor: adaptActor(c.actor),
        onBehalfOf: adaptActor(c.onBehalfOf),
        reason: nullableStr(c.reason),
        at: str(c.at) ?? '',
        events: (Array.isArray(c.events) ? c.events : []).map((e) => String(e)),
        fields: (Array.isArray(c.fields) ? c.fields : []).filter(isObject).map((f) => ({
          field: str(f.field) ?? '',
          before: changeValue(f.before),
          after: changeValue(f.after),
        })),
        warnings: typedErrors(c.warnings),
      };
    }),
  };
}
