import { useEffect, useId, useMemo, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { glDetailSearch, type GlDetailAccount, type GlDetailParams, type ReportsClient } from '../api/reports';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { ExplainableAmount, formatAmount } from '../records/ExplainableAmount';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { addressValue, DateField, emptyFields, FailureNotice, focusFirstEmptyDate, failureOf, GL_PAGE_SIZE, PartyLink, readOptions, ReadOptionsNote, ReportActions, useCompanyDates, useLineExplain, useReportRequest, type Failure } from './common';
import { csvFileName, downloadCsv, glDetailCsv } from './csv';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/*
 * The G/L detail at /reports/gl-detail (spec docs/specs/reports-and-navigation-ui.md RN30-RN33): per account the
 * opening balance, its journal lines with debit, credit and the running balance, the period's totals and the closing
 * balance, all the server's; paged with the server's cursor. A line's amount opens the record explain panel on it.
 */

/** The page size and the most pages the CSV asks for beyond the shown ones (5000 x 20 = 100,000 lines). */
const CSV_PAGE_SIZE = 5000;
const CSV_MAX_PAGES = 20;

type Csv = { status: 'idle' } | { status: 'loading' } | { status: 'failed'; failure: Failure } | { status: 'too-many'; count: number };

type Shown =
  | { status: 'loading' }
  | { status: 'loaded'; from: string; to: string; accounts: GlDetailAccount[]; next: string | null; more: 'idle' | 'loading' | 'failed' }
  | { status: 'failed'; failure: Failure };

/** A next page's accounts appended: lines of an account already shown continue under it (RN31), its totals kept. */
function merge(shown: readonly GlDetailAccount[], next: readonly GlDetailAccount[]): GlDetailAccount[] {
  const out = shown.map((a) => ({ ...a, lines: [...a.lines] }));
  for (const account of next) {
    const existing = out.find((a) => a.account === account.account);
    if (existing) existing.lines.push(...account.lines);
    else out.push({ ...account, lines: [...account.lines] });
  }
  return out;
}

export function GlDetailReport({ client }: { client: ReportsClient }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const location = useLocation();
  const navigate = useNavigate();
  const dates = useCompanyDates();
  useDocumentTitle(t('reports.glDetail'));

  const search = useMemo(() => new URLSearchParams(location.search), [location.search]);
  const options = useMemo(() => readOptions(search), [search]);
  const addressParams = useMemo<GlDetailParams>(() => {
    const accounts = addressValue(search, 'accounts');
    return {
      from: addressValue(search, 'from') ?? dates.monthStart,
      to: addressValue(search, 'to') ?? dates.monthEnd,
      ...(accounts !== undefined ? { accounts } : {}),
      ...options,
      limit: GL_PAGE_SIZE,
    };
  }, [search, options, dates]);
  const { request, run } = useReportRequest(addressParams);
  const addressOf = (params: GlDetailParams) => {
    const { limit: _limit, ...rest } = params;
    return `?${glDetailSearch(rest).toString()}`;
  };

  // Defaults are written to the address (RN16).
  const missing = addressValue(search, 'from') === undefined || addressValue(search, 'to') === undefined;
  useEffect(() => {
    if (missing) navigate({ search: addressOf(addressParams) }, { replace: true });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- addressOf is pure
  }, [missing, addressParams, navigate]);

  const [shown, setShown] = useState<Shown>({ status: 'loading' });
  const [csv, setCsv] = useState<Csv>({ status: 'idle' });
  // The run being shown: Show more and the CSV belong to it; a new run aborts them and drops their answers (review M3).
  const current = useRef<{ n: number; abort: AbortController } | null>(null);
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    current.current = { n: request.n, abort };
    setShown({ status: 'loading' });
    setCsv({ status: 'idle' });
    client.glDetail(request.params, company.id, abort.signal).then(
      (page) => !abort.signal.aborted && setShown({ status: 'loaded', from: page.from, to: page.to, accounts: page.accounts, next: page.next, more: 'idle' }),
      (error: unknown) => {
        const failure = failureOf(error);
        if (failure && !abort.signal.aborted) setShown({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [request, client, company.id]);

  /** True while `n` is still the run shown. */
  const live = (n: number) => current.current?.n === n && !current.current.abort.signal.aborted;

  const showMore = () => {
    if (shown.status !== 'loaded' || shown.next === null || !request) return;
    const n = request.n;
    const after = shown.next;
    const signal = current.current?.abort.signal;
    setShown((s) => (s.status === 'loaded' ? { ...s, more: 'loading' } : s));
    client.glDetail({ ...request.params, after }, company.id, signal).then(
      (page) => {
        if (!live(n)) return;
        setShown((s) => (s.status === 'loaded' && s.next === after ? { ...s, accounts: merge(s.accounts, page.accounts), next: page.next, more: 'idle' } : s));
      },
      () => live(n) && setShown((s) => (s.status === 'loaded' ? { ...s, more: 'failed' } : s)),
    );
  };

  /**
   * The CSV covers the whole period (review M2): the pages not shown yet are read first, in large pages, up to a cap;
   * beyond it the person is asked to narrow the period or the accounts instead of getting a partial file.
   */
  const downloadAll = async () => {
    if (shown.status !== 'loaded' || !request) return;
    const n = request.n;
    const signal = current.current?.abort.signal;
    let accounts = shown.accounts;
    let next = shown.next;
    setCsv({ status: 'loading' });
    try {
      for (let pages = 0; next !== null && pages < CSV_MAX_PAGES; pages++) {
        const page = await client.glDetail({ ...request.params, limit: CSV_PAGE_SIZE, after: next }, company.id, signal);
        if (!live(n)) return;
        accounts = merge(accounts, page.accounts);
        next = page.next;
      }
    } catch (error) {
      const failure = failureOf(error);
      if (failure && live(n)) setCsv({ status: 'failed', failure });
      return;
    }
    if (!live(n)) return;
    if (next !== null) {
      setCsv({ status: 'too-many', count: accounts.reduce((sum, a) => sum + a.lines.length, 0) });
      return;
    }
    setCsv({ status: 'idle' });
    downloadCsv(glDetailCsv(accounts, locale), csvFileName({ code: 'gl-detail', from: shown.from, to: shown.to }));
  };
  const shownLines = shown.status === 'loaded' ? shown.accounts.reduce((sum, a) => sum + a.lines.length, 0) : 0;

  const submit = (values: { from: string; to: string; accounts: string }) => {
    const accounts = values.accounts.trim();
    const params: GlDetailParams = { from: values.from, to: values.to, ...(accounts !== '' ? { accounts } : {}), ...options, limit: GL_PAGE_SIZE };
    run(params);
    const next = addressOf(params);
    if (next !== location.search) navigate({ search: next }, { replace: true });
  };

  const line = useLineExplain();

  return (
    <div className="page report-page">
      <div className="page-header">
        <h1 className="page-title">{t('reports.glDetail')}</h1>
        {shown.status === 'loaded' && (
          <ReportActions onCsv={() => void downloadAll()} csvBusy={csv.status === 'loading'} />
        )}
      </div>
      {request && (
        <GlDetailForm key={request.key} from={request.params.from} to={request.params.to} accounts={request.params.accounts ?? ''} onRun={submit} />
      )}
      <ReadOptionsNote options={options} />
      {csv.status === 'failed' &&
        (csv.failure.kind === 'failed' ? (
          <p className="notice notice-danger" role="alert">
            {t('reports.csvFailed')}
          </p>
        ) : (
          <FailureNotice failure={csv.failure} />
        ))}
      {csv.status === 'too-many' && (
        <p className="notice notice-warning" role="alert">
          {t('reports.csvTooMany', { count: csv.count })}
        </p>
      )}
      {shown.status === 'loaded' && shown.next !== null && (
        <p className="notice notice-warning" role="status">
          <span className="no-print">{t('reports.partial', { count: shownLines })}</span>
          <span className="print-only">{t('reports.partialPrint', { count: shownLines })}</span>
        </p>
      )}
      {shown.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
      {shown.status === 'failed' && <FailureNotice failure={shown.failure} />}
      {shown.status === 'loaded' && (
        <>
          {shown.accounts.length === 0 && <p className="empty">{t('reports.noAccounts')}</p>}
          {shown.accounts.map((account) => (
            <AccountRegion key={account.account} account={account} onLine={line.open} />
          ))}
          {shown.next !== null && (
            <div className="form-actions no-print">
              <button type="button" className="button" disabled={shown.more === 'loading'} onClick={showMore}>
                {t('grid.showMore')}
              </button>
              {shown.more === 'failed' && (
                <span className="field-error-message" role="alert">
                  {t('reports.failed')}
                </span>
              )}
            </div>
          )}
        </>
      )}
      {line.panel}
    </div>
  );
}

function GlDetailForm({ from, to, accounts, onRun }: { from: string; to: string; accounts: string; onRun: (values: { from: string; to: string; accounts: string }) => void }) {
  const { t } = useI18n();
  const id = useId();
  const [values, setValues] = useState({ from, to, accounts });
  const [missing, setMissing] = useState<ReadonlySet<'from' | 'to'>>(new Set());
  return (
    <form
      className="report-parameters no-print"
      aria-label={t('reports.parameters')}
      noValidate
      onSubmit={(e) => {
        e.preventDefault();
        const empty = emptyFields(values, ['from', 'to']);
        setMissing(empty);
        if (empty.size > 0) focusFirstEmptyDate(e.currentTarget);
        else onRun(values);
      }}
    >
      <DateField id={`${id}-from`} label={t('reports.from')} value={values.from} missing={missing.has('from')} onChange={(v) => setValues((s) => ({ ...s, from: v }))} />
      <DateField id={`${id}-to`} label={t('reports.to')} value={values.to} missing={missing.has('to')} onChange={(v) => setValues((s) => ({ ...s, to: v }))} />
      <div className="field report-accounts">
        <label className="field-label" htmlFor={`${id}-accounts`}>
          {t('reports.accounts')}
        </label>
        <input {...NO_AUTOFILL}
          id={`${id}-accounts`}
          className="input"
          type="text"
          value={values.accounts}
          aria-describedby={`${id}-accounts-hint`}
          onChange={(e) => setValues((v) => ({ ...v, accounts: e.target.value }))}
        />
        <span id={`${id}-accounts-hint`} className="field-help">
          {t('reports.accountsHint')}
        </span>
      </div>
      <button type="submit" className="button button-primary">
        {t('reports.run')}
      </button>
    </form>
  );
}

function AccountRegion({ account, onLine }: { account: GlDetailAccount; onLine: (target: { kind: 'line'; sequence: string; line: number }, title: string) => void }) {
  const { t, locale } = useI18n();
  const headingId = useId();
  const label = account.name ? `${account.account} ${account.name}` : account.account;
  const amount = (value: string) => formatAmount(value, locale, 2);
  return (
    <section className="report-account" aria-labelledby={headingId}>
      <h2 id={headingId} className="section-title">
        <Link to={`/records/account/${encodeURIComponent(account.account)}`}>{label}</Link>
      </h2>
      <ScrollBox label={label}>
        <table className="grid report-table">
          <thead>
            <tr>
              <th scope="col">{t('reports.date')}</th>
              <th scope="col">{t('reports.document')}</th>
              <th scope="col">{t('reports.lineDescription')}</th>
              <th scope="col" data-align="right">
                {t('reports.debit')}
              </th>
              <th scope="col" data-align="right">
                {t('reports.credit')}
              </th>
              <th scope="col" data-align="right">
                {t('reports.balance')}
              </th>
            </tr>
          </thead>
          <tbody>
            <tr data-total="true">
              <th scope="row" colSpan={3}>
                {t('reports.opening')}
              </th>
              <td />
              <td />
              <td data-align="right">{amount(account.opening)}</td>
            </tr>
            {account.lines.length === 0 && (
              <tr>
                <td colSpan={6} className="muted">
                  {t('reports.noLines')}
                </td>
              </tr>
            )}
            {account.lines.map((l) => {
              const credit = l.amount.startsWith('-');
              const unsigned = credit ? l.amount.slice(1) : l.amount;
              const document = l.documentNo ?? `#${l.sequence}`;
              const explain = () => onLine({ kind: 'line', sequence: l.sequence, line: l.index }, t('explain.lineTitle', { document, account: account.account }));
              const button = <ExplainableAmount value={unsigned} label={document} scale={2} onExplain={explain} />;
              return (
                <tr key={`${l.sequence}:${l.index}`}>
                  <th scope="row">{formatDate(l.postingDate, locale)}</th>
                  <td>{l.documentNo ?? ''}</td>
                  <td>
                    {l.description ?? ''}
                    {l.party && (
                      <>
                        {' '}
                        <PartyLink party={l.party} />
                      </>
                    )}
                  </td>
                  <td data-align="right">{credit ? '' : button}</td>
                  <td data-align="right">{credit ? button : ''}</td>
                  <td data-align="right">{amount(l.balance)}</td>
                </tr>
              );
            })}
            <tr data-total="true">
              <th scope="row" colSpan={3}>
                {t('reports.total')}
              </th>
              <td data-align="right">{amount(account.debit)}</td>
              <td data-align="right">{amount(account.credit)}</td>
              <td />
            </tr>
            <tr data-total="true">
              <th scope="row" colSpan={3}>
                {t('reports.closing')}
              </th>
              <td />
              <td />
              <td data-align="right">{amount(account.closing)}</td>
            </tr>
          </tbody>
        </table>
      </ScrollBox>
    </section>
  );
}
