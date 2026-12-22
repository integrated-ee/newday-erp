import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useNavigate } from 'react-router';
import { ApiError } from '../api/http';
import { isReportsClient, ReportRequestError, type DimensionFilter, type PartyRef, type ReportsClient } from '../api/reports';
import { useAuth } from '../auth/AuthProvider';
import type { ExplainTarget, TypedError } from '../contracts/types';
import { companyToday } from '../format/date';
import { useI18n } from '../i18n';
import { localizeWarning } from '../i18n/serverText';
import { LazyExplainPanel } from '../records/lazy';
import { useSession, type Session } from '../shell/session';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/*
 * What the report pages share (spec docs/specs/reports-and-navigation-ui.md sections 2-5, #365): the access check
 * (reporting.read), the defaults in the company's time zone, the parameters every report passes through from the
 * address (knownAt, dimension), refusals in the UI language, party links and the record explain panel on a journal line.
 */

/** The scope every report route needs (reporting spec R80). */
export const REPORTING_READ = 'reporting.read';

/** The G/L detail's page size (spec open question 13). */
export const GL_PAGE_SIZE = 200;

/** The session's reports client, or null when the person may not read reports (RN11) or the client serves none. */
export function useReports(): { session: Session; client: ReportsClient | null; allowed: boolean } {
  const session = useSession();
  const { user } = useAuth();
  const scopes = session.userScopes ?? user?.scopes ?? [];
  const allowed = scopes.includes(REPORTING_READ);
  return { session, allowed, client: isReportsClient(session.client) ? session.client : null };
}

/** Why a report could not be shown. */
export type Failure =
  | { kind: 'forbidden' }
  | { kind: 'not-found' }
  | { kind: 'refused'; errors: TypedError[]; retryAfterSeconds?: number }
  | { kind: 'failed' };

/** A rejected report request as a failure; null for an aborted request (the page moved on). */
export function failureOf(error: unknown): Failure | null {
  if (error instanceof DOMException && error.name === 'AbortError') return null;
  if (error instanceof ReportRequestError) {
    if (error.status === 403) return { kind: 'forbidden' };
    if (error.status === 404 && error.errors.some((e) => e.code === 'report.not-found')) return { kind: 'not-found' };
    return { kind: 'refused', errors: error.errors, retryAfterSeconds: error.retryAfterSeconds };
  }
  if (error instanceof ApiError && error.status === 403) return { kind: 'forbidden' };
  return { kind: 'failed' };
}

/** The person may not read reports (RN11). */
export function NoPermission() {
  const { t } = useI18n();
  return (
    <div className="page">
      <p className="notice notice-warning">{t('reports.noPermission')}</p>
    </div>
  );
}

/** An unknown report (RN18), with the way back to the list of reports. */
export function ReportNotFound() {
  const { t } = useI18n();
  return (
    <div className="page">
      <p className="notice notice-warning">{t('reports.notFound')}</p>
      <Link to="/reports">{t('reports.backToReports')}</Link>
    </div>
  );
}

/**
 * A failure inside a report page: refusals in the UI language, never an error dump. With `nextSteps` each refusal's next
 * step follows its text; when the server said how long to wait, that is the next step (spec standard-reports SRG7).
 */
export function FailureNotice({ failure, nextSteps = false }: { failure: Failure; nextSteps?: boolean }) {
  const { t, locale } = useI18n();
  const { catalog } = useSession();
  if (failure.kind === 'forbidden') return <p className="notice notice-warning">{t('reports.noPermission')}</p>;
  if (failure.kind === 'not-found') {
    return (
      <div className="notice notice-warning">
        <p>{t('reports.notFound')}</p>
        <Link to="/reports">{t('reports.backToReports')}</Link>
      </div>
    );
  }
  if (failure.kind === 'failed') {
    return (
      <p className="notice notice-danger" role="alert">
        {t('reports.failed')}
      </p>
    );
  }
  const seconds = failure.retryAfterSeconds;
  return (
    <div className="notice notice-danger" role="alert">
      {failure.errors.map((error, i) => {
        const { message, nextStep } = localizeWarning(error, catalog.messages, locale);
        return <p key={`${error.code}-${i}`}>{nextSteps && seconds === undefined && nextStep !== null ? `${message} ${nextStep}` : message}</p>;
      })}
      {nextSteps && seconds !== undefined && <p>{t('reports.tryAgainIn', { seconds })}</p>}
    </div>
  );
}

