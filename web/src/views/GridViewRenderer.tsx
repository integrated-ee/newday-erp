import { useEffect, useId, useMemo, useRef, useState } from 'react';
import type { ExplainTarget, QueryMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { LazyExplainPanel } from '../records/lazy';
import { formatAmount } from '../records/ExplainableAmount';
import { displayRows, fieldColumns } from '../records/gridColumns';
import { withReversalDifferenceMarkers } from '../records/ReversalDifferenceMarker';
import { DateWidget, Grid, NumberWidget } from '../widgets';
import type { GridSort } from '../widgets';
import { layoutGrid } from './layout';
import { clearSearchAndFilters, hasSearchOrFilter, isSearchable, viewFilters, withoutInvalidAmounts, type ListFilter, type ListParams } from './listParams';
import type { GridViewRendererProps } from './rendererTypes';
import { MultiReferenceFilter, ReferenceFilter } from './ReferenceFilter';
import { ShowMore } from './ShowMore';
import { usePagedQuery } from './usePagedQuery';
import { validateView } from './viewDefinition';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/** The pause after the last key before a search is sent (spec list-usability open question 8). */
const SEARCH_DELAY_MS = 250;

/** The order the list shows: the parameter's, else the query's default (LU51). */
function sortOf(params: ListParams, query: QueryMeta): GridSort | undefined {
  const text = params.sort ?? query.defaultSort;
  if (!text) return undefined;
  return text.startsWith('-') ? { key: text.slice(1), direction: 'descending' } : { key: text, direction: 'ascending' };
}

/** The parameters without empty values. */
function clean(params: Record<string, string | undefined>): ListParams {
  return Object.fromEntries(Object.entries(params).filter((e): e is [string, string] => typeof e[1] === 'string' && e[1] !== ''));
}

interface WipReconciliationAccountSummary {
  account: string;
  accountBalance: string | number;
  referencedLedgerWip: string | number;
  unreferencedDifference: string | number;
}

interface WipReconciliationSummary {
  accountBalance: string | number;
  referencedLedgerWip: string | number;
  unreferencedDifference: string | number;
  accounts: WipReconciliationAccountSummary[];
}

function isWipReconciliationSummary(v: Record<string, unknown>): v is Record<string, unknown> & WipReconciliationSummary {
  return (
    (typeof v.accountBalance === 'string' || typeof v.accountBalance === 'number') &&
    (typeof v.referencedLedgerWip === 'string' || typeof v.referencedLedgerWip === 'number') &&
    (typeof v.unreferencedDifference === 'string' || typeof v.unreferencedDifference === 'number') &&
    Array.isArray(v.accounts)
  );
}

/**
 * Renders a grid view: the query's rows in the view's columns, with the search box, the sortable headers and the view's
 * filters the query offers (spec list-usability LU50-LU60). The server answers every search, sort and filter; the rows
 * are never filtered or sorted here. Explain-hinted amounts open the explain panel.
 */
export function GridViewRenderer({ query, view, client, companyId, currency: baseCurrency, onOpen, records, commandLabel, onOpenRecord, actions, rowHref, params: given, onParamsChange }: GridViewRendererProps) {
  const { locale, t, text } = useI18n();
  const titleId = useId();
  const controlId = useId();

  // The list's search, sort and filters: the page's (the address) when given, else the renderer's own.
  const [own, setOwn] = useState<ListParams>({});
  const params = given ?? own;
  // The newest parameters, also those reported but not yet given back by the page.
  const latest = useRef(params);
  useEffect(() => {
    latest.current = params;
  }, [params]);
  const change = (next: Record<string, string | undefined>) => {
    const cleaned = clean(next);
    latest.current = cleaned;
    if (given === undefined) setOwn(cleaned);
    onParamsChange?.(cleaned);
  };

  // Every page of the list in the server's order (spec slice-1-hardening H13, H14); a change starts at page 1 (LU54). An
  // end of an amount range that is no number is never sent (bank-web BW53).
  const paramsKey = JSON.stringify(withoutInvalidAmounts(params, query, view));
  const request = useMemo(() => {
    const parsed = JSON.parse(paramsKey) as Record<string, string>;
    return Object.keys(parsed).length > 0 ? parsed : undefined;
  }, [paramsKey]);
  // A query that needs filters reads nothing until each has a value; the first missing one is named (LV81, LV82).
  const missing = (query.filterRequired ?? []).find((f) => (params[f] ?? '') === '');
  const { rows, failed, more, loadingMore, summary } = usePagedQuery(client, query.name, companyId, request, missing === undefined);
  const [explain, setExplain] = useState<{ target: ExplainTarget; title: string } | null>(null);

  // The search box: what is typed, sent after a pause (never per key; Enter at once).
  const [typed, setTyped] = useState(params.q ?? '');
  const [clearCount, setClearCount] = useState(0);
  const sentQ = useRef(params.q ?? '');
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const outsideQ = params.q ?? '';
  useEffect(() => {
    // A search set from outside (the address, Clear filters) shows in the box.
    if (outsideQ !== sentQ.current) {
      sentQ.current = outsideQ;
      setTyped(outsideQ);
    }
  }, [outsideQ]);
  useEffect(() => () => clearTimeout(timer.current), []);
  const sendSearch = (value: string) => {
    clearTimeout(timer.current);
    const q = value.trim();
    if (q === (latest.current.q ?? '')) return;
    sentQ.current = q;
    change({ ...latest.current, q });
  };

  // The columns are checked here; `create` names another view, which only the session's full view list can check (#221),
  // and `listActions` name commands, which only the session's full catalog can check (Web.md "List actions").
  const usableView = useMemo(
    () =>
      view &&
      validateView(view, { version: '', commands: [], queries: [query] }).every((issue) => /^(create|listActions)(\.|\[|$)/.test(issue.path))
        ? view
        : undefined,
    [view, query],
  );
  const layout = useMemo(() => layoutGrid(query, { view: usableView }), [query, usableView]);
  // A view may relabel a column; the field keeps its type and hints.
  const fields = layout.columns.map((c) => ({ ...c.field, label: c.label }));
  const filters = useMemo(() => viewFilters(query, usableView), [query, usableView]);
  const sortable = new Set(query.sortable ?? []);
  const sort = sortOf(params, query);

  // Money columns show the currency once in the header when every row has the same one.
  const currencies = new Set((rows ?? []).map((r) => r.currency).filter((c): c is string => typeof c === 'string'));
  const currency = currencies.size === 1 ? [...currencies][0] : currencies.size === 0 ? baseCurrency : undefined;
  // The row's name in the explain panel's title: its first text column (a number or a name).
  const titleField = fields.find((f) => f.type === 'text');
  // The rows as shown (option values as labels), each with the row the server sent: a column may need a raw value.
  const shownRows = useMemo(() => {
    const shown = displayRows(fields, rows ?? [], text);
    const raw = new WeakMap<Record<string, unknown>, Record<string, unknown>>();
    shown.forEach((row, i) => raw.set(row, (rows ?? [])[i] ?? row));
    return { shown, raw };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rows, JSON.stringify(fields), text]);
  const rawOf = (row: Record<string, unknown>) => shownRows.raw.get(row) ?? row;
  // A column holding a principal's kind (spec provenance-and-activity-log PV79): an agent's row is marked.
  const kindFields = fields.map((f) => f.hints?.actor?.kindField).filter((f): f is string => typeof f === 'string');
  const plainColumns = fieldColumns(fields, {
    text,
    ...(currency ? { currency } : {}),
    openExplain: (target, title) => setExplain({ target, title }),
    rowTitle: (row) => (titleField ? String(row[titleField.name] ?? '') : ''),
    raw: rawOf,
    records: records ?? [],
    ...(onOpenRecord ? { onOpenRecord } : {}),
    kindLabel: (kindField, kind) => {
      const option = query.columns.find((c) => c.name === kindField)?.options?.find((o) => o.value === kind);
      return option ? text(option.label) : undefined;
    },
  });
  const columns = withReversalDifferenceMarkers(plainColumns, rawOf).map((column) => (sortable.has(column.key) ? { ...column, sortable: true } : column));

  // A header sorts ascending, again descending; the query's default order is sent as no sort at all (LU52).
  const onSort = (key: string) => {
    const current = sortOf(latest.current, query);
    const next = current?.key === key && current.direction === 'ascending' ? `-${key}` : key;
    change({ ...latest.current, sort: next === query.defaultSort ? undefined : next });
  };

  const searchOrFilter = hasSearchOrFilter(params);
  const title = usableView ? text(usableView.title) : text(query.label);
  const label = (field: string) => {
    // The view's label when it shows the column, else the query's.
    const column = fields.find((f) => f.name === field) ?? query.columns.find((c) => c.name === field);
    return column ? text(column.label) : field;
  };
  const searchable = isSearchable(query);

  return (
    <div className="page">
      {actions ? (
        <div className="page-header">
          <h1 id={titleId} className="page-title">
            {title}
          </h1>
          <div className="button-row">{actions}</div>
        </div>
      ) : (
        <h1 id={titleId} className="page-title">
          {title}
        </h1>
      )}
      {(searchable || filters.length > 0) && (
        <div className="list-filters">
          {searchable && (
            <div className="field list-search">
              <label className="field-label" htmlFor={`${controlId}-q`}>
                {t('list.search')}
              </label>
              <input {...NO_AUTOFILL}
                id={`${controlId}-q`}
                className="input"
                type="search"
                value={typed}
                onChange={(e) => {
                  const value = e.target.value;
                  setTyped(value);
                  clearTimeout(timer.current);
                  timer.current = setTimeout(() => sendSearch(value), SEARCH_DELAY_MS);
                }}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') {
                    e.preventDefault();
                    sendSearch(e.currentTarget.value);
                  }
                }}
              />
            </div>
          )}
          {filters.map((filter) => (
            <FilterControl
              key={`${filter.field}:${clearCount}`}
              id={`${controlId}-${filter.field}`}
              filter={filter}
              query={query}
              label={label(filter.field)}
              params={params}
              onChange={(values) => change({ ...latest.current, ...values })}
              client={client}
              companyId={companyId}
            />
          ))}
          {searchOrFilter && (
            <button
              type="button"
              className="button list-clear"
              onClick={() => {
                clearTimeout(timer.current);
                sentQ.current = '';
                setTyped('');
                setClearCount((n) => n + 1);
                change({ ...clearSearchAndFilters(latest.current) });
              }}
            >
              {t('list.clearFilters')}
            </button>
          )}
        </div>
      )}
      {missing !== undefined && <p className="muted list-required">{t('list.fillIn', { field: label(missing) })}</p>}
      {failed && (
        <p className="notice notice-danger" role="alert">
          {t('view.loadFailed')}
        </p>
      )}
      {missing === undefined && rows === null && !failed && <p className="muted">{t('app.loading')}</p>}
      {summary && isWipReconciliationSummary(summary) && (
        <section className={Number(summary.unreferencedDifference) !== 0 ? 'notice notice-warning' : 'notice'} aria-label={t('wip.summary.title')}>
          <dl className="wip-reconciliation-summary">
            <div>
              <dt>{t('wip.summary.accountBalance')}</dt>
              <dd>{formatAmount(String(summary.accountBalance), locale, 2)}</dd>
            </div>
            <div>
              <dt>{t('wip.summary.referencedLedgerWip')}</dt>
              <dd>{formatAmount(String(summary.referencedLedgerWip), locale, 2)}</dd>
            </div>
            <div>
              <dt>{t('wip.summary.unreferencedDifference')}</dt>
              <dd>{formatAmount(String(summary.unreferencedDifference), locale, 2)}</dd>
            </div>
          </dl>
          {summary.accounts
            .filter((a) => Number(a.unreferencedDifference) !== 0)
            .map((a) => (
              <div key={a.account} className="wip-reconciliation-unreferenced">
                <button
                  type="button"
                  className="button"
                  onClick={() =>
                    setExplain({
                      target: { kind: 'balance', account: a.account, withoutCostObject: true },
                      title: t('wip.summary.explainUnreferenced', { account: a.account }),
                    })
                  }
                >
                  {t('wip.summary.explainUnreferenced', { account: a.account })}
                </button>
              </div>
            ))}
        </section>
      )}
      {rows !== null && (
        <Grid
          caption={title}
          labelledBy={titleId}
          columns={columns}
          rows={shownRows.shown}
          rowKey={(row) => String(row.id ?? JSON.stringify(row))}
          onRowActivate={onOpen}
          {...(kindFields.length > 0
            ? {
                rowData: (row: Record<string, unknown>) => {
                  const kind = rawOf(row)[kindFields[0]!];
                  return typeof kind === 'string' && kind !== '' ? { 'data-actor-kind': kind } : undefined;
                },
              }
            : {})}
          {...(rowHref ? { rowHref } : {})}
          {...(sort ? { sort } : {})}
          onSort={onSort}
          // A search or filter whose scan stopped early (LU69) has found nothing yet; only the end of the list says none match.
          emptyText={!searchOrFilter ? t('grid.empty') : more ? t('grid.noMatchYet') : t('grid.noMatch')}
        />
      )}
      {more && <ShowMore onClick={more} loading={loadingMore} {...(searchOrFilter ? { label: t('list.searchFurther') } : {})} />}
      <LazyExplainPanel
        target={explain?.target ?? null}
        title={explain?.title ?? ''}
        client={client}
        companyId={companyId}
        records={records ?? []}
        commandLabel={commandLabel ?? ((name) => name)}
        onOpenRecord={(entity, id) => onOpenRecord?.(entity, id)}
        onClose={() => setExplain(null)}
      />
    </div>
  );
}

