import { useEffect, useId, useMemo, useState, type ReactNode } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { ApiError } from '../api/http';
import { glDetailSearch, ReportRequestError } from '../api/reports';
import type { VatReconciliationClient, VatReconciliationPeriod, VatReconciliationReport as VatReconciliationData } from '../api/vatReconciliation';
import { VatReturnsRequestError, type LabelsByLanguage, type VatReturnsClient } from '../api/vatReturns';
import { useI18n, type MessageKey } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { labelIn, money, periodText } from '../vatReturns/format';
import { Tag, WarningList } from '../widgets';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import {
  addressValue,
  DateField,
  emptyFields,
  FailureNotice,
  failureOf,
  focusFirstEmptyDate,
  isZero,
  ReportActions,
  ReportNotFound,
  useCompanyDates,
  useReportRequest,
  type Failure,
} from './common';
import { csvFileName, downloadCsv, vatReconciliationCsv } from './csv';
import { ACCOUNT_COLUMNS, amendmentDue, checkName, markKey, PERIOD_COLUMNS, statusKey, warnedPeriod } from './vatReconciliationText';

/*
 * The VAT reconciliation across periods at /reports/vat-reconciliation (spec docs/specs/standard-reports.md section 5,
 * SR70-SR73, SR117, SRG2-SRG11, #95): a tax return's declared, filed, booked and ledger figures per period and check, in
 * total, and what moved on the tax accounts. Every figure and the verdict are the server's: the page computes no amount,
 * and nothing but the server's `reconciles: true` looks like success.
 */

/** What the page asks the server: the reconciliation, and the returns to choose from. */
type Client = VatReconciliationClient & Pick<VatReturnsClient, 'listTaxPeriods'>;

interface Params {
  returnCode: string;
  from: string;
  to: string;
}

interface ReturnChoice {
  code: string;
  labels: LabelsByLanguage;
}

type Returns = { status: 'loading' } | { status: 'loaded'; choices: ReturnChoice[] } | { status: 'failed'; failure: Failure };

/** The answer to run `n`. */
type Answer = { n: number; report: VatReconciliationData; failure?: undefined } | { n: number; report?: undefined; failure: Failure };

const addressOf = ({ returnCode, from, to }: Params) => `?${new URLSearchParams({ returnCode, from, to }).toString()}`;

/** The typed 404s a person can act on. */
const REFUSALS_404: readonly string[] = ['vat.return-unknown', 'company.not-found'];

/** Why a read failed; null when it was cancelled. Any 404 but a refusal means the server has no such read (SRG9). */
function readFailure(error: unknown): Failure | null {
  const refused = error instanceof VatReturnsRequestError ? new ReportRequestError(error.message, error.status, error.errors) : error;
  const typed = refused instanceof ReportRequestError;
  if ((typed || refused instanceof ApiError) && refused.status === 404 && !(typed && refused.errors.some((e) => REFUSALS_404.includes(e.code)))) {
    return { kind: 'not-found' };
  }
  return failureOf(refused);
}