/** True for a zero amount, however many decimals the server wrote. */
export const isZero = (value: string) => /^-?0*(\.0*)?$/.test(value);

/** Today and this month in the company's time zone (RN16): the defaults a report without dates runs for. */
export function useCompanyDates(): { today: string; monthStart: string; monthEnd: string } {
  const { company } = useSession();
  return useMemo(() => {
    const today = companyToday(company.timeZone);
    const [y, m] = today.split('-').map(Number) as [number, number];
    const last = new Date(Date.UTC(y, m, 0)).getUTCDate();
    const month = today.slice(0, 7);
    return { today, monthStart: `${month}-01`, monthEnd: `${month}-${String(last).padStart(2, '0')}` };
  }, [company.timeZone]);
}

/** A non-empty parameter of the address, or undefined. */
export function addressValue(search: URLSearchParams, name: string): string | undefined {
  const value = search.get(name);
  return value !== null && value.trim() !== '' ? value.trim() : undefined;
}

/** What every report passes through from the address unchanged (RN19): `knownAt` and the `dimension=CODE:VALUE` filters. */
export interface ReadOptions {
  knownAt?: string;
  dimensions?: DimensionFilter[];
}

export function readOptions(search: URLSearchParams): ReadOptions {
  const knownAt = addressValue(search, 'knownAt');
  const dimensions = search.getAll('dimension').flatMap((text) => {
    const colon = text.indexOf(':');
    return colon > 0 && colon < text.length - 1 ? [{ dimension: text.slice(0, colon), value: text.slice(colon + 1) }] : [];
  });
  return { ...(knownAt !== undefined ? { knownAt } : {}), ...(dimensions.length > 0 ? { dimensions } : {}) };
}

/** The "As known at" and dimension lines of a report whose address names them (RN19). */
export function ReadOptionsNote({ options }: { options: ReadOptions }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  if (options.knownAt === undefined && !options.dimensions?.length) return null;
  return (
    <div className="report-read-options">
      {options.knownAt !== undefined && <p>{t('reports.knownAt', { time: formatInstant(options.knownAt, locale, company.timeZone) })}</p>}
      {options.dimensions?.map((d) => (
        <p key={`${d.dimension}:${d.value}`}>{t('reports.dimension', { dimension: d.dimension, value: d.value })}</p>
      ))}
    </div>
  );
}

