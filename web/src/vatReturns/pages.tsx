import { useEffect, useId, useState } from 'react';
import { Link, useParams } from 'react-router';
import { ApiError } from '../api/http';
import { isVatReturnsClient, VatReturnsRequestError, type TaxPeriodDetail, type TaxPeriodSummary, type VatReturnsClient } from '../api/vatReturns';
import { useAuth } from '../auth/AuthProvider';
import type { TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { localizeError } from '../i18n/serverText';
import { useSession, type Session } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { ScrollBox } from '../widgets/ScrollBox';
import { labelIn, periodText } from './format';
import { PeriodStatus } from './status';
import { VatPeriodView } from './VatPeriodView';

/*
 * The VAT returns pages (spec docs/specs/vat-returns-web.md §6, #373):
 * - `/vat-returns`: the tax periods to file (VR50, VR51);
 * - `/vat-returns/:returnCode/:periodStart`: one period with the preview of its return, explain, download, file and
 *   amend, the filings and the authority's answer, and the reconciliation with the books (VR52-VR62).
 * Each reads the session (`useSession`): its client (also a `VatReturnsClient`), company, catalog, the person's scopes
 * (reporting.read to read) and `permitted` (vat.file-return / vat.amend-return to file). The pages compute no amount:
 * every amount shown is the server's (ADR 0004 §4).
 */

/** The scope that reads VAT returns (spec open question 7). */
export const REPORTING_READ = 'reporting.read';

/** The session's VAT returns client, or null when the person may not read VAT returns (VR51) or the client serves none. */
export function useVatReturns(): { session: Session; client: VatReturnsClient | null } {
  const session = useSession();
  const { user } = useAuth();
  const scopes = session.userScopes ?? user?.scopes ?? [];
  const allowed = scopes.includes(REPORTING_READ);
  return { session, client: allowed && isVatReturnsClient(session.client) ? session.client : null };
}

/** Why the periods or a period could not be shown. */
export type VatFailure = { kind: 'forbidden' } | { kind: 'refused'; errors: TypedError[] } | { kind: 'failed' };

/** A rejected read as a failure; null for an aborted request (the page moved on). */
export function vatFailureOf(error: unknown): VatFailure | null {
  if (error instanceof DOMException && error.name === 'AbortError') return null;
  if (error instanceof VatReturnsRequestError) return error.status === 403 ? { kind: 'forbidden' } : { kind: 'refused', errors: error.errors };
  if (error instanceof ApiError && error.status === 403) return { kind: 'forbidden' };
  return { kind: 'failed' };
}

/** The person may not read VAT returns (VR51). */
export function NoVatPermission() {
  const { t } = useI18n();
  return (
    <div className="page">
      <p className="notice notice-warning">{t('vat.noPermission')}</p>
    </div>
  );
}

/** A failed read: refusals in the UI language, never an error dump. */
export function VatFailureNotice({ failure }: { failure: VatFailure }) {
  const { t, locale } = useI18n();
  const { catalog } = useSession();
  if (failure.kind === 'forbidden') return <p className="notice notice-warning">{t('vat.noPermission')}</p>;
  if (failure.kind === 'failed') {
    return (
      <p className="notice notice-danger" role="alert">
        {t('vat.failed')}
      </p>
    );
  }
  return (
    <div className="notice notice-danger" role="alert">
      {failure.errors.map((error, i) => (
        <p key={`${error.code}-${i}`}>{localizeError(error, catalog.messages, locale).message}</p>
      ))}
    </div>
  );
}

type Periods = { status: 'loading' } | { status: 'loaded'; rows: TaxPeriodSummary[] } | { status: 'failed'; failure: VatFailure };

/** `/vat-returns`: the tax periods to file (VR50). */
export function VatReturnsPage(): React.JSX.Element {
  const { client } = useVatReturns();
  if (!client) return <NoVatPermission />;
  return <PeriodList client={client} />;
}

function PeriodList({ client }: { client: VatReturnsClient }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const titleId = useId();
  useDocumentTitle(t('vat.title'));
  const [periods, setPeriods] = useState<Periods>({ status: 'loading' });
  useEffect(() => {
    const abort = new AbortController();
    setPeriods({ status: 'loading' });
    client.listTaxPeriods(company.id, abort.signal).then(
      (rows) => setPeriods({ status: 'loaded', rows }),
      (error: unknown) => {
        const failure = vatFailureOf(error);
        if (failure) setPeriods({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [client, company.id]);

  if (periods.status === 'failed' && periods.failure.kind === 'forbidden') return <NoVatPermission />;
  return (
    <div className="page">
      <h1 id={titleId} className="page-title">
        {t('vat.title')}
      </h1>
      {periods.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
      {periods.status === 'failed' && <VatFailureNotice failure={periods.failure} />}
      {periods.status === 'loaded' && periods.rows.length === 0 && <p className="empty">{t('vat.empty')}</p>}
      {periods.status === 'loaded' && periods.rows.length > 0 && (
        <ScrollBox>
          <table className="grid" aria-labelledby={titleId}>
            <thead>
              <tr>
                <th scope="col">{t('vat.return')}</th>
                <th scope="col">{t('vat.period')}</th>
                <th scope="col">{t('vat.dueDate')}</th>
                <th scope="col">{t('vat.status')}</th>
              </tr>
            </thead>
            <tbody>
              {periods.rows.map((row) => (
                <tr key={`${row.returnCode}:${row.start}`}>
                  <td>
                    <abbr title={labelIn(row.returnLabels, locale, row.returnCode)}>{row.returnCode}</abbr>
                  </td>
                  <td>
                    <Link to={`/vat-returns/${encodeURIComponent(row.returnCode)}/${encodeURIComponent(row.start)}`}>{periodText(row.start, row.end, locale)}</Link>
                  </td>
                  <td className="numeric">{row.dueDate !== null ? formatDate(row.dueDate, locale) : ''}</td>
                  <td>
                    <PeriodStatus period={row} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </ScrollBox>
      )}
    </div>
  );
}

type Period = { status: 'loading' } | { status: 'loaded'; detail: TaxPeriodDetail } | { status: 'failed'; failure: VatFailure };

/** `/vat-returns/:returnCode/:periodStart`: one period (VR52). */
export function VatPeriodPage(): React.JSX.Element {
  const { returnCode = '', periodStart = '' } = useParams();
  const { client } = useVatReturns();
  if (!client) return <NoVatPermission />;
  return <PeriodPage key={`${returnCode}:${periodStart}`} client={client} returnCode={returnCode} periodStart={periodStart} />;
}

function PeriodPage({ client, returnCode, periodStart }: { client: VatReturnsClient; returnCode: string; periodStart: string }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  const [period, setPeriod] = useState<Period>({ status: 'loading' });
  const [reads, setReads] = useState(0);
  useEffect(() => {
    const abort = new AbortController();
    client.getTaxPeriod(returnCode, periodStart, company.id, abort.signal).then(
      (detail) => setPeriod({ status: 'loaded', detail }),
      (error: unknown) => {
        const failure = vatFailureOf(error);
        if (failure) setPeriod({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [client, company.id, returnCode, periodStart, reads]);

  const title = period.status === 'loaded' ? labelIn(period.detail.returnLabels, locale, period.detail.returnCode) : t('vat.title');
  useDocumentTitle(title);
  if (period.status === 'failed' && period.failure.kind === 'forbidden') return <NoVatPermission />;
  return (
    <div className="page">
      {period.status === 'loading' && (
        <>
          <h1 className="page-title">{t('vat.title')}</h1>
          <p className="muted">{t('app.loading')}</p>
        </>
      )}
      {period.status === 'failed' && (
        <>
          <h1 className="page-title">{t('vat.title')}</h1>
          <VatFailureNotice failure={period.failure} />
          <Link to="/vat-returns">{t('vat.title')}</Link>
        </>
      )}
      {period.status === 'loaded' && <VatPeriodView detail={period.detail} onReread={() => setReads((n) => n + 1)} />}
    </div>
  );
}
