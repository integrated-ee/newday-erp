/**
 * A picker's filters resolved from the form (spec ui-polish U37, U38): either the filters to send (none when the field
 * has no `lookupFilter`) or the first top-level field, in the filter's order, that must be filled in first.
 */
export type ResolvedLookupFilter = { filters: Record<string, string> | undefined } | { missing: string };

/**
 * Resolves a `lookupFilter` hint against the form's values: `$field` takes that field's value (a picked option's `id`,
 * a text as it is, a number as text); any other value is a literal. A `$field` that is empty (missing, null, blank text,
 * an option without an id) gives `{ missing: field }`.
 */
export function resolveLookupFilter(filter: Record<string, string> | undefined, values: Record<string, unknown>): ResolvedLookupFilter {
  const entries = Object.entries(filter ?? {});
  if (entries.length === 0) return { filters: undefined };
  const filters: Record<string, string> = {};
  for (const [name, source] of entries) {
    if (!source.startsWith('$')) {
      filters[name] = source;
      continue;
    }
    const field = source.slice(1);
    const value = fieldValue(values[field]);
    if (value === null) return { missing: field };
    filters[name] = value;
  }
  return { filters };
}

/** A form value as a filter value: a picked option's id, a text as it is, a number as text; null when empty. */
function fieldValue(value: unknown): string | null {
  if (typeof value === 'string') return value.trim() === '' ? null : value;
  if (typeof value === 'number' || typeof value === 'bigint') return String(value);
  if (value && typeof value === 'object' && 'id' in value) {
    const id = (value as { id: unknown }).id;
    return typeof id === 'string' && id.trim() !== '' ? id : typeof id === 'number' ? String(id) : null;
  }
  return null;
}
