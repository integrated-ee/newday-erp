import { useEffect, useId, useMemo, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { agedSearch, type AgedParams, type AgedParty, type AgedReport as AgedReportData, type ReportsClient } from '../api/reports';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { formatAmount } from '../records/ExplainableAmount';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { bucketCaption } from './captions';
import { addressValue, DateField, FailureNotice, focusFirstEmptyDate, failureOf, ReportActions, useCompanyDates, useReportRequest, type Failure } from './common';
import { agedCsv, csvFileName, downloadCsv } from './csv';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/*
 * Aged receivables and payables at /reports/aged/{receivables|payables} (spec docs/specs/reports-and-navigation-ui.md
 * RN40-RN44): a party per row with an amount per bucket, its documents on demand, and the reconciliation of each
 * control account with the ledger. Bucket captions are made from the day bounds in the UI language.
 */

/** The server's bucket limits when a request names none (reporting spec R79). */
const DEFAULT_BUCKETS = [30, 60, 90];

type Shown = { status: 'loading' } | { status: 'loaded'; report: AgedReportData } | { status: 'failed'; failure: Failure };

/** `15,45` as [15, 45]; null when it is not a comma-separated list of whole numbers. */
function parseBuckets(text: string): number[] | null {
  const parts = text.split(',').map((p) => p.trim());
  if (parts.length === 0 || parts.some((p) => !/^\d+$/.test(p))) return null;
  return parts.map(Number);
}

const isZero = (value: string) => /^-?0*(\.0*)?$/.test(value);

export function AgedReport({ kind, client }: { kind: 'receivables' | 'payables'; client: ReportsClient }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const location = useLocation();
  const navigate = useNavigate();
  const dates = useCompanyDates();
  const titleId = useId();
  const title = t(kind === 'payables' ? 'reports.agedPayables' : 'reports.agedReceivables');
  useDocumentTitle(title);

  const search = useMemo(() => new URLSearchParams(location.search), [location.search]);
  const bucketText = addressValue(search, 'buckets');
  const buckets = bucketText === undefined ? undefined : parseBuckets(bucketText);
  const addressParams = useMemo<AgedParams | null>(() => {
    if (buckets === null) return null;
    const asOf = addressValue(search, 'asOf') ?? dates.today;
    return { asOf, ...(buckets !== undefined && buckets.join(',') !== DEFAULT_BUCKETS.join(',') ? { buckets } : {}) };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- buckets is derived from bucketText
  }, [search, bucketText, dates]);
  const { request, run } = useReportRequest(addressParams);

  // The default date is written to the address (RN16).
  const missing = addressValue(search, 'asOf') === undefined;
  useEffect(() => {
    if (missing && addressParams) navigate({ search: `?${agedSearch(addressParams).toString()}` }, { replace: true });
  }, [missing, addressParams, navigate]);

  const [shown, setShown] = useState<Shown>({ status: 'loading' });
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setShown({ status: 'loading' });
    client.agedReport(kind, request.params, company.id, abort.signal).then(
      (report) => setShown({ status: 'loaded', report }),
      (error: unknown) => {
        const failure = failureOf(error);
        if (failure) setShown({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [request, client, kind, company.id]);

  const submit = (params: AgedParams) => {
    run(params);
    const next = `?${agedSearch(params).toString()}`;
    if (next !== location.search) navigate({ search: next }, { replace: true });
  };

  const report = shown.status === 'loaded' ? shown.report : null;
  return (
    <div className="page report-page">
      <div className="page-header">
        <h1 id={titleId} className="page-title">
          {title}
        </h1>
        {report && <ReportActions onCsv={() => downloadCsv(agedCsv(report, locale), csvFileName({ code: `aged-${kind}`, to: report.asOf }))} />}
      </div>
      <AgedForm
        key={request?.key ?? bucketText ?? ''}
        asOf={request?.params.asOf ?? addressValue(search, 'asOf') ?? dates.today}
        buckets={bucketText ?? (request?.params.buckets ?? DEFAULT_BUCKETS).join(',')}
        invalidAddress={buckets === null}
        onRun={submit}
      />
      {shown.status === 'loading' && request && <p className="muted">{t('app.loading')}</p>}
      {shown.status === 'failed' && <FailureNotice failure={shown.failure} />}
      {report && <AgedResult report={report} titleId={titleId} />}
    </div>
  );
}

function AgedForm({ asOf, buckets, invalidAddress, onRun }: { asOf: string; buckets: string; invalidAddress: boolean; onRun: (params: AgedParams) => void }) {
  const { t } = useI18n();
  const id = useId();
  const [values, setValues] = useState({ asOf, buckets });
  const [invalid, setInvalid] = useState(invalidAddress);
  const [missing, setMissing] = useState(false);
  return (
    <form
      className="report-parameters no-print"
      aria-label={t('reports.parameters')}
      noValidate
      onSubmit={(e) => {
        e.preventDefault();
        const parsed = parseBuckets(values.buckets);
        const empty = values.asOf.trim() === '';
        setInvalid(parsed === null);
        setMissing(empty);
        if (empty) focusFirstEmptyDate(e.currentTarget);
        if (parsed === null || empty) return;
        onRun({ asOf: values.asOf, ...(parsed.join(',') !== DEFAULT_BUCKETS.join(',') ? { buckets: parsed } : {}) });
      }}
    >
      <DateField id={`${id}-asof`} label={t('reports.asOf')} value={values.asOf} missing={missing} onChange={(asOf) => setValues((v) => ({ ...v, asOf }))} />
      <div className="field report-buckets">
        <label className="field-label" htmlFor={`${id}-buckets`}>
          {t('reports.buckets')}
        </label>
        <input {...NO_AUTOFILL}
          id={`${id}-buckets`}
          className="input"
          type="text"
          inputMode="numeric"
          value={values.buckets}
          aria-invalid={invalid || undefined}
          aria-describedby={`${id}-buckets-hint`}
          onChange={(e) => setValues((v) => ({ ...v, buckets: e.target.value }))}
        />
        <span id={`${id}-buckets-hint`} className={invalid ? 'field-error-message' : 'field-help'}>
          {t(invalid ? 'reports.bucketsInvalid' : 'reports.bucketsHint')}
        </span>
      </div>
      <button type="submit" className="button button-primary">
        {t('reports.run')}
      </button>
    </form>
  );
}

function AgedResult({ report, titleId }: { report: AgedReportData; titleId: string }) {
  const { t, locale } = useI18n();
  const reconciliationId = useId();
  const rowsId = useId();
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const amount = (value: string) => formatAmount(value, locale, 2);
  const partyKey = (p: AgedParty) => `${p.party.kind}/${p.party.id}`;
  const toggle = (key: string) =>
    setOpen((s) => {
      const next = new Set(s);
      if (!next.delete(key)) next.add(key);
      return next;
    });

  return (
    <>
      {report.parties.length === 0 && <p className="empty">{t('reports.noItems')}</p>}
      <div className="grid-scroll">
        <table className="grid report-table" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t(report.kind === 'payables' ? 'reports.vendor' : 'reports.customer')}</th>
              {report.buckets.map((b) => (
                <th key={b.code} scope="col" data-align="right">
                  {bucketCaption(b, locale)}
                </th>
              ))}
              <th scope="col" data-align="right">
                {t('reports.total')}
              </th>
            </tr>
          </thead>
          <tbody>
            {report.parties.flatMap((p, partyIndex) => {
              const key = partyKey(p);
              const expanded = open.has(key);
              const nameId = `${rowsId}-party-${partyIndex}`;
              const itemIds = p.items.map((_, i) => `${rowsId}-party-${partyIndex}-item-${i}`);
              const rows = [
                <tr key={key} data-level="1">
                  <th scope="row">
                    <Link id={nameId} to={`/records/${encodeURIComponent(p.party.kind)}/${encodeURIComponent(p.party.id)}`}>
                      {p.name}
                    </Link>
                    {p.items.length > 0 && (
                      <button
                        type="button"
                        className="button button-small button-quiet report-toggle no-print"
                        aria-expanded={expanded}
                        aria-controls={itemIds.join(' ')}
                        aria-describedby={nameId}
                        onClick={() => toggle(key)}
                      >
                        {t('reports.showDocuments')}
                      </button>
                    )}
                  </th>
                  {p.amounts.map((a, i) => (
                    <td key={report.buckets[i]?.code ?? i} data-align="right">
                      {amount(a)}
                    </td>
                  ))}
                  <td data-align="right">{amount(p.total)}</td>
                </tr>,
              ];
              // The rows stay in the page while hidden, so the toggle's aria-controls always names them.
              for (const [i, item] of p.items.entries()) {
                rows.push(
                  <tr key={`${key}/${item.documentNo}`} id={itemIds[i]} hidden={!expanded} data-level="2" className="report-item">
                    <th scope="row">
                      <Link to={`/records/open-item/${encodeURIComponent(item.documentNo)}`}>{item.documentNo}</Link>
                      <span className="report-item-facts">
                        {` · ${t('reports.due', { date: formatDate(item.dueDate, locale) })}`}
                        {item.daysOverdue > 0 ? ` · ${t('reports.daysOverdue', { days: item.daysOverdue })}` : ''}
                        {item.currency !== '' && item.currency !== report.currency ? ` · ${amount(item.remaining)} ${item.currency}` : ''}
                      </span>
                    </th>
                    {report.buckets.map((b, i) => (
                      <td key={b.code} data-align="right">
                        {i === item.bucket ? amount(item.remainingAccounting) : ''}
                      </td>
                    ))}
                    <td data-align="right">{amount(item.remainingAccounting)}</td>
                  </tr>,
                );
              }
              return rows;
            })}
            <tr data-level="1" data-total="true">
              <th scope="row">{t('reports.total')}</th>
              {report.totals.map((a, i) => (
                <td key={report.buckets[i]?.code ?? i} data-align="right">
                  {amount(a)}
                </td>
              ))}
              <td data-align="right">{amount(report.total)}</td>
            </tr>
          </tbody>
        </table>
      </div>

      <h2 id={reconciliationId} className="section-title">
        {t('reports.reconciliation')}
      </h2>
      {report.controlAccounts
        .filter((c) => !isZero(c.difference))
        .map((c) => (
          <p key={c.account} className="notice notice-warning" role="status">
            {t('reports.differs', { account: c.account, amount: amount(c.difference) })}
          </p>
        ))}
      <div className="grid-scroll">
        <table className="grid report-table" aria-labelledby={reconciliationId}>
          <thead>
            <tr>
              <th scope="col">{t('reports.account')}</th>
              <th scope="col" data-align="right">
                {t('reports.ledger')}
              </th>
              <th scope="col" data-align="right">
                {t('reports.agedItems')}
              </th>
              <th scope="col" data-align="right">
                {t('reports.difference')}
              </th>
            </tr>
          </thead>
          <tbody>
            {report.controlAccounts.map((c) => (
              <tr key={c.account}>
                <th scope="row">
                  <Link to={`/records/account/${encodeURIComponent(c.account)}`}>{c.account}</Link>
                </th>
                <td data-align="right">{amount(c.ledger)}</td>
                <td data-align="right">{amount(c.aged)}</td>
                <td data-align="right">{amount(c.difference)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}
