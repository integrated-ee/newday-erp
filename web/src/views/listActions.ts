import type { ApiClient } from '../api/client';
import type { CommandMeta, QueryMeta } from '../contracts/types';
import { withoutInvalidAmounts, type ListParams } from './listParams';
import type { ViewDefinition, ViewListAction } from './viewDefinition';

type Row = Record<string, unknown>;

/** What a list action's prefill reads: the list's filters (as sent) and every row of the list. */
export interface ListActionSource {
  filters: ListParams;
  rows: readonly Row[];
}

const isPlainObject = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null && !Array.isArray(value);

/** True for a value a prefill leaves out: null, missing, an empty object or an empty list. */
const isNothing = (value: unknown): boolean =>
  value === null || value === undefined || (Array.isArray(value) && value.length === 0) || (isPlainObject(value) && Object.keys(value).length === 0);

/** An object of specs resolved member by member, the members that come out as nothing left out. */
function resolveObject(spec: Record<string, unknown>, resolve: (value: unknown) => unknown): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const [name, member] of Object.entries(spec)) {
    const value = resolve(member);
    if (!isNothing(value)) out[name] = value;
  }
  return out;
}

/** `{ "$each": source, "map": {...} }` over `items`: one object per item, each member read from that item. */
function each(items: unknown, map: unknown): unknown[] {
  if (!Array.isArray(items) || !isPlainObject(map)) return [];
  return items.filter(isPlainObject).map((item) => resolveObject(map, (spec) => fromRow(spec, item)));
}

/** A spec inside an `$each` map: `$.{member}` of the row, a nested `$each`, an object of specs, or a literal. */
function fromRow(spec: unknown, row: Row): unknown {
  if (typeof spec === 'string' && spec.startsWith('$.')) return row[spec.slice(2)];
  if (isPlainObject(spec)) {
    if (typeof spec.$each === 'string') return each(spec.$each.startsWith('$.') ? row[spec.$each.slice(2)] : undefined, spec.map);
    return resolveObject(spec, (member) => fromRow(member, row));
  }
  return spec;
}

/** A top-level spec: `$filter.`, `$filterList.`, `$first.`, `{ $each: "$rows" }`, an object of specs, or a literal. */
function fromList(spec: unknown, source: ListActionSource): unknown {
  if (typeof spec === 'string') {
    if (spec.startsWith('$filter.')) return source.filters[spec.slice('$filter.'.length)] || undefined;
    if (spec.startsWith('$filterList.')) {
      const text = source.filters[spec.slice('$filterList.'.length)] ?? '';
      return text.split(',').map((part) => part.trim()).filter((part) => part !== '');
    }
    if (spec.startsWith('$first.')) return source.rows[0]?.[spec.slice('$first.'.length)];
    return spec;
  }
  if (isPlainObject(spec)) {
    if (spec.$each === '$rows') return each(source.rows, spec.map);
    return resolveObject(spec, (member) => fromList(member, source));
  }
  return spec;
}

/**
 * The starting values of a list action's form (Web.md "List actions"): each prefill member resolved against the list's
 * filters and rows; members that resolve to nothing (null, missing, an empty object or list) are left out, so the form
 * keeps its own empty value or default for them.
 */
export function listActionPrefill(action: ViewListAction, source: ListActionSource): Record<string, unknown> {
  return resolveObject(action.prefill, (spec) => fromList(spec, source));
}

/** The list actions of a grid view the session may run: the command exists and is permitted. */
export function offeredListActions(view: ViewDefinition, commands: readonly CommandMeta[], permitted?: (command: string) => boolean): ViewListAction[] {
  return (view.listActions ?? []).filter((a) => commands.some((c) => c.name === a.command) && (!permitted || permitted(a.command)));
}

/**
 * Every row of the list as the grid reads it (the same search, sort and filters), page by page until the server gives
 * no next page: a list action prefills from all of them, not only the rows loaded on screen.
 */
export async function readEveryRow(client: ApiClient, query: QueryMeta, view: ViewDefinition, companyId: string, params: ListParams): Promise<Row[]> {
  const filters = withoutInvalidAmounts(params, query, view);
  const filter = Object.keys(filters).length > 0 ? { ...filters } : undefined;
  const rows: Row[] = [];
  let after: string | undefined;
  for (;;) {
    const page = await client.queryPage(query.name, companyId, filter, after);
    rows.push(...page.rows);
    if (!page.nextAfter) return rows;
    after = page.nextAfter;
  }
}