function formatInstant(instant: string, locale: 'et' | 'en', timeZone: string | null | undefined): string {
  const date = new Date(instant);
  if (Number.isNaN(date.getTime())) return instant;
  const options: Intl.DateTimeFormatOptions = { year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' };
  let parts: Intl.DateTimeFormatPart[];
  try {
    parts = new Intl.DateTimeFormat('en-GB', { ...options, ...(timeZone ? { timeZone } : {}) }).formatToParts(date);
  } catch {
    // A zone the browser does not know must not break the page: the browser's zone, as todayInTimeZone does.
    parts = new Intl.DateTimeFormat('en-GB', options).formatToParts(date);
  }
  const part = (type: Intl.DateTimeFormatPartTypes) => parts.find((p) => p.type === type)?.value ?? '';
  const day = locale === 'et' ? `${part('day')}.${part('month')}.${part('year')}` : `${part('year')}-${part('month')}-${part('day')}`;
  return `${day} ${part('hour')}:${part('minute')}:${part('second')}`;
}

/** A journal line's party: a link named by its record type (Customer / Klient); plain text when no record shows it (RN20). */
export function PartyLink({ party }: { party: PartyRef }) {
  const { text } = useI18n();
  const { catalog } = useSession();
  const record = (catalog.records ?? []).find((r) => r.entity === party.kind);
  if (!record) return <span className="muted">{`${party.kind} ${party.id}`}</span>;
  return <Link to={`/records/${encodeURIComponent(party.kind)}/${encodeURIComponent(party.id)}`}>{text(record.label)}</Link>;
}

/** The record explain panel on a journal line (RN23, RN33): `open(target, title)` shows it. */
export function useLineExplain(): { open: (target: ExplainTarget, title: string) => void; panel: React.JSX.Element } {
  const { client, company, catalog, commandLabel } = useSession();
  const navigate = useNavigate();
  const [shown, setShown] = useState<{ target: ExplainTarget; title: string } | null>(null);
  const panel = (
    <LazyExplainPanel
      target={shown?.target ?? null}
      title={shown?.title ?? ''}
      client={client}
      companyId={company.id}
      records={catalog.records ?? []}
      commandLabel={commandLabel}
      onOpenRecord={(entity, id) => navigate(`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`)}
      onClose={() => setShown(null)}
    />
  );
  return { open: (target, title) => setShown({ target, title }), panel };
}

/** Print and Download CSV (RN50, RN51); left out of the printout. */
export function ReportActions({ onCsv, csvBusy = false }: { onCsv?: () => void; csvBusy?: boolean }) {
  const { t } = useI18n();
  return (
    <div className="button-row report-actions no-print">
      <button type="button" className="button" onClick={() => window.print()}>
        {t('reports.print')}
      </button>
      {onCsv && (
        <button
          type="button"
          className="button"
          aria-disabled={csvBusy || undefined}
          aria-busy={csvBusy || undefined}
          onClick={() => {
            // Busy: the click is ignored, the button keeps the focus (review m5).
            if (!csvBusy) onCsv();
          }}
        >
          {t('reports.downloadCsv')}
        </button>
      )}
    </div>
  );
}

/**
 * The run a report page shows (RN16, RN17): taken from the address when it changes, and set again by Run, which
 * also reruns the same parameters. `n` tells runs apart, so the page asks once per run.
 */
export function useReportRequest<P>(addressParams: P | null): { request: { key: string; params: P; n: number } | null; run: (params: P) => void } {
  const key = addressParams === null ? null : JSON.stringify(addressParams);
  const [request, setRequest] = useState<{ key: string; params: P; n: number } | null>(() => (addressParams === null ? null : { key: key!, params: addressParams, n: 1 }));
  useEffect(() => {
    if (key === null || addressParams === null) return;
    setRequest((r) => (r && r.key === key ? r : { key, params: addressParams, n: (r?.n ?? 0) + 1 }));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- keyed on the parameters' value, not their identity
  }, [key]);
  const run = useCallback((params: P) => setRequest((r) => ({ key: JSON.stringify(params), params, n: (r?.n ?? 0) + 1 })), []);
  return { request, run };
}

/**
 * A report's date field (native date input, ISO value). An empty field is refused where it stands (review of #365,
 * minor 3): the form asks nothing until every date is filled in.
 */
export function DateField({ id, label, value, missing, onChange }: { id: string; label: string; value: string; missing: boolean; onChange: (value: string) => void }) {
  const { t } = useI18n();
  return (
    <div className="field" data-invalid={missing || undefined}>
      <label className="field-label" htmlFor={id}>
        {label}
      </label>
      <input {...NO_AUTOFILL}
        id={id}
        className="input"
        type="date"
        value={value}
        aria-invalid={missing || undefined}
        {...(missing ? { 'aria-describedby': `${id}-error` } : {})}
        onChange={(e) => onChange(e.target.value)}
      />
      {missing && (
        <div id={`${id}-error`} className="field-errors" role="alert">
          <div className="field-error-message">{t('reports.dateRequired')}</div>
        </div>
      )}
    </div>
  );
}

/** Moves the focus to the first empty date field of a report's form, so a refused Run says where (review m3). */
export function focusFirstEmptyDate(form: HTMLFormElement): void {
  [...form.querySelectorAll<HTMLInputElement>('input[type="date"]')].find((input) => input.value.trim() === '')?.focus();
}

/** The names of the empty fields among `values`. */
export function emptyFields<K extends string>(values: Record<K, string>, names: readonly K[]): Set<K> {
  return new Set(names.filter((name) => values[name].trim() === ''));
}
