import type { CommandMeta, FieldMeta } from '../contracts/types';
import type { LookupOption } from '../widgets/types';

/** Form state of one record (the command, or one line): field name → value. */
export type FormValues = Record<string, unknown>;

/** Key of a line row that is UI state only (stable React key); never sent. */
export const ROW_KEY = '__key';

/**
 * Keys of a line row holding what was typed in the Debit and Credit cells of a `debitCredit` amount (spec
 * general-journal-ui §3, views/debitCredit.ts); UI state only, never sent: the amount field carries debit − credit.
 */
export const DEBIT_KEY = '__debit';
export const CREDIT_KEY = '__credit';

/** Keys of a line row that are never sent. */
const UI_KEYS = new Set([ROW_KEY, DEBIT_KEY, CREDIT_KEY]);

let rowCounter = 0;
export const newRowKey = () => `row-${++rowCounter}`;

/** A random UUID for command ids. */
export function newId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID();
  // Fallback for very old browsers: RFC 4122 v4 from getRandomValues.
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 0x0f) | 0x40;
  bytes[8] = (bytes[8]! & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/** The empty value of a field: [] or one empty line for lines, null for references, "" otherwise. */
export function emptyValue(field: FieldMeta): unknown {
  if (field.type === 'lines') return field.required ? [emptyLine(field)] : [];
  if (field.type === 'reference') return field.multiple ? [] : null;
  // Date lists and check box groups hold arrays (production-web.md mechanism 1); a text list is typed text.
  if (field.type === 'date-list' || (field.type === 'enum' && field.multiple)) return [];
  return '';
}

export function emptyLine(field: FieldMeta): FormValues {
  const line: FormValues = { [ROW_KEY]: newRowKey() };
  for (const child of field.fields ?? []) line[child.name] = emptyValue(child);
  return line;
}

/** Initial form values: empty values for every non-id field, then the given ones. */
export function initialValues(command: CommandMeta, given: FormValues = {}): FormValues {
  const values: FormValues = {};
  for (const field of command.fields) {
    if (field.type === 'id') continue;
    values[field.name] = emptyValue(field);
  }
  for (const [name, value] of Object.entries(given)) {
    const field = command.fields.find((f) => f.name === name);
    // A prefilled object fills its `{object}.{member}` fields by member name (production-web.md mechanism 2).
    if (!field && value && typeof value === 'object' && !Array.isArray(value) && command.fields.some((f) => f.name.startsWith(`${name}.`))) {
      for (const [member, memberValue] of Object.entries(value as Record<string, unknown>)) {
        const target = command.fields.find((f) => f.name === `${name}.${member}`);
        if (!target) continue;
        // A link custom field's value is the linked record's id: it shows as a reference labelled with the id (spec
        // sales-invoice-drafts, Contracts), as a record action's plain value of a reference field does.
        values[`${name}.${member}`] =
          memberValue === null || memberValue === undefined
            ? ''
            : target.type === 'reference' && typeof memberValue !== 'object'
              ? { id: String(memberValue), label: String(memberValue) }
              : memberValue;
      }
      continue;
    }
    values[name] =
      field?.type === 'lines' && Array.isArray(value) ? value.map((line) => ({ [ROW_KEY]: newRowKey(), ...(line as FormValues) })) : value;
  }
  return values;
}

/** A picked lookup option's id (what the contract carries), or the value as it is. */
const referenceId = (value: unknown): unknown => (value && typeof value === 'object' ? (value as LookupOption).id : (value ?? null));

/**
 * A record's own reference as `$self` prefills it (records/recordModel.ts `prefillFor`): exactly `{ id, label }`, both
 * text, and nothing else. Any other object a text field holds (a labels map that has an "id" language, say) is no
 * reference and is sent as it is.
 */
const isRecordReference = (value: unknown): value is LookupOption => {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return false;
  const keys = Object.keys(value).sort();
  const v = value as Record<string, unknown>;
  return keys.length === 2 && keys[0] === 'id' && keys[1] === 'label' && typeof v['id'] === 'string' && typeof v['label'] === 'string';
};

/** A top-level value as compared for "unchanged": a reference by its id, empty text, null and undefined alike. */
const comparable = (value: unknown): unknown => {
  const v = referenceId(value);
  return v === '' || v === undefined ? null : v;
};

/**
 * What a form opened with, as `buildPayload` compares against (its `initial`): the start values without the lists the
 * caller did not give. A list left out of it was empty when the form opened (a blank Ctrl+K "Change project" shows its
 * grids without a line, or with blank lines only), so it is left out of the payload while it stays empty (#360, #391).
 * A list the caller gave is kept, also an empty one (a record's Edit prefills an empty billing plan as []).
 */
export function openingValues(command: CommandMeta, start: FormValues, given: FormValues | undefined): FormValues {
  const opening = { ...start };
  for (const field of command.fields) {
    if (field.type === 'lines' && !(given && Array.isArray(given[field.name]))) delete opening[field.name];
  }
  return opening;
}

/**
 * The rows of the lists a form opened with from its caller (`openingValues`), by list and row key. In a form prefilled
 * from a record, a cell of such a row that still holds the record's value counts as filled, also when it is empty (a
 * budget line stored with an empty description, #360 item 3): the record holds it so, it is no half-typed line
 * (FormRenderer's required check, `prefilledFromRecord`).
 */
export function givenRows(command: CommandMeta, opening: FormValues): ReadonlyMap<string, ReadonlyMap<unknown, FormValues>> {
  const rows = new Map<string, ReadonlyMap<unknown, FormValues>>();
  for (const field of command.fields) {
    const lines = opening[field.name];
    if (field.type === 'lines' && Array.isArray(lines)) rows.set(field.name, new Map((lines as FormValues[]).map((line) => [line[ROW_KEY], line])));
  }
  return rows;
}

/**
 * The payload sent to the API: values without UI-only keys (a row's key, typed debit and credit), plus the client-generated ids. A `nullClears`
 * field (left out keeps, null clears) that is empty and was empty when the form opened (`initial`) is left out,
 * so a form opened blank (Ctrl+K "Change customer") never clears what it did not show. Emptied it goes out as
 * null and clears; a value (changed or prefilled) goes out as it is, guarded by the expected version.
 * An optional list is treated the same way (#360, #391): one the form did not open with (`initial` has no list for it;
 * see `openingValues`) that is still empty is left out, so a blank Ctrl+K "Change project" keeps the stored lists (a
 * given list replaces the stored one). A list the form opened with is sent, emptied as [] (the person removed its
 * lines); a required list always is, so the server names it when it is empty.
 */
export function buildPayload(command: CommandMeta, values: FormValues, ids: Record<string, string>, initial?: FormValues): FormValues {
  const payload: FormValues = {};
  // The fields holding the currency of the command's money ([Money("currency")] on the record).
  const currencyFields = new Set(
    command.fields.flatMap((f) => (f.type === 'lines' ? (f.fields ?? []) : [f])).flatMap((f) => (f.type === 'money' && f.currencyField ? [f.currencyField] : [])),
  );
  for (const field of command.fields) {
    if (field.type === 'id') {
      payload[field.name] = ids[field.name] ?? newId();
      continue;
    }
    const value = values[field.name];
    if (field.nullClears && initial && comparable(value) === null && comparable(initial[field.name]) === null) continue;
    if (field.type === 'lines' && !field.required && initial && !Array.isArray(initial[field.name]) && (!Array.isArray(value) || value.length === 0)) continue;
    if (field.type === 'lines') {
      const children = new Map((field.fields ?? []).map((f) => [f.name, f]));
      payload[field.name] = Array.isArray(value)
        ? value.map((line) =>
            Object.fromEntries(
              Object.entries(line as FormValues)
                .filter(([k]) => !UI_KEYS.has(k))
                // An optional yes/no left empty on a line is left out, so the contract's default applies (JSON null is
                // neither yes nor no; e.g. an application's writeOffRemainder, spec fx-payments-write-off FX30).
                .filter(([k, v]) => !(children.get(k)?.type === 'boolean' && !children.get(k)?.required && (v === '' || v === null || v === undefined)))
                // A hidden cell left empty (an order line's priceRule, which the server sets: spec price-rules decision 10)
                // is left out: the form adds nothing new to the wire.
                .filter(([k, v]) => !(children.get(k)?.hints?.hidden && (v === '' || v === null || v === undefined)))
                .map(([k, v]) => [k, children.get(k)?.type === 'reference' ? referenceId(v) : v]),
            ),
          )
        : [];
    } else if (field.type === 'boolean' && !field.required && (value === '' || value === null || value === undefined)) {
      // An optional yes/no nobody chose is left out, so the contract's default applies (a create's `false`) or a change
      // keeps what is stored: "" is not a boolean, and JSON null is neither yes nor no (spec recurring-journal-ui RJ42).
      // An emptied `nullClears` one (left out above when it was empty on opening too) still goes out as null and clears.
      if (field.nullClears) payload[field.name] = null;
    } else if (field.type === 'reference' && field.multiple) {
      // Several picked records go out as an array of their ids.
      payload[field.name] = (Array.isArray(value) ? value : value === null || value === undefined || value === '' ? [] : [value]).map(referenceId);
    } else if (field.type === 'reference') {
      payload[field.name] = referenceId(value);
    } else if (field.type === 'text' && !field.custom && isRecordReference(value)) {
      // A record's own reference prefilled into a text field (`$self`, e.g. an inbox item's itemId) shows its label
      // and is sent as its id, the text the contract expects.
      payload[field.name] = value.id;
    } else if (field.type === 'date' && !field.required && (value === '' || value === undefined)) {
      // An optional date left empty is decided by the server (a due date from payment terms, #238).
      payload[field.name] = null;
    } else if (currencyFields.has(field.name) && !field.required && (value === '' || value === undefined)) {
      // An optional currency left empty is not a currency code: null, which the contract reads as the base currency on
      // a create and as "keep the stored currency" on a change (spec ui-hints UH28).
      payload[field.name] = null;
    } else {
      payload[field.name] = value;
    }
  }
  return payload;
}
