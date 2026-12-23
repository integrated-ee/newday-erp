import * as Dialog from '@radix-ui/react-dialog';
import { IconX } from '@tabler/icons-react';
import { useEffect, useId, useMemo, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import type { CellExplanation, ReportCatalogEntry, ReportResult, ReportResultColumn, ReportResultRow, ReportsClient, StatementParams } from '../api/reports';
import { statementSearch } from '../api/reports';
import type { ExplainTarget } from '../contracts/types';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { ExplainableAmount, formatAmount } from '../records/ExplainableAmount';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { columnCaption, reportName, rowCaption } from './captions';
import {
  addressValue,
  DateField,
  emptyFields,
  focusFirstEmptyDate,
  FailureNotice,
  failureOf,
  PartyLink,
  readOptions,
  ReadOptionsNote,
  ReportActions,
  ReportNotFound,
  useCompanyDates,
  useLineExplain,
  useReportRequest,
  type Failure,
  type ReadOptions,
} from './common';
import { csvFileName, downloadCsv, statementCsv } from './csv';

/*
 * A statement at /reports/run/{code} (spec docs/specs/reports-and-navigation-ui.md RN12-RN24): a period or one date in
 * the address, the rows as the server returns them, every amount explainable, account rows drilling down to the G/L
 * detail. The page computes no amount (ADR 0004 §4): it formats the server's text.
 */

type Catalogue = { status: 'loading' } | { status: 'loaded'; entries: ReportCatalogEntry[] } | { status: 'failed'; failure: Failure };

type Run = { status: 'loading' } | { status: 'loaded'; result: ReportResult } | { status: 'failed'; failure: Failure };

export function StatementReport({ code, client }: { code: string; client: ReportsClient }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const location = useLocation();
  const navigate = useNavigate();
  const dates = useCompanyDates();
  const titleId = useId();

  // Whether the report asks for a period or one date comes from the catalogue (RN15).
  const [catalogue, setCatalogue] = useState<Catalogue>({ status: 'loading' });
  useEffect(() => {
    const abort = new AbortController();
    client.listReports(company.id, abort.signal).then(
      (entries) => setCatalogue({ status: 'loaded', entries }),
      (error: unknown) => {
        const failure = failureOf(error);
        if (failure) setCatalogue({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [client, company.id]);
  const entry = catalogue.status === 'loaded' ? (catalogue.entries.find((e) => e.kind === 'statement' && e.code === code) ?? null) : undefined;
  const asOf = entry?.parameters === 'as-of';

  // The parameters of the address, with the defaults of the company's today (RN16) and what passes through (RN19).
  const search = useMemo(() => new URLSearchParams(location.search), [location.search]);
  const options = useMemo(() => readOptions(search), [search]);
  const addressParams = useMemo<StatementParams | null>(() => {
    if (!entry) return null;
    const to = addressValue(search, 'to') ?? (asOf ? dates.today : dates.monthEnd);
    const from = asOf ? undefined : (addressValue(search, 'from') ?? dates.monthStart);
    return { ...(from !== undefined ? { from } : {}), to, ...options };
  }, [entry, asOf, search, options, dates]);
  const { request, run } = useReportRequest(addressParams);

  // Defaults are written to the address, replacing the entry (RN16): a reload or a link shows the same report.
  const missing = entry ? addressValue(search, 'to') === undefined || (!asOf && addressValue(search, 'from') === undefined) : false;
  useEffect(() => {
    if (missing && addressParams) navigate({ search: `?${statementSearch(addressParams).toString()}` }, { replace: true });
  }, [missing, addressParams, navigate]);

  const [shown, setShown] = useState<Run>({ status: 'loading' });
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setShown({ status: 'loading' });
    client.runReport(code, request.params, company.id, abort.signal).then(
      (result) => setShown({ status: 'loaded', result }),
      (error: unknown) => {
        const failure = failureOf(error);
        if (failure) setShown({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [request, client, code, company.id]);

  const result = shown.status === 'loaded' ? shown.result : null;
  const name = result ? reportName(result, locale) : entry ? reportName(entry, locale) : code;
  useDocumentTitle(name);

  if (catalogue.status === 'failed') return <FailureNotice failure={catalogue.failure} />;
  if (entry === null) return <ReportNotFound />;
  if (shown.status === 'failed' && shown.failure.kind === 'not-found') return <ReportNotFound />;

  const submit = (from: string, to: string) => {
    const params: StatementParams = { ...(asOf ? {} : { from }), to, ...options };
    run(params);
    const next = `?${statementSearch(params).toString()}`;
    if (next !== location.search) navigate({ search: next }, { replace: true });
  };

  return (
    <div className="page report-page">
      <div className="page-header">
        <h1 id={titleId} className="page-title">
          {name}
        </h1>
        {result && <ReportActions onCsv={() => downloadCsv(statementCsv(result, locale), csvFileName({ code: result.code, from: asOf ? null : result.from, to: result.to }))} />}
      </div>
      {request && <PeriodForm key={request.key} asOf={asOf} from={request.params.from ?? ''} to={request.params.to} onRun={submit} />}
      <ReadOptionsNote options={options} />
      {shown.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
      {shown.status === 'failed' && <FailureNotice failure={shown.failure} />}
      {result && <StatementResult result={result} titleId={titleId} options={options} client={client} />}
    </div>
  );
}

/** From and To, or As of (RN15); Run or Enter runs (RN17), a change alone asks nothing. */
function PeriodForm({ asOf, from, to, onRun }: { asOf: boolean; from: string; to: string; onRun: (from: string, to: string) => void }) {
  const { t } = useI18n();
  const id = useId();
  const [values, setValues] = useState({ from, to });
  const [missing, setMissing] = useState<ReadonlySet<'from' | 'to'>>(new Set());
  return (
    <form
      className="report-parameters no-print"
      aria-label={t('reports.parameters')}
      noValidate
      onSubmit={(e) => {
        e.preventDefault();
        const empty = emptyFields(values, asOf ? ['to'] : ['from', 'to']);
        setMissing(empty);
        if (empty.size > 0) focusFirstEmptyDate(e.currentTarget);
        else onRun(values.from, values.to);
      }}
    >
      {!asOf && (
        <DateField id={`${id}-from`} label={t('reports.from')} value={values.from} missing={missing.has('from')} onChange={(from) => setValues((v) => ({ ...v, from }))} />
      )}
      <DateField id={`${id}-to`} label={t(asOf ? 'reports.asOf' : 'reports.to')} value={values.to} missing={missing.has('to')} onChange={(to) => setValues((v) => ({ ...v, to }))} />
      <button type="submit" className="button button-primary">
        {t('reports.run')}
      </button>
    </form>
  );
}

/** A cell being explained: its row and column. */
interface CellRef {
  row: ReportResultRow;
  column: ReportResultColumn;
}

/** The G/L detail of an account for the result's period (RN22): only a knownAt and dimensions the address had. */
function glDetailHref(result: ReportResult, account: string, options: ReadOptions): string {
  const search = new URLSearchParams({ from: result.from, to: result.to, accounts: account });
  if (options.knownAt !== undefined) search.set('knownAt', options.knownAt);
  for (const d of options.dimensions ?? []) search.append('dimension', `${d.dimension}:${d.value}`);
  return `/reports/gl-detail?${search.toString()}`;
}

function StatementResult({ result, titleId, options, client }: { result: ReportResult; titleId: string; options: ReadOptions; client: ReportsClient }) {
  const { t, locale } = useI18n();
  const [explaining, setExplaining] = useState<CellRef | null>(null);
  const line = useLineExplain();
  // A row other rows name as their parent is a total of them (RN13).
  const parents = useMemo(() => new Set(result.rows.flatMap((r) => (r.parent ? [r.parent] : []))), [result.rows]);
  const caption = (code: string) => {
    const column = result.columns.find((c) => c.code === code);
    return column ? columnCaption(column, locale) : code;
  };
  const checks = result.checks;

  return (
    <>
      {checks.unbalancedColumns.length > 0 && (
        <p className="notice notice-warning" role="status">
          {t('reports.unbalanced', { columns: checks.unbalancedColumns.map(caption).join(', ') })}
        </p>
      )}
      {checks.unmappedAccounts.length > 0 && (
        <p className="notice notice-warning" role="status">
          {t('reports.unmapped', { accounts: checks.unmappedAccounts.join(', ') })}
        </p>
      )}
      {checks.accountsMappedTwice.length > 0 && (
        <p className="notice notice-warning" role="status">
          {t('reports.mappedTwice', { accounts: checks.accountsMappedTwice.join(', ') })}
        </p>
      )}
      <ScrollBox>
        <table className="grid report-table" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('reports.description')}</th>
              {result.columns.map((c) => (
                <th key={c.code} scope="col" data-align="right">
                  {columnCaption(c, locale)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {result.rows.map((row) => {
              const label = rowCaption(row, locale);
              if (row.type === 'heading') {
                return (
                  <tr key={row.code} data-level="1" data-heading="true">
                    <th scope="row" colSpan={result.columns.length + 1}>
                      {label}
                    </th>
                  </tr>
                );
              }
              const total = parents.has(row.code) || row.type === 'total' || row.type === 'formula';
              return (
                <tr key={row.code} data-level={row.parent ? '2' : '1'} {...(total ? { 'data-total': 'true' } : {})}>
                  <th scope="row">{row.account !== null ? <Link to={glDetailHref(result, row.account, options)}>{label}</Link> : label}</th>
                  {result.columns.map((column) => {
                    const cell = row.cells.find((c) => c.column === column.code);
                    return (
                      <td key={column.code} data-align="right">
                        {cell && cell.amount !== null && (
                          <ExplainableAmount
                            value={cell.amount}
                            label={`${label} · ${columnCaption(column, locale)}`}
                            scale={2}
                            currency={result.currency}
                            onExplain={() => setExplaining({ row, column })}
                          />
                        )}
                      </td>
                    );
                  })}
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>
      <CellDialog
        client={client}
        result={result}
        cell={explaining}
        onPick={setExplaining}
        onClose={() => setExplaining(null)}
        onLine={(target, title) => {
          setExplaining(null);
          line.open(target, title);
        }}
      />
      {line.panel}
    </>
  );
}

/** What the server's explanation of one cell query is at. */
export type Explained = { status: 'loading' } | { status: 'loaded'; explanation: CellExplanation } | { status: 'failed'; failure: Failure };

/**
 * An amount explained (RN20, RN21): the server's total per account and its journal lines, at the cell's own read
 * instant (the query goes back unchanged); a formula cell lists its operand cells of the same result instead.
 */
function CellDialog({
  client,
  result,
  cell,
  onPick,
  onClose,
  onLine,
}: {
  client: ReportsClient;
  result: ReportResult;
  cell: CellRef | null;
  onPick: (cell: CellRef) => void;
  onClose: () => void;
  onLine: (target: ExplainTarget, title: string) => void;
}) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const returnFocus = useReturnFocus(cell !== null);
  const query = cell ? cell.row.cells.find((c) => c.column === cell.column.code)?.query : undefined;
  const formula = query?.measure === 'formula';
  // The explanation belongs to the query it was asked for: another cell never shows the previous one's (review minor 2).
  const [explained, setExplained] = useState<{ query: unknown; state: Explained } | null>(null);

  useEffect(() => {
    if (!query || formula) return;
    let live = true;
    client.explainReportCell(query, company.id, 200).then(
      (explanation) => live && setExplained({ query, state: { status: 'loaded', explanation } }),
      (error: unknown) => live && setExplained({ query, state: { status: 'failed', failure: failureOf(error) ?? { kind: 'failed' } } }),
    );
    return () => {
      live = false;
    };
  }, [query, formula, client, company.id]);

  const title = cell ? `${rowCaption(cell.row, locale)} · ${columnCaption(cell.column, locale)}` : '';
  const operands = formula && query
    ? query.operands.flatMap((ref) => {
        const row = result.rows.find((r) => r.code === ref.row);
        const column = result.columns.find((c) => c.code === ref.column);
        return row && column ? [{ row, column, amount: row.cells.find((c) => c.column === column.code)?.amount ?? null }] : [];
      })
    : [];

  return (
    <Dialog.Root open={cell !== null} onOpenChange={(open) => !open && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="explain-panel report-explain" aria-describedby={undefined} onCloseAutoFocus={returnFocus}>
          <div className="explain-panel-header">
            <Dialog.Title className="explain-panel-title">{title}</Dialog.Title>
            <Dialog.Close className="button button-small button-quiet">
              <IconX size={14} stroke={1.75} aria-hidden="true" />
              {t('explain.close')}
            </Dialog.Close>
          </div>
          <div className="explain-panel-body">
            {formula ? (
              <>
                <h3 className="section-title">{t('reports.computedFrom')}</h3>
                <ul className="report-operands">
                  {operands.map((o) => (
                    <li key={`${o.row.code}:${o.column.code}`}>
                      <button type="button" className="button button-quiet report-operand" onClick={() => onPick({ row: o.row, column: o.column })}>
                        <span>{`${rowCaption(o.row, locale)} · ${columnCaption(o.column, locale)}`}</span>
                        <span className="numeric">{o.amount !== null ? formatAmount(o.amount, locale, 2) : ''}</span>
                      </button>
                    </li>
                  ))}
                </ul>
              </>
            ) : (
              <CellExplanationView explained={explained && explained.query === query ? explained.state : { status: 'loading' }} currency={result.currency} onLine={onLine} />
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** An explained cell: its amount, its accounts and its journal lines. The Annual report page shows the same (AR61). */
export function CellExplanationView({ explained, currency, onLine }: { explained: Explained; currency: string; onLine: (target: ExplainTarget, title: string) => void }) {
  const { t, locale } = useI18n();
  if (explained.status === 'loading') return <p className="muted">{t('app.loading')}</p>;
  if (explained.status === 'failed') return <FailureNotice failure={explained.failure} />;
  const e = explained.explanation;
  return (
    <>
      <p className="report-explain-amount numeric">{`${formatAmount(e.amount, locale, 2)}${currency ? ` ${currency}` : ''}`}</p>
      <h3 className="section-title">{t('reports.byAccount')}</h3>
      <ScrollBox label={t('reports.byAccount')}>
        <table className="grid">
          <thead>
            <tr>
              <th scope="col">{t('reports.account')}</th>
              <th scope="col" data-align="right">
                {t('reports.amount')}
              </th>
            </tr>
          </thead>
          <tbody>
            {e.accounts.map((a) => (
              <tr key={a.account}>
                <td>{a.name ? `${a.account} ${a.name}` : a.account}</td>
                <td data-align="right">{formatAmount(a.amount, locale, 2)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
      <h3 className="section-title">{t('reports.journalLines')}</h3>
      {e.truncated && <p className="notice notice-warning">{t('reports.truncated', { count: e.lines.length })}</p>}
      <ScrollBox label={t('reports.journalLines')}>
        <table className="grid">
          <thead>
            <tr>
              <th scope="col">{t('reports.date')}</th>
              <th scope="col">{t('reports.document')}</th>
              <th scope="col">{t('reports.lineDescription')}</th>
              <th scope="col">{t('reports.account')}</th>
              <th scope="col" data-align="right">
                {t('reports.amount')}
              </th>
              <th scope="col">{t('reports.party')}</th>
            </tr>
          </thead>
          <tbody>
            {e.lines.map((l) => {
              const document = l.documentNo ?? `#${l.sequence}`;
              return (
                <tr key={`${l.sequence}:${l.index}`}>
                  <th scope="row">{formatDate(l.postingDate, locale)}</th>
                  <td>{l.documentNo ?? ''}</td>
                  <td>{l.description ?? ''}</td>
                  <td>{l.account}</td>
                  <td data-align="right">
                    <ExplainableAmount
                      value={l.amount}
                      label={document}
                      scale={2}
                      onExplain={() => onLine({ kind: 'line', sequence: l.sequence, line: l.index }, t('explain.lineTitle', { document, account: l.account }))}
                    />
                  </td>
                  <td>{l.party && <PartyLink party={l.party} />}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>
    </>
  );
}
