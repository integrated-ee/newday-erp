import type { CommandMeta, FieldMeta } from '../contracts/types';
import type { ViewDefinition, ViewFieldHint } from './viewDefinition';

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);

/** One field with a hint applied, or the same field when the hint does not fit it. */
function hinted(field: FieldMeta, hint: ViewFieldHint, command: CommandMeta): FieldMeta {
  if (typeof hint.lookup === 'string' && hint.lookup !== '' && field.type === 'text') {
    return { ...field, type: 'reference', reference: { entity: hint.lookup } };
  }
  if (typeof hint.lookup === 'string' && hint.lookup !== '' && field.type === 'integer') {
    // A line-number picker (production-web.md mechanism 6): the option's id is the integer as text, sent as a number.
    return { ...field, type: 'reference', reference: { entity: hint.lookup }, lookupInteger: true };
  }
  const currency = hint.currencyField;
  if (typeof currency === 'string' && field.type === 'decimal' && command.fields.some((f) => f.name === currency && f.type === 'text')) {
    // Money shows at least two decimals and never rounds what was typed; the decimal's scale is its precision.
    const { scale: _scale, ...rest } = field;
    return { ...rest, type: 'money', currencyField: currency };
  }
  return field;
}

/**
 * The command as a designed view shows it: each `fieldHints` entry applied to its field.
 * - `lookup` on a `text` field → type `reference` with `reference.entity` = the lookup entity (its
 *   value is a lookup option in the form; only the id is sent, as the text the contract expects); on an `integer`
 *   field the same with `lookupInteger` (the id is sent as a JSON number, production-web.md mechanism 6).
 * - `currencyField` on a `decimal` field → type `money` with that `currencyField`, without the
 *   decimal's `scale` (money shows at least 2 decimals and never rounds what was typed).
 * Paths are `name` for top-level fields and `lines[].name` for fields of a lines field. Hints whose
 * path or field type does not fit are ignored here (validateView reports them). Returns the command
 * unchanged (same object) when the view has no hints. Pure; never mutates its inputs.
 */
export function applyFieldHints(command: CommandMeta, view: ViewDefinition | undefined): CommandMeta {
  const hints = view?.fieldHints;
  if (!isObject(hints) || Object.keys(hints).length === 0) return command;
  const hintFor = (path: string): ViewFieldHint | undefined => {
    const hint = (hints as Record<string, unknown>)[path];
    return isObject(hint) ? (hint as ViewFieldHint) : undefined;
  };
  const fields = command.fields.map((field) => {
    let next = field;
    const own = hintFor(field.name);
    if (own) next = hinted(next, own, command);
    if (field.type === 'lines' && field.fields) {
      const children = field.fields.map((child) => {
        const hint = hintFor(`${field.name}[].${child.name}`);
        return hint ? hinted(child, hint, command) : child;
      });
      if (children.some((c, i) => c !== field.fields![i])) next = { ...next, fields: children };
    }
    return next;
  });
  return fields.some((f, i) => f !== command.fields[i]) ? { ...command, fields } : command;
}
