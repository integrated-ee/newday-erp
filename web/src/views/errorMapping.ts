import type { TypedError } from '../contracts/types';
import type { FieldErrorMap } from './errors';
import type { FormLayout } from './layout';

const camel = (segment: string) => (segment.length === 0 ? segment : segment[0]!.toLowerCase() + segment.slice(1));

/**
 * Normalizes a server field path to the form's path syntax: camelCase segments, `[n]` indexes,
 * no leading `$.` or `/`. Examples: `Name` → `name`, `$.Lines[1].Quantity` → `lines[1].quantity`,
 * `lines.1.quantity` → `lines[1].quantity`, `/lines/1/quantity` → `lines[1].quantity`.
 */
export function normalizeFieldPath(path: string): string {
  let rest = path.trim();
  if (rest.startsWith('$')) rest = rest.slice(1);
  rest = rest.replace(/^[./]+/, '');
  const segments = rest
    .replace(/\[(\d+)\]/g, '.$1')
    .split(/[./]/)
    .filter((s) => s.length > 0);
  let out = '';
  for (const segment of segments) {
    if (/^\d+$/.test(segment)) out += `[${Number(segment)}]`;
    else out += (out ? '.' : '') + camel(segment);
  }
  return out;
}

/** Places typed errors on the form's fields (U7); see `FieldErrorMap`. */
export function mapErrorsToFields(errors: readonly TypedError[], layout: FormLayout): FieldErrorMap {
  const items = new Map(layout.sections.flatMap((s) => s.items).map((i) => [i.path, i]));
  const byPath: Record<string, TypedError[]> = {};
  const unplaced: TypedError[] = [];

  for (const error of errors) {
    const path = error.field ? normalizeFieldPath(error.field) : '';
    const root = path.split(/[.[]/)[0] ?? '';
    // A company's custom field is placed under its whole path (`custom.credit_limit`, spec slice-4/custom-fields CF57).
    const item = items.get(path) ?? items.get(root);
    // An error on one pick of a multi-picker (`countedBy[1]`) is shown on the picker.
    if (item !== undefined && item.field.multiple && path.startsWith(`${item.path}[`)) {
      (byPath[item.path] ??= []).push(error);
      continue;
    }
    const placed = item !== undefined && (path === item.path || (item.field.type === 'lines' && /^[^.[]+\[\d+\]/.test(path)));
    if (placed) (byPath[path] ??= []).push(error);
    else unplaced.push(error);
  }
  return { byPath, unplaced };
}