/** The company's returns, each once, in the order of its tax periods (SRG2). */
function useReturns(client: Client, companyId: string): Returns {
  const [returns, setReturns] = useState<Returns>({ status: 'loading' });
  useEffect(() => {
    const abort = new AbortController();
    client.listTaxPeriods(companyId, abort.signal).then(
      (periods) => {
        if (abort.signal.aborted) return;
        const choices = new Map(periods.map((p) => [p.returnCode, { code: p.returnCode, labels: p.returnLabels }]));
        setReturns({ status: 'loaded', choices: [...choices.values()] });
      },
      (error: unknown) => {
        const failure = readFailure(error);
        if (failure && !abort.signal.aborted) setReturns({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [client, companyId]);
  return returns;
}

export function VatReconciliationReport({ client }: { client: Client }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const location = useLocation();
  const navigate = useNavigate();
  const dates = useCompanyDates();
  const titleId = useId();
  useDocumentTitle(t('reports.vatReconciliation'));

  const returns = useReturns(client, company.id);
  const choices = returns.status === 'loaded' ? returns.choices : [];
  const search = useMemo(() => new URLSearchParams(location.search), [location.search]);
  // The address's return, else the first one: only then does the report wait for the list.
  const returnCode = addressValue(search, 'returnCode') ?? choices[0]?.code;
  const addressParams = useMemo<Params | null>(
    () =>
      returnCode === undefined
        ? null
        : { returnCode, from: addressValue(search, 'from') ?? dates.monthStart, to: addressValue(search, 'to') ?? dates.monthEnd },
    [returnCode, search, dates],
  );
  const { request, run } = useReportRequest(addressParams);

  // Defaults are written to the address (RN16).
  const missing = (['returnCode', 'from', 'to'] as const).some((name) => addressValue(search, name) === undefined);
  useEffect(() => {
    if (missing && addressParams) navigate({ search: addressOf(addressParams) }, { replace: true });
  }, [missing, addressParams, navigate]);

  const [answer, setAnswer] = useState<Answer | null>(null);
  useEffect(() => {
    if (!request) return;
    const { n, params } = request;
    const abort = new AbortController();
    setAnswer(null);
    client.vatReconciliation(params.returnCode, { from: params.from, to: params.to }, company.id, abort.signal).then(
      (report) => {
        if (!abort.signal.aborted) setAnswer({ n, report });
      },
      (error: unknown) => {
        const failure = readFailure(error);
        if (failure && !abort.signal.aborted) setAnswer({ n, failure });
      },
    );
    return () => abort.abort();
  }, [request, client, company.id]);

  const submit = (params: Params) => {
    run(params);
    const next = addressOf(params);
    if (next !== location.search) navigate({ search: next }, { replace: true });
  };

  // Only the answer to the current run is shown, so a new Run never leaves the earlier figures standing (SRG8).
  const current = request && answer?.n === request.n ? answer : null;
  const report = current?.report;
  const failure = request ? current?.failure : returns.status === 'failed' ? returns.failure : undefined;
  const nothingToFile = !request && returns.status === 'loaded' && choices.length === 0;
  if (failure?.kind === 'not-found') return <ReportNotFound />;

  // A return the list does not name (not read, or not offered) stays the chosen one, by its name once an answer has it.
  const asked = request?.params;
  const unlisted = asked && !choices.some((c) => c.code === asked.returnCode) ? [{ code: asked.returnCode, labels: report?.returnLabels ?? {} }] : [];
  return (
    <div className="page report-page">
      <div className="page-header">
        <h1 id={titleId} className="page-title">
          {t('reports.vatReconciliation')}
        </h1>
        {report && (
          <ReportActions
            onCsv={() => downloadCsv(vatReconciliationCsv(report, locale), csvFileName({ code: `vat-reconciliation-${report.returnCode}`, from: report.from, to: report.to }))}
          />
        )}
      </div>
      {asked && <Parameters params={asked} choices={[...choices, ...unlisted]} onRun={submit} />}
      {report && (
        <p>
          {labelIn(report.returnLabels, locale, report.returnCode)}, <span className="nowrap">{periodText(report.from, report.to, locale)}</span>
        </p>
      )}
      <div>
        {/* One region that stays, so "Loading…" and then the verdict are announced; empty beside a refusal. */}
        <div role="status">
          {!report && !failure && !nothingToFile && <p className="muted">{t('app.loading')}</p>}
          {report && <Verdict report={report} />}
        </div>
        {failure && <FailureNotice failure={failure} nextSteps />}
        {nothingToFile && <p className="empty">{t('vat.empty')}</p>}
      </div>
      {report && report.periods.length > 0 && <Periods report={report} titleId={titleId} />}
      {report && report.accounts.length > 0 && <TaxAccounts report={report} />}
    </div>
  );
}

/**
 * The parameters. The form follows the run that is shown, also when the address changes from outside, and is never
 * mounted anew: the focus stays on Run, or in the field where Enter was pressed (SRG8).
 */
function Parameters({ params, choices, onRun }: { params: Params; choices: ReturnChoice[]; onRun: (params: Params) => void }) {
  const { t, locale } = useI18n();
  const id = useId();
  const [values, setValues] = useState(params);
  const [missing, setMissing] = useState<ReadonlySet<'from' | 'to'>>(new Set());
  const [followed, setFollowed] = useState(params);
  if (params !== followed) {
    setFollowed(params);
    setValues(params);
    setMissing(new Set());
  }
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
      <div className="field report-return">
        <label className="field-label" htmlFor={`${id}-return`}>
          {t('vat.return')}
        </label>
        <select {...NO_AUTOFILL} id={`${id}-return`} className="input" value={values.returnCode} onChange={(e) => setValues((v) => ({ ...v, returnCode: e.target.value }))}>
          {choices.map((c) => (
            <option key={c.code} value={c.code}>
              {labelIn(c.labels, locale, c.code)}
            </option>
          ))}
        </select>
      </div>
      <DateField id={`${id}-from`} label={t('reports.from')} value={values.from} missing={missing.has('from')} onChange={(from) => setValues((v) => ({ ...v, from }))} />
      <DateField id={`${id}-to`} label={t('reports.to')} value={values.to} missing={missing.has('to')} onChange={(to) => setValues((v) => ({ ...v, to }))} />
      <button type="submit" className="button button-primary">
        {t('reports.run')}
      </button>
    </form>
  );
}

const periodPath = (report: VatReconciliationData, period: VatReconciliationPeriod) =>
  `/vat-returns/${encodeURIComponent(report.returnCode)}/${encodeURIComponent(period.start)}`;

/** The G/L detail of `accounts` from the first to the last day given. */
const glDetailPath = (accounts: readonly string[], from: string, to: string) =>
  `/reports/gl-detail?${glDetailSearch({ from, to, accounts: accounts.join(',') }).toString()}`;

/** Whether the return reconciles, as the server says it, and why not (SRG4). */
function Verdict({ report }: { report: VatReconciliationData }) {
  const { t, locale } = useI18n();
  const failing = report.periods.flatMap((p) => p.checks).filter((c) => !c.reconciles).length;
  return (
    <>
      <div className={`notice ${report.reconciles ? 'notice-success' : 'notice-warning'}`}>
        <p className="vat-reconciliation-verdict">{t(report.reconciles ? 'vat.reconciled' : 'vat.notReconciled')}</p>
        {failing > 0 && <p>{t('vat.failingChecks', { count: failing })}</p>}
      </div>
      <WarningList
        warnings={report.warnings}
        title={null}
        variant="inline"
        link={(warning) => {
          const period = warnedPeriod(report, warning);
          return period && <Link to={periodPath(report, period)}>{periodText(period.start, period.end, locale)}</Link>;
        }}
      />
    </>
  );
}

function Headers({ columns, text }: { columns: readonly MessageKey[]; text: readonly MessageKey[] }) {
  const { t } = useI18n();
  return (
    <thead>
      <tr>
        {columns.map((column) => (
          <th key={column} scope="col" {...(text.includes(column) ? {} : { 'data-align': 'right' })}>
            {t(column)}
          </th>
        ))}
      </tr>
    </thead>
  );
}

/** An amount: empty when the server does not know it, never a zero. With `to` a non-zero one links there. */
function AmountCell({ value, to, title }: { value: string | null; to?: string | undefined; title?: string }) {
  const { locale } = useI18n();
  const text = value === null ? '' : money(value, locale);
  return (
    <td data-align="right">
      {value !== null && to !== undefined && !isZero(value) ? (
        <Link to={to} title={title}>
          {text}
        </Link>
      ) : (
        text
      )}
    </td>
  );
}

const EmptyCells = ({ count }: { count: number }) => Array.from({ length: count }, (_, i) => <td key={i} />);

/** The rows per period and check, then the totals (SRG5). Each states its period, so a row can be read alone. */
function Periods({ report, titleId }: { report: VatReconciliationData; titleId: string }) {
  const { t, locale } = useI18n();
  const accountsOf = new Map(report.accounts.map((a) => [a.code, a.accounts]));
  const row = (period: VatReconciliationPeriod, key: string, cells: ReactNode, reconciles?: boolean) => (
    <tr key={key} data-reconciles={reconciles}>
      <th scope="row">
        <Link to={periodPath(report, period)}>{periodText(period.start, period.end, locale)}</Link>
      </th>
      <td className="vat-reconciliation-text">
        <Tag>{t(statusKey(period))}</Tag>
        {amendmentDue(report, period) && (
          <>
            {' '}
            <div>
              <Tag tone="warning">{t('vat.status.amendmentDue')}</Tag>
            </div>
          </>
        )}
      </td>
      {cells}
    </tr>
  );
  return (
    <ScrollBox>
      <table className="grid report-table vat-reconciliation-table" aria-labelledby={titleId}>
        <Headers columns={PERIOD_COLUMNS} text={['vat.period', 'vat.status', 'vat.check', 'vat.reconciles']} />
        <tbody>
          {report.periods.flatMap((period) => {
            if (period.checks.length === 0) return [row(period, period.start, <EmptyCells count={PERIOD_COLUMNS.length - 2} />)];
            return period.checks.map((check) => {
              const accounts = accountsOf.get(check.code);
              const cells = (
                <>
                  <th scope="row" className="vat-reconciliation-text">
                    {labelIn(check.labels, locale, check.code)}
                  </th>
                  <AmountCell value={check.declared} />
                  <AmountCell value={check.filed} />
                  <AmountCell value={check.booked} />
                  <AmountCell value={check.ledger} />
                  <AmountCell value={check.boxDifference} to={periodPath(report, period)} title={t('vat.boxes')} />
                  <AmountCell value={check.ledgerDifference} to={accounts && glDetailPath(accounts, period.start, period.end)} title={t('reports.glDetail')} />
                  <AmountCell value={check.allowance} />
                  <td className="vat-reconciliation-text">{t(markKey(check))}</td>
                </>
              );
              return row(period, `${period.start}/${check.code}`, cells, check.reconciles);
            });
          })}
          {report.totals.map((total) => (
            <tr key={total.code} data-total="true">
              <th scope="row">{t('reports.total')}</th>
              <td />
              <th scope="row" className="vat-reconciliation-text">
                {checkName(report, total.code, locale)}
              </th>
              <AmountCell value={total.declared} />
              <AmountCell value={total.filed} />
              <AmountCell value={total.booked} />
              <AmountCell value={total.ledger} />
              <EmptyCells count={4} />
            </tr>
          ))}
        </tbody>
      </table>
    </ScrollBox>
  );
}

/**
 * What moved on each check's accounts over the periods shown, by posting date. The G/L detail it links to covers the same
 * days, so it opens and closes with the same balances (SR63, SR67).
 */
function TaxAccounts({ report }: { report: VatReconciliationData }) {
  const { t, locale } = useI18n();
  const id = useId();
  const [first, last] = [report.periods[0], report.periods.at(-1)];
  return (
    <>
      <h2 id={id} className="section-title">
        {t('vat.taxAccounts')}
      </h2>
      <p className="field-help">{t('vat.glDetailDates')}</p>
      <ScrollBox>
        <table className="grid report-table vat-reconciliation-table" aria-labelledby={id}>
          <Headers columns={ACCOUNT_COLUMNS} text={['vat.check', 'reports.accounts']} />
          <tbody>
            {report.accounts.map((a) => (
              <tr key={a.code}>
                <th scope="row" className="vat-reconciliation-text">
                  {checkName(report, a.code, locale)}
                </th>
                <td>
                  {first && last ? (
                    <Link to={glDetailPath(a.accounts, first.start, last.end)} title={t('reports.glDetail')}>
                      {a.accounts.join(', ')}
                    </Link>
                  ) : (
                    a.accounts.join(', ')
                  )}
                </td>
                <AmountCell value={a.opening} />
                <AmountCell value={a.movement} />
                <AmountCell value={a.settlements} />
                <AmountCell value={a.closing} />
                <AmountCell value={a.ledger} />
                <AmountCell value={a.taxDateDifference} />
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
    </>
  );
}
