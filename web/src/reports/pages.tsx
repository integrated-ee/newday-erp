import { useEffect, useId, useState } from 'react';
import { Link, useParams } from 'react-router';
import type { ReportCatalogEntry } from '../api/reports';
import { isVatReconciliationClient } from '../api/vatReconciliation';
import { isVatReturnsClient } from '../api/vatReturns';
import { useI18n } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { AgedReport } from './AgedReport';
import { reportName } from './captions';
import { FailureNotice, failureOf, NoPermission, ReportNotFound, useReports, type Failure } from './common';
import { GlDetailReport } from './GlDetailReport';
import { StatementReport } from './StatementReport';
import { VatReconciliationReport } from './VatReconciliationReport';

/*
 * The report pages (spec docs/specs/reports-and-navigation-ui.md sections 2-5, #365):
 * - `/reports`: the catalogue (RN10, RN11);
 * - `/reports/run/:code`: a statement (RN12-RN24);
 * - `/reports/gl-detail`: the G/L detail (RN30-RN33);
 * - `/reports/aged/:kind`: aged receivables or payables (RN40-RN44);
 * - `/reports/vat-reconciliation`: the VAT reconciliation across periods (spec standard-reports section 5, #95).
 * Each reads the session (`useSession`): its client (a `ReportsClient`), company, catalog and the person's scopes. A
 * person without reporting.read is told so and nothing is asked (RN11).
 */

/** Where a catalogue entry opens. */
export function reportPath(entry: ReportCatalogEntry): string {
  switch (entry.kind) {
    case 'gl-detail':
      return '/reports/gl-detail';
    case 'aged-receivables':
      return '/reports/aged/receivables';
    case 'aged-payables':
      return '/reports/aged/payables';
    case 'vat-reconciliation':
      return '/reports/vat-reconciliation';
    default:
      return `/reports/run/${encodeURIComponent(entry.code ?? '')}`;
  }
}

type Catalogue = { status: 'loading' } | { status: 'loaded'; entries: ReportCatalogEntry[] } | { status: 'failed'; failure: Failure };

/** `/reports`: the reports the company can run (RN10). */
export function ReportsPage(): React.JSX.Element {
  const { client, allowed } = useReports();
  if (!allowed || !client) return <NoPermission />;
  return <ReportList />;
}

function ReportList() {
  const { t, locale } = useI18n();
  const { client } = useReports();
  const { company } = useSession();
  const titleId = useId();
  useDocumentTitle(t('reports.title'));
  const [catalogue, setCatalogue] = useState<Catalogue>({ status: 'loading' });
  useEffect(() => {
    if (!client) return;
    const abort = new AbortController();
    setCatalogue({ status: 'loading' });
    client.listReports(company.id, abort.signal).then(
      (entries) => setCatalogue({ status: 'loaded', entries }),
      (error: unknown) => {
        const failure = failureOf(error);
        if (failure) setCatalogue({ status: 'failed', failure });
      },
    );
    return () => abort.abort();
  }, [client, company.id]);

  return (
    <div className="page">
      <h1 id={titleId} className="page-title">
        {t('reports.title')}
      </h1>
      {catalogue.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
      {catalogue.status === 'failed' && <FailureNotice failure={catalogue.failure} />}
      {catalogue.status === 'loaded' && (
        <ul className="report-list" aria-labelledby={titleId}>
          {catalogue.entries.map((entry) => (
            <li key={`${entry.kind}:${entry.code ?? ''}`}>
              <Link to={reportPath(entry)}>{reportName(entry, locale)}</Link>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/** `/reports/run/:code`: a statement with its period or date in the address (RN12). */
export function StatementReportPage(): React.JSX.Element {
  const { code = '' } = useParams();
  const { client, allowed } = useReports();
  if (!allowed || !client) return <NoPermission />;
  return <StatementReport key={code} code={code} client={client} />;
}

/** `/reports/gl-detail`: the G/L detail (RN30). */
export function GlDetailReportPage(): React.JSX.Element {
  const { client, allowed } = useReports();
  if (!allowed || !client) return <NoPermission />;
  return <GlDetailReport client={client} />;
}

/** `/reports/aged/:kind`: aged receivables or payables (RN40); any other kind is not a report (RN18). */
export function AgedReportPage(): React.JSX.Element {
  const { kind = '' } = useParams();
  const { client, allowed } = useReports();
  if (!allowed || !client) return <NoPermission />;
  if (kind !== 'receivables' && kind !== 'payables') return <ReportNotFound />;
  return <AgedReport key={kind} kind={kind} client={client} />;
}

/** `/reports/vat-reconciliation`: the VAT reconciliation across periods (spec standard-reports SR70-SR73, #95). */
export function VatReconciliationReportPage(): React.JSX.Element {
  const { session, allowed } = useReports();
  const { client } = session;
  if (!allowed || !isVatReconciliationClient(client) || !isVatReturnsClient(client)) return <NoPermission />;
  return <VatReconciliationReport client={client} />;
}
