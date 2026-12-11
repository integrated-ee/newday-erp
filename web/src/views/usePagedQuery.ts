import { useCallback, useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../api/client';
import { ApiError } from '../api/http';

type Rows = Record<string, unknown>[];

/** A list query read page by page: the rows loaded so far, in the server's order, and how to load the next page. */
export interface PagedQuery {
  /** The rows loaded so far; null while the first page loads, and after a first page failed. */
  rows: Rows | null;
  /** True when a page could not be loaded. */
  failed: boolean;
  /** Loads and appends the next page; null after the last page (spec slice-1-hardening H14). */
  more: (() => void) | null;
  /** True while the next page loads. */
  loadingMore: boolean;
  /** Optional query-level summary returned by the server (#538). */
  summary: Record<string, unknown> | null;
}

/**
 * Reads the first page of `name` (with `filter`) and, on `more()`, the next one with `after` = the cursor
 * the server gave (X-Next-After). Rows are appended in the server's order and never re-sorted, so a list
 * reaches every row however long it is. A page is requested once even if `more()` is called again meanwhile.
 * A request that a newer filter supersedes (or the list closing) is aborted (spec list-usability LU65). A next page the
 * server refuses with `query.invalid-paging` (its cursor's row left the list meanwhile, list-usability-2 review m4)
 * reloads the list from its first page instead of failing.
 */
export function usePagedQuery(client: ApiClient, name: string, companyId: string, filter?: Record<string, string>, enabled = true): PagedQuery {
  const [rows, setRows] = useState<Rows | null>(null);
  const [failed, setFailed] = useState(false);
  const [next, setNext] = useState<string | null>(null);
  const [summary, setSummary] = useState<Record<string, unknown> | null>(null);
  const [loadingMore, setLoadingMore] = useState(false);
  // Bumped to read the list again from its first page.
  const [reload, setReload] = useState(0);
  // The cursor being loaded, and a generation that drops answers of an earlier query.
  const pending = useRef<string | null>(null);
  const generation = useRef(0);
  // Aborts every request of the current query when a newer one supersedes it.
  const controller = useRef<AbortController | null>(null);
  const filterKey = JSON.stringify(filter ?? {});
  // The list whose rows are shown: a new search or filter of the same list keeps them until its answer replaces them
  // (spec list-usability LU54), so the headers and the search box stay put; another list starts empty.
  const shown = useRef<string | null>(null);

  useEffect(() => {
    if (!enabled) {
      // Nothing is read until the list's required filters are filled in (spec list-usability-2 LV81).
      ++generation.current;
      shown.current = null;
      setRows(null);
      setFailed(false);
      setNext(null);
      setSummary(null);
      setLoadingMore(false);
      pending.current = null;
      return;
    }

    const current = ++generation.current;
    const abort = new AbortController();
    controller.current = abort;
    const parsedFilter = JSON.parse(filterKey) as Record<string, string>;
    const list = JSON.stringify([name, companyId]);
    if (shown.current !== list) {
      shown.current = list;
      setRows(null);
      setSummary(null);
    }
    setFailed(false);
    setNext(null);
    setLoadingMore(false);
    pending.current = null;
    client.queryPage(name, companyId, Object.keys(parsedFilter).length > 0 ? parsedFilter : undefined, undefined, abort.signal).then(
      (page) => {
        if (current !== generation.current) return;
        setRows(page.rows);
        setNext(page.nextAfter);
        setSummary(page.summary ?? null);
      },
      () => {
        if (current !== generation.current) return;
        // The old rows never show under the new search or filters (LU68).
        setRows(null);
        setSummary(null);
        setFailed(true);
      },
    );
    return () => {
      generation.current++;
      abort.abort();
    };
  }, [client, name, companyId, filterKey, reload, enabled]);

  const loadMore = useCallback(() => {
    if (next === null || pending.current === next) return;
    const current = generation.current;
    const cursor = next;
    pending.current = cursor;
    setLoadingMore(true);
    const parsedFilter = JSON.parse(filterKey) as Record<string, string>;
    client.queryPage(name, companyId, Object.keys(parsedFilter).length > 0 ? parsedFilter : undefined, cursor, controller.current?.signal).then(
      (page) => {
        if (current !== generation.current) return;
        setRows((loaded) => [...(loaded ?? []), ...page.rows]);
        setNext(page.nextAfter);
        // A retry that worked clears the earlier failure (review minor 7).
        setFailed(false);
        setLoadingMore(false);
        pending.current = null;
      },
      (error: unknown) => {
        if (current !== generation.current) return;
        setLoadingMore(false);
        pending.current = null;
        if (error instanceof ApiError && error.code === 'query.invalid-paging') {
          // The rows shown stay until the first page's answer replaces them.
          setReload((n) => n + 1);
          return;
        }

        setFailed(true);
      },
    );
  }, [client, name, companyId, filterKey, next]);

  return { rows, failed, more: next === null ? null : loadMore, loadingMore, summary };
}