/**
 * One of the view's filters: a select of the column's options or of Yes / No, a picker over the filter's lookup whose id
 * is the value (spec filter-pickers section 4), a From / To pair of dates (LU53, LV53), or a From / To pair of number
 * boxes for an amount range, sent as invariant decimal text in any language (bank-web BW53).
 */
function FilterControl({
  id,
  filter,
  query,
  label,
  params,
  onChange,
  client,
  companyId,
}: {
  id: string;
  filter: ListFilter;
  query: QueryMeta;
  label: string;
  params: ListParams;
  onChange: (values: Record<string, string | undefined>) => void;
  client: GridViewRendererProps['client'];
  companyId: string;
}) {
  const { t, text } = useI18n();
  if (filter.kind === 'reference' && filter.lookup) {
    const Picker = (query.filterMultiple ?? []).includes(filter.field) ? MultiReferenceFilter : ReferenceFilter;
    return (
      <Picker
        id={id}
        field={filter.field}
        label={label}
        entity={filter.lookup}
        value={params[filter.field] ?? ''}
        onChange={(value) => onChange({ [filter.field]: value || undefined })}
        client={client}
        companyId={companyId}
      />
    );
  }

  if (filter.kind === 'options' || filter.kind === 'boolean') {
    const options =
      filter.kind === 'boolean'
        ? [
            { value: 'true', label: t('widget.yes') },
            { value: 'false', label: t('widget.no') },
          ]
        : (query.columns.find((c) => c.name === filter.field)?.options ?? []).map((o) => ({ value: o.value, label: text(o.label) }));
    return (
      <div className="field list-filter">
        <label className="field-label" htmlFor={id}>
          {label}
        </label>
        <select {...NO_AUTOFILL} id={id} className="input" value={params[filter.field] ?? ''} onChange={(e) => onChange({ [filter.field]: e.target.value || undefined })}>
          <option value="">{t('list.all')}</option>
          {options.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
      </div>
    );
  }

  if (filter.kind === 'date') {
    return (
      <div className="list-filter list-filter-date">
        <DateWidget id={id} label={label} value={params[filter.field] ?? ''} onChange={(value) => onChange({ [filter.field]: value || undefined })} />
      </div>
    );
  }

  const from = `${filter.field}From`;
  const to = `${filter.field}To`;
  if (filter.kind === 'amount') {
    // An end that is no number shows empty (it is never sent).
    const shown = (name: string) => (/^-?\d+(\.\d+)?$/.test(params[name] ?? '') ? params[name]! : '');
    return (
      <fieldset className="list-range">
        <legend className="field-label">{label}</legend>
        <NumberWidget id={`${id}-from`} label={t('list.from')} value={shown(from)} onChange={(value) => onChange({ [from]: value || undefined })} />
        <NumberWidget id={`${id}-to`} label={t('list.to')} value={shown(to)} onChange={(value) => onChange({ [to]: value || undefined })} />
      </fieldset>
    );
  }

  return (
    <fieldset className="list-range">
      <legend className="field-label">{label}</legend>
      <DateWidget id={`${id}-from`} label={t('list.from')} value={params[from] ?? ''} onChange={(value) => onChange({ [from]: value || undefined })} />
      <DateWidget id={`${id}-to`} label={t('list.to')} value={params[to] ?? ''} onChange={(value) => onChange({ [to]: value || undefined })} />
    </fieldset>
  );
}
