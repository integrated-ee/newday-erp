import type { QueryMeta } from '../contracts/types';
import type { ViewDefinition } from './viewDefinition';

/**
 * The state of a list as its address holds it (spec list-usability LU59, LU60): `q` (the search), `sort` (`name` or
 * `-name`; absent for the query's default order) and the view's filters by parameter name (`status`,
 * `postingDateFrom`, `postingDateTo`). Empty values are never kept. The same names are the `/queries` parameters.
 */
export type ListParams = Readonly<Record<string, string>>;

/** A `sort` parameter: a column name with an optional leading `-` (the server's `QuerySort.Parse`). */
const SORT = /^-?[A-Za-z][A-Za-z0-9]*$/;

/** True for a real calendar date written `yyyy-MM-dd` (2026-02-30 is not one). */
export function isIsoDate(text: string): boolean {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(text);
  if (!match) {
    return false;
  }

  const [year, month, day] = [Number(match[1]), Number(match[2]), Number(match[3])];
  const date = new Date(Date.UTC(year, month - 1, day));
  return date.getUTCFullYear() === year && date.getUTCMonth() === month - 1 && date.getUTCDate() === day;
}

/**
 * A filter of a grid view that its query takes: an equality filter on an option column or on a yes/no column, a date
 * range (LU53, LU61; list-usability-2 LV53, LV57), or an amount range on a number or money column (spec bank-web model
 * "Amount ranges": two number boxes, sent as invariant decimal text), or an equality filter whose query names its lookup:
 * a picker over that lookup (spec filter-pickers section 4; `lookup` is the lookup's entity).
 */
export interface ListFilter {
  field: string;
  kind: 'options' | 'boolean' | 'date' | 'range' | 'amount' | 'reference';
  /** For a `reference` filter: the lookup entity it picks from, e.g. `customer` (the query's `filterLookups`). */
  lookup?: string;
}

/** True for an amount as the server takes it in an amount range: invariant decimal text (`-12.40`). */
export function isInvariantDecimal(text: string): boolean {
  return /^-?\d+(\.\d+)?$/.test(text);
}

/** True when the column holds an amount (money, a decimal or a whole number): its range is two number boxes. */
function isAmountColumn(query: QueryMeta, field: string): boolean {
  const type = query.columns.find((c) => c.name === field)?.type;
  return type === 'money' || type === 'decimal' || type === 'integer';
}

/** The values a yes/no filter takes, exactly (list-usability-2 LV5, LV58). */
export const YES_NO_VALUES: readonly string[] = ['true', 'false'];

/** The option values of a column, or undefined when it has none. */
function optionValues(query: QueryMeta, field: string): string[] | undefined {
  return query.columns.find((c) => c.name === field)?.options?.map((o) => o.value);
}

/** True when the column is yes/no (`boolean`). */
export function isYesNoColumn(query: QueryMeta, field: string): boolean {
  return query.columns.find((c) => c.name === field)?.type === 'boolean';
}

/** True when the column is a single calendar date (`date`, list-usability-2 §6, #544). */
export function isDateColumn(query: QueryMeta, field: string): boolean {
  return query.columns.find((c) => c.name === field)?.type === 'date';
}

/** The filters of a grid view that its query takes, in the view's order; anything else is left out. */
export function viewFilters(query: QueryMeta, view?: ViewDefinition): ListFilter[] {
  const result: ListFilter[] = [];
  for (const filter of Array.isArray(view?.filters) ? view.filters : []) {
    const field = filter?.field;
    if (typeof field !== 'string' || result.some((f) => f.field === field)) {
      continue;
    }

    const lookup = (query.filters ?? []).includes(field) ? query.filterLookups?.[field] : undefined;
    if ((query.ranges ?? []).includes(field)) {
      result.push({ field, kind: isAmountColumn(query, field) ? 'amount' : 'range' });
    } else if (lookup) {
      // A picker over the lookup the query names for the filter (spec filter-pickers section 4).
      result.push({ field, kind: 'reference', lookup });
    } else if ((query.filters ?? []).includes(field) && (optionValues(query, field)?.length ?? 0) > 0) {
      result.push({ field, kind: 'options' });
    } else if ((query.filters ?? []).includes(field) && isYesNoColumn(query, field)) {
      result.push({ field, kind: 'boolean' });
    } else if ((query.filters ?? []).includes(field) && isDateColumn(query, field)) {
      result.push({ field, kind: 'date' });
    }
  }

  return result;
}

