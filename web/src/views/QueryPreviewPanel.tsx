import { useEffect, useId, useMemo, useState } from 'react';
import type { FieldMeta, QueryMeta } from '../contracts/types';
import type { ApiClient } from '../api/client';
import { useI18n } from '../i18n';
import { displayRows, fieldColumns } from '../records/gridColumns';
import { Grid } from '../widgets';
import type { ViewQueryPreview } from './viewDefinition';

/** A picked option's id, or the value as it is (a `$field` filter sends the id). */
const idOf = (value: unknown): string => {
  const v = value && typeof value === 'object' && 'id' in value ? (value as { id: unknown }).id : value;
  return v === null || v === undefined ? '' : String(v);
};

/** The preview's filters from the form's values: every `$field` filled, or the first empty field. */
export function previewFilters(preview: ViewQueryPreview, values: Record<string, unknown>): { filters: Record<string, string> } | { missing: string } {
  const filters: Record<string, string> = {};
  for (const [name, source] of Object.entries(preview.filters)) {
    if (!source.startsWith('$')) {
      filters[name] = source;
      continue;
    }
    const value = idOf(values[source.slice(1)]).trim();
    if (value === '') return { missing: source.slice(1) };
    filters[name] = value;
  }
  return { filters };
}

export interface QueryPreviewPanelProps {
  preview: ViewQueryPreview;
  /** The command's fields as the form shows them: the empty `$field`'s label. */
  fields: readonly FieldMeta[];
  values: Record<string, unknown>;
  client: ApiClient;
  companyId: string;
  /** The query's metadata (its columns); without it the panel shows the row's members. */
  query?: QueryMeta;
  currency?: string;
  /** Milliseconds to wait after the last change, as the simulation does. */
  delay: number;
}

/**
 * A query read alongside the form (docs/specs/production-web.md mechanism 5, PW115): while a `$field` is empty it says
 * which field to fill in and reads nothing; then it reads the query with the filters (debounced, the server's default
 * page of 100 rows) and shows the rows read-only under the title. A refused read shows its text. Nothing of it is sent
 * with the command, and it never blocks Simulate or the command.
 */
export function QueryPreviewPanel({ preview, fields, values, client, companyId, query, currency, delay }: QueryPreviewPanelProps) {
  const { t, text } = useI18n();
  const titleId = useId();
  const asked = previewFilters(preview, values);
  const key = JSON.stringify(asked);
  const [state, setState] = useState<{ key: string; rows?: Record<string, unknown>[]; error?: string } | null>(null);

  useEffect(() => {
    if (!('filters' in asked)) return;
    let live = true;
    const timer = setTimeout(() => {
      client.query(preview.query, companyId, asked.filters).then(
        (rows) => live && setState({ key, rows }),
        (error: unknown) => live && setState({ key, error: error instanceof Error ? error.message : String(error) }),
      );
    }, delay);
    return () => {
      live = false;
      clearTimeout(timer);
    };
    // `asked` is derived from `key`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key, client, companyId, preview.query, delay]);

  const columns = useMemo<FieldMeta[]>(() => {
    if (query) return query.columns.filter((c) => c.type !== 'id' && !c.hints?.hidden);
    const first = state?.rows?.[0];
    return first ? Object.keys(first).filter((k) => k !== 'id').map((name) => ({ name, type: 'text', required: false, label: { en: name, et: name } })) : [];
  }, [query, state?.rows]);

  const title = text(preview.title);
  let body;
  if ('missing' in asked) {
    const field = fields.find((f) => f.name === asked.missing);
    body = <p className="muted">{t('queryPreview.fillFirst', { field: field ? text(field.label) : asked.missing })}</p>;
  } else if (!state || state.key !== key) {
    body = <p className="muted">{t('queryPreview.loading')}</p>;
  } else if (state.error !== undefined) {
    body = (
      <p className="notice notice-danger" role="status">
        {state.error}
      </p>
    );
  } else {
    const rows = state.rows ?? [];
    body = (
      <Grid
        caption={title}
        labelledBy={titleId}
        boxLabel={`${title} · ${query ? text(query.label) : preview.query}`}
        columns={fieldColumns(columns, { text, ...(currency ? { currency } : {}) })}
        rows={displayRows(columns, rows, text)}
        rowKey={(row) => String(rows.indexOf(row)) + JSON.stringify(row)}
        emptyText={t('queryPreview.empty')}
      />
    );
  }
  return (
    <section className="query-preview record-section" aria-labelledby={titleId}>
      <h3 id={titleId} className="section-title">
        {title}
      </h3>
      {body}
    </section>
  );
}