/** True when the list (its query) has a search box (LU50). */
export function isSearchable(query: QueryMeta): boolean {
  return (query.search?.length ?? 0) > 0;
}

/**
 * The parameters of the address that the list takes: `q` when the query searches, a `sort` the query can do (not its
 * default), an equality filter of the view whose value is one of the column's options (a yes/no filter: `true` or
 * `false`), a reference filter of the view with any non-blank value, trimmed (an id: the server decides whether it is
 * one; spec filter-pickers FP41), and a range of the view as
 * `{field}From` / `{field}To` with an ISO date. Anything else is dropped, so it is never sent (LU60).
 */
export function listParamsFromSearch(search: string | URLSearchParams, query: QueryMeta, view?: ViewDefinition): ListParams {
  const source = typeof search === 'string' ? new URLSearchParams(search) : search;
  const params: Record<string, string> = {};

  const q = source.get('q')?.trim();
  if (q && isSearchable(query)) {
    params.q = q;
  }

  const sort = source.get('sort');
  if (sort && SORT.test(sort) && (query.sortable ?? []).includes(sort.replace(/^-/, '')) && sort !== query.defaultSort) {
    params.sort = sort;
  }

  for (const filter of viewFilters(query, view)) {
    if (filter.kind === 'options' || filter.kind === 'boolean') {
      const value = source.get(filter.field);
      const values = filter.kind === 'boolean' ? YES_NO_VALUES : optionValues(query, filter.field);
      if (value && values?.includes(value)) {
        params[filter.field] = value;
      }
    } else if (filter.kind === 'reference') {
      const value = source.get(filter.field)?.trim();
      if (value) {
        params[filter.field] = value;
      }
    } else if (filter.kind === 'date') {
      const value = source.get(filter.field);
      if (value && isIsoDate(value)) {
        params[filter.field] = value;
      }
    } else {
      // A date range takes ISO dates, an amount range invariant decimals; anything else is dropped (LU60).
      const valid = filter.kind === 'amount' ? isInvariantDecimal : isIsoDate;
      for (const name of [`${filter.field}From`, `${filter.field}To`]) {
        const value = source.get(name);
        if (value && valid(value)) {
          params[name] = value;
        }
      }
    }
  }

  return params;
}

/** The address's search text for the parameters (`?` not included): `q`, then `sort`, then the filters; empty values left out. */
export function listParamsToSearch(params: ListParams): string {
  const out = new URLSearchParams();
  const keys = Object.keys(params);
  const ordered = [...keys.filter((k) => k === 'q'), ...keys.filter((k) => k === 'sort'), ...keys.filter((k) => k !== 'q' && k !== 'sort')];
  for (const key of ordered) {
    const value = params[key];
    if (value) {
      out.append(key, value);
    }
  }

  return out.toString();
}

/**
 * The parameters without the ends of an amount range that are no number (bank-web BW53: a value from the address that is
 * no number is never sent).
 */
export function withoutInvalidAmounts(params: ListParams, query: QueryMeta, view?: ViewDefinition): ListParams {
  const amounts = viewFilters(query, view).filter((f) => f.kind === 'amount');
  if (amounts.length === 0) return params;
  const drop = new Set(amounts.flatMap((f) => [`${f.field}From`, `${f.field}To`]).filter((name) => params[name] !== undefined && !isInvariantDecimal(params[name]!)));
  return drop.size === 0 ? params : Object.fromEntries(Object.entries(params).filter(([key]) => !drop.has(key)));
}

/** True when the parameters search or filter (not only sort): an empty answer then says nothing matches (LU55). */
export function hasSearchOrFilter(params: ListParams): boolean {
  return Object.entries(params).some(([key, value]) => key !== 'sort' && value !== '');
}

/** The parameters without the search and filters, keeping the sort (LU55 *Clear filters*). */
export function clearSearchAndFilters(params: ListParams): ListParams {
  return params.sort ? { sort: params.sort } : {};
}
