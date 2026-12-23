import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import {
  annualReportFilePath,
  filedFiles,
  isAnnualReportsClient,
  type AnnualReportFilingSummary,
  type AnnualReportFiscalYear,
  type AnnualReportList,
  type AnnualReportPreview,
  type AnnualReportsClient,
} from '../api/annualReports';
import { isDownloadClient } from '../api/downloads';
import { useAuth } from '../auth/AuthProvider';
import type { TypedError } from '../contracts/types';
import { companyToday, formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { saveBlob } from '../records/DocumentSections';
import { REPORTING_READ } from '../reports/common';
import { LeaveDialog, LeaveGuard } from '../shell/LeaveGuard';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { labelIn, periodText } from '../vatReturns/format';
import { oneId, outcomeOf, sessionBoundIds, spendsIds } from '../views/commandIds';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ComparativesTab } from './ComparativesTab';
import { ConfirmDialog, FailureNotice, failureOf, ForbiddenNotice, MessageList, RECORD_FILING, SelectField, SET_COMPARATIVES, SET_MAPPING, type Failure, type NextAction, type OnUnsaved } from './common';
import { MappingTab, type FocusedAccount } from './MappingTab';
import { StatementsTab } from './StatementsTab';

/*
 * The Annual report page (spec docs/specs/annual-report.md section 7, #89), at `/annual-report`: the statements of a
 * fiscal year with what is wrong above them and every amount explainable (AR60, AR61), the mapping of the accounts (AR63),
 * the prior year's figures as entered (AR64), the file to upload (AR62), and the record that a person filed it (AR65,
 * AR71, AR72). It reads the session: its client (an `AnnualReportsClient`), the company, the catalogue, the person's scopes
 * (reporting.read) and `permitted` (the three commands). Every amount shown is the server's; only the totals of figures
 * being typed are computed here (./totals).
 */

/** `/annual-report`, the page view `reporting.annual-report` (AR60). */
export function AnnualReportPage(): React.JSX.Element {
  const session = useSession();
  const { user } = useAuth();
  const scopes = session.userScopes ?? user?.scopes ?? [];
  if (!scopes.includes(REPORTING_READ) || !isAnnualReportsClient(session.client)) return <NoPermission />;
  return <Report client={session.client} />;
}

function NoPermission() {
  return (
    <div className="page">
      <ForbiddenNotice />
    </div>
  );
}

/** The ended years newest first, then the ones still running: the first is the year to report on. */
function byUse(years: readonly AnnualReportFiscalYear[]): AnnualReportFiscalYear[] {
  return [...years].sort((a, b) => Number(b.ended) - Number(a.ended) || b.start.localeCompare(a.start));
}

/** The day before an ISO date. */
function dayBefore(date: string): string {
  const [y, m, d] = date.split('-').map(Number) as [number, number, number];
  return new Date(Date.UTC(y, m - 1, d - 1)).toISOString().slice(0, 10);
}

/** A read. What was loaded stays when reading it again fails (#959), with the `failure` of the last read. */
type Loaded<T> = { status: 'loading' } | { status: 'loaded'; value: T; failure?: Failure } | { status: 'failed'; failure: Failure };

const failureIn = (read: Loaded<unknown>): Failure | undefined => (read.status === 'loading' ? undefined : read.failure);
const failed = <T,>(before: Loaded<T>, failure: Failure): Loaded<T> => (before.status === 'loaded' ? { ...before, failure } : { status: 'failed', failure });

/** A report read, with the address it was read for: another year's report is never shown under this one's name. */
interface PreviewRead {
  key: string;
  state: Loaded<AnnualReportPreview>;
}

type Tab = 'statements' | 'mapping' | 'comparatives';

interface Chosen {
  definition?: string | undefined;
  year?: string | undefined;
}

/** A list read again, with what it no longer has of the one before: the year and form shown stay, and so does the work on them. */
function withEarlier(before: Loaded<AnnualReportList>, now: AnnualReportList): AnnualReportList {
  if (before.status !== 'loaded') return now;
  return {
    ...now,
    definitions: [...now.definitions, ...before.value.definitions.filter((d) => !now.definitions.some((n) => n.code === d.code))],
    fiscalYears: [...now.fiscalYears, ...before.value.fiscalYears.filter((y) => !now.fiscalYears.some((n) => n.start === y.start))],
  };
}

function Report({ client }: { client: AnnualReportsClient }) {
  const { t, locale } = useI18n();
  const { company } = useSession();
  useDocumentTitle(t('annualReport.title'));

  const [list, setList] = useState<Loaded<AnnualReportList>>({ status: 'loading' });
  const [listReads, setListReads] = useState(0);
  const [reading, setReading] = useState({ list: true, report: true });
  const [chosen, setChosen] = useState<Chosen>({});
  const [preview, setPreview] = useState<PreviewRead | null>(null);
  const [reads, setReads] = useState(0);
  const [tab, setTab] = useState<Tab>('statements');
  const [unsaved, setUnsaved] = useState({ mapping: false, comparatives: false });
  const onUnsaved = useCallback<OnUnsaved>((work, value) => setUnsaved((before) => (before[work] === value ? before : { ...before, [work]: value })), []);
  const dirty = unsaved.mapping || unsaved.comparatives;
  /** The report form or fiscal year chosen while something is unsaved: it waits for the person's answer. */
  const [asked, setAsked] = useState<Chosen | null>(null);
  const choose = (next: Chosen) => (dirty ? setAsked(next) : move(next));
  const move = (next: Chosen) => {
    setAsked(null);
    setChosen((c) => ({ ...c, ...next }));
  };
  // Saved while the question was open: nothing would be lost, so it goes on, as the guard of links does.
  useEffect(() => {
    if (asked !== null && !dirty) move(asked);
  }, [asked, dirty]);
  const question = { title: t('annualReport.leave.title'), message: t('annualReport.leave.message'), area: '.page' };

  useEffect(() => {
    const abort = new AbortController();
    const put = (next: (before: Loaded<AnnualReportList>) => Loaded<AnnualReportList>) => {
      if (abort.signal.aborted) return;
      setReading((r) => ({ ...r, list: false }));
      setList(next);
    };
    setReading((r) => ({ ...r, list: true }));
    client.listAnnualReports(company.id, abort.signal).then(
      (value) => {
        put((before) => ({ status: 'loaded', value: withEarlier(before, value) }));
        // The year and form shown first are chosen: a list read again in another order does not move the page (#988).
        if (!abort.signal.aborted) setChosen((c) => ({ definition: c.definition ?? value.definitions[0]?.code, year: c.year ?? byUse(value.fiscalYears)[0]?.start }));
      },
      (error: unknown) => put((before) => failed(before, failureOf(error))),
    );
    return () => abort.abort();
  }, [client, company.id, listReads]);

  const definitions = list.status === 'loaded' ? list.value.definitions : [];
  const years = useMemo(() => (list.status === 'loaded' ? byUse(list.value.fiscalYears) : []), [list]);
  const definition = (definitions.find((d) => d.code === chosen.definition) ?? definitions[0])?.code;
  const year = years.find((y) => y.start === chosen.year) ?? years[0];
  const start = year?.start;
  // The mapping's prior amounts are always the books' (AR63): of the fiscal year that ended just before this one, if any.
  const booksPrior = start === undefined ? null : (years.find((y) => y.end === dayBefore(start)) ?? null);
  // The filing date is the company's today: the form in force on it applies (decision 11).
  const on = companyToday(company.timeZone);
  const key = `${definition}:${start}`;

  useEffect(() => {
    if (definition === undefined || start === undefined) return;
    const abort = new AbortController();
    const address = `${definition}:${start}`;
    const put = (next: (before: Loaded<AnnualReportPreview>) => Loaded<AnnualReportPreview>) => {
      if (abort.signal.aborted) return;
      setReading((r) => ({ ...r, report: false }));
      setPreview((before) => ({ key: address, state: next(before?.key === address ? before.state : { status: 'loading' }) }));
    };
    setReading((r) => ({ ...r, report: true }));
    // Read again for the same year (after a change, or a failed read): what was shown stays until the new answer is here.
    setPreview((before) => (before?.key === address ? before : { key: address, state: { status: 'loading' } }));
    client.getAnnualReport(definition, start, on, company.id, abort.signal).then(
      (value) => put(() => ({ status: 'loaded', value })),
      (error: unknown) => put((before) => failed(before, failureOf(error))),
    );
    return () => abort.abort();
  }, [client, company.id, definition, start, on, reads]);

  const shown: Loaded<AnnualReportPreview> = preview?.key === key ? preview.state : { status: 'loading' };
  const listFailure = failureIn(list);
  const reportFailure = failureIn(shown);
  // The heading stays whatever the page shows: the focus comes here when *Try again* has done its work.
  const heading = (
    <h1 className="page-title" tabIndex={-1}>
      {t('annualReport.title')}
    </h1>
  );
  if (listFailure?.kind === 'forbidden' || reportFailure?.kind === 'forbidden') {
    return (
      <div className="page">
        {heading}
        <ForbiddenNotice />
      </div>
    );
  }
  // One notice for both reads: *Try again* repeats the ones that failed.
  const failure = listFailure ?? reportFailure;
  const retry = () => {
    if (listFailure !== undefined) setListReads((n) => n + 1);
    if (reportFailure !== undefined) setReads((n) => n + 1);
  };
  const empty = list.status === 'loaded' ? (definitions.length === 0 ? t('annualReport.none') : years.length === 0 ? t('annualReport.noYears') : null) : null;

  return (
    <div className="page">
      {heading}
      <LeaveGuard dirty={dirty} {...question} />
      <LeaveDialog
        open={asked !== null}
        onStay={() => setAsked(null)}
        onLeave={() => asked !== null && move(asked)}
        {...question}
      />
      {list.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
      {failure !== undefined && (
        <FailureNotice
          failure={failure}
          reading={(listFailure !== undefined && reading.list) || (reportFailure !== undefined && reading.report)}
          stale={shown.status === 'loaded' ? t('annualReport.stale') : undefined}
          onRetry={retry}
        />
      )}
      {empty !== null && <p className="empty">{empty}</p>}
      {definition !== undefined && year !== undefined && (
        <>
          <div className="report-parameters annual-report-parameters">
            {definitions.length > 1 && (
              <SelectField
                label={t('annualReport.definition')}
                value={definition}
                options={definitions.map((d) => ({ value: d.code, text: labelIn(d.labels, locale, d.code) }))}
                onChange={(code) => choose({ definition: code })}
              />
            )}
            <SelectField
              label={t('annualReport.fiscalYear')}
              value={year.start}
              options={years.map((y) => ({ value: y.start, text: `${periodText(y.start, y.end, locale)}${y.ended ? '' : ` (${t('annualReport.notEnded')})`}` }))}
              onChange={(value) => choose({ year: value })}
            />
          </div>
          {shown.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
          {shown.status === 'loaded' && (
            <YearReport
              key={key}
              client={client}
              preview={shown.value}
              form={labelIn(definitions.find((d) => d.code === definition)?.labels ?? {}, locale, definition)}
              stale={failure !== undefined}
              booksPrior={booksPrior}
              filings={year.filings.filter((f) => f.definition === definition)}
              tab={tab}
              onTab={setTab}
              onReread={() => setReads((n) => n + 1)}
              onUnsaved={onUnsaved}
              onFiled={() => {
                setListReads((n) => n + 1);
                setReads((n) => n + 1);
              }}
            />
          )}
        </>
      )}
    </div>
  );
}

/** A filing simulated and waiting for the person's confirmation. */
interface PendingFiling {
  /** The payload without its id: what its command id is bound to (commandIds.ts). */
  key: string;
  payload: { commandId: string; definition: string; fiscalYearStart: string; on: string; expectedHash: string };
  fileName: string;
  /** The number the simulated event has; the committed one is told afterwards. */
  filingNo: string;
  failed: boolean;
  /** The person states that this file was uploaded; asked again each time the dialog opens. */
  uploaded: boolean;
}

/**
 * The hashes of the files saved from this page, by the session's client: opening another page and coming back does not
 * forget them, signing in again does. Only a warning rests on it (AR65).
 */
const DOWNLOADED = new WeakMap<object, Set<string>>();

/** The hash of a file's bytes as the server writes it; null where the browser cannot compute it (no secure context). */
async function hashOf(bytes: BufferSource): Promise<string | null> {
  if (globalThis.crypto?.subtle === undefined) return null;
  const digest = await crypto.subtle.digest('SHA-256', bytes);
  return `sha256:${[...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, '0')).join('')}`;
}

const TABS: readonly Tab[] = ['statements', 'mapping', 'comparatives'];

/** The number of a recorded filing, from its event. */
function filingNoOf(events: readonly { type: string; data: Record<string, unknown> }[]): string | null {
  const no = events.find((e) => e.type === 'annual-report.filed-by-hand')?.data.filingNo;
  return typeof no === 'string' || typeof no === 'number' ? String(no) : null;
}

function YearReport({
  client,
  preview,
  form,
  stale,
  booksPrior,
  filings,
  tab,
  onTab,
  onReread,
  onUnsaved,
  onFiled,
}: {
  client: AnnualReportsClient;
  preview: AnnualReportPreview;
  /** The report form's name. */
  form: string;
  /** The report or the list of filings shown is from before a read that failed: nothing is filed on it. */
  stale: boolean;
  /** The fiscal year before this one in the books; null when there is none. */
  booksPrior: AnnualReportFiscalYear | null;
  /** The year's filings of this report form, oldest first. */
  filings: readonly AnnualReportFilingSummary[];
  tab: Tab;
  onTab: (tab: Tab) => void;
  onReread: () => void;
  onUnsaved: OnUnsaved;
  onFiled: () => void;
}) {
  const { t, locale } = useI18n();
  const { client: commands, company, permitted } = useSession();
  const id = useId();
  const tabs = useRef(new Map<Tab, HTMLButtonElement>());
  // A tab's content loads when it is first opened and then stays, so what was typed survives looking at another tab.
  const [opened, setOpened] = useState<ReadonlySet<Tab>>(new Set([tab]));
  const [focusedAccount, setFocusedAccount] = useState<FocusedAccount | null>(null);
  const [pending, setPending] = useState<PendingFiling | null>(null);
  const [recorded, setRecorded] = useState<string | null>(null);
  /** The filing a policy rule held for a person's approval (#812): its approval id; nothing is recorded yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  const [refused, setRefused] = useState<readonly TypedError[]>([]);
  const [requestFailed, setRequestFailed] = useState<'annualReport.requestFailed' | 'annualReport.reportChanged' | 'record.downloadFailed' | null>(null);
  const [busy, setBusy] = useState(false);
  const filingIds = sessionBoundIds(commands, `${company.id}:${RECORD_FILING}`, oneId);

  const { definition, file, on } = preview;
  const { start } = preview.fiscalYear;
  const latest = filings.at(-1);
  const differs = latest !== undefined && file !== null && file.sha256 !== latest.sha256;
  const mayFile = permitted?.(RECORD_FILING) ?? true;
  const blockedId = `${id}-blocked`;
  const filingBlocked = file === null || stale;

  const wasDownloaded = (sha256: string) => DOWNLOADED.get(client)?.has(sha256) ?? false;
  function remember(sha256: string) {
    DOWNLOADED.set(client, (DOWNLOADED.get(client) ?? new Set()).add(sha256));
  }

  function open(next: Tab) {
    setOpened((before) => (before.has(next) ? before : new Set([...before, next])));
    onTab(next);
  }

  function clearMessages() {
    setRefused([]);
    setRequestFailed(null);
    setRecorded(null);
    setWaiting(null);
  }

  /** The buttons this page handles itself (AR60); any other suggestion opens its command's form. */
  function actionOf(message: TypedError): NextAction | null {
    if (message.suggestion?.command === SET_MAPPING) {
      return {
        text: t('annualReport.tab.mapping'),
        run: () => {
          const account = message.args?.account;
          if (account !== undefined) setFocusedAccount((before) => ({ account, n: (before?.n ?? 0) + 1 }));
          open('mapping');
        },
      };
    }
    if (message.suggestion?.command === SET_COMPARATIVES) return { text: t('annualReport.tab.comparatives'), run: () => open('comparatives') };
    if (message.code === 'annual-report.file-changed') {
      return {
        text: t('annualReport.reread'),
        run: () => {
          clearMessages();
          onReread();
        },
      };
    }
    return null;
  }

  async function download() {
    if (busy || file === null || !isDownloadClient(commands)) return;
    clearMessages();
    setBusy(true);
    try {
      const answer = await commands.download(annualReportFilePath(definition, start, on), company.id);
      const sha256 = await hashOf(await answer.blob.arrayBuffer());
      if (sha256 !== null && sha256 !== file.sha256) {
        // The books or the mapping changed since the report was read: not the file of the figures on the screen.
        setRequestFailed('annualReport.reportChanged');
        onReread();
        return;
      }
      saveBlob(answer.blob, answer.fileName ?? file.fileName);
      if (sha256 !== null) remember(sha256);
    } catch {
      setRequestFailed('record.downloadFailed');
    } finally {
      setBusy(false);
    }
  }

  /** The exact file of a filing, from the year's record (AR71). */
  async function downloadFiled(filingNo: number) {
    if (busy) return;
    clearMessages();
    setBusy(true);
    try {
      const record = await commands.getRecord('annual-report-year', `${definition}:${start}`, company.id);
      const filed = record && filedFiles(record.values).get(filingNo);
      if (!filed) throw new Error(`Filing ${filingNo} is not in the record.`);
      const sha256 = await hashOf(new TextEncoder().encode(filed.content));
      saveBlob(new Blob([filed.content], { type: filed.mediaType }), filed.fileName);
      if (sha256 !== null) remember(sha256);
    } catch {
      setRequestFailed('record.downloadFailed');
    } finally {
      setBusy(false);
    }
  }

  async function startFiling() {
    if (busy || file === null) return;
    clearMessages();
    const body = { definition, fiscalYearStart: start, on, expectedHash: file.sha256 };
    // Recording the same filing again while it waits for approval (or after no answer), also after leaving the page, is
    // the same command: the same id, so the server answers the same approval and never records it twice (#812). The
    // filings recorded so far are part of it: once one more is recorded, recording the same file again is a new filing,
    // with a new id (review 2 of #871).
    const key = JSON.stringify([body, filings.length]);
    const payload = { commandId: filingIds.for(key), ...body };
    setBusy(true);
    try {
      const result = await commands.simulate(RECORD_FILING, payload, company.id);
      if (result.status === 'refused') {
        if (spendsIds(result.errors)) filingIds.spend(key);
        setRefused(result.errors);
      } else setPending({ key, payload, fileName: file.fileName, filingNo: filingNoOf(result.events) ?? String((latest?.filingNo ?? 0) + 1), failed: false, uploaded: false });
    } catch {
      setRequestFailed('annualReport.requestFailed');
    } finally {
      setBusy(false);
    }
  }

  async function confirmFiling() {
    if (pending === null || busy) return;
    setBusy(true);
    try {
      filingIds.send(pending.key);
      const result = await commands.execute(RECORD_FILING, pending.payload, company.id);
      filingIds.settle(pending.key, outcomeOf(result), result.approvalId);
      setPending(null);
      if (result.status === 'refused') {
        setRefused(result.errors);
        return;
      }
      if (result.status === 'pending-approval') {
        // Held for approval (#812): the filing is only proposed; nothing is recorded until a person approves it.
        setWaiting(result.approvalId ?? '');
        return;
      }
      setRecorded(filingNoOf(result.events) ?? pending.filingNo);
      onFiled();
    } catch {
      // No answer: the same command id is sent again, so the filing is recorded at most once.
      setPending((p) => p && { ...p, failed: true });
    } finally {
      setBusy(false);
    }
  }

  const step = (event: React.KeyboardEvent) => {
    const at = TABS.indexOf(tab);
    const next = { ArrowRight: TABS[(at + 1) % TABS.length], ArrowLeft: TABS[(at + TABS.length - 1) % TABS.length], Home: TABS[0], End: TABS.at(-1) }[event.key];
    if (next === undefined) return;
    event.preventDefault();
    open(next);
    tabs.current.get(next)?.focus();
  };

  return (
    <>
      <dl className="vat-period-facts">
        <dt>{t('annualReport.on')}</dt>
        <dd>{formatDate(on, locale)}</dd>
      </dl>
      <div className="annual-report-actions no-print">
        <div className="button-row">
          <button type="button" className="button" disabled={file === null} aria-describedby={file === null ? blockedId : undefined} onClick={() => void download()}>
            {t('annualReport.download')}
          </button>
          {mayFile && (
            <button type="button" className="button button-primary" disabled={filingBlocked || busy} aria-describedby={filingBlocked ? blockedId : undefined} onClick={() => void startFiling()}>
              {t('annualReport.filing.start')}
            </button>
          )}
        </div>
        {(file === null || (stale && mayFile)) && (
          <p id={blockedId} className="muted">
            {t(file === null ? 'annualReport.downloadBlocked' : 'annualReport.filingBlocked')}
          </p>
        )}
      </div>
      {recorded !== null && (
        <p className="notice notice-success" role="status">
          {t('annualReport.filing.recorded', { no: recorded })}
        </p>
      )}
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}
      {requestFailed !== null && (
        <p className="notice notice-danger" role="alert">
          {t(requestFailed)}
        </p>
      )}
      <MessageList tone="danger" messages={refused} preview={preview} actionOf={actionOf} />
      {differs && <p className="notice notice-warning">{t('annualReport.differs', { no: latest.filingNo })}</p>}

      <div className="tabs" role="tablist" aria-label={t('annualReport.tabs')} onKeyDown={step}>
        {TABS.map((name) => (
          <button
            key={name}
            ref={(element) => {
              if (element) tabs.current.set(name, element);
              else tabs.current.delete(name);
            }}
            type="button"
            role="tab"
            id={`${id}-tab-${name}`}
            aria-controls={`${id}-panel-${name}`}
            aria-selected={tab === name}
            tabIndex={tab === name ? 0 : -1}
            className="tab"
            onClick={() => open(name)}
          >
            {t(`annualReport.tab.${name}`)}
          </button>
        ))}
      </div>
      {TABS.map((name) => (
        <div key={name} role="tabpanel" tabIndex={-1} id={`${id}-panel-${name}`} aria-labelledby={`${id}-tab-${name}`} hidden={tab !== name} className="record-panel annual-report-panel">
          {name === 'statements' && (
            <>
              <MessageList tone="danger" messages={preview.errors} preview={preview} actionOf={actionOf} />
              <MessageList tone="warning" messages={preview.warnings} preview={preview} actionOf={actionOf} />
              <StatementsTab preview={preview} />
              {filings.length > 0 && <Filings filings={filings} busy={busy} onDownload={(no) => void downloadFiled(no)} />}
            </>
          )}
          {name === 'mapping' && opened.has(name) && <MappingTab client={client} preview={preview} booksPrior={booksPrior} focus={focusedAccount} onSaved={onReread} onUnsaved={onUnsaved} />}
          {name === 'comparatives' && opened.has(name) && <ComparativesTab preview={preview} onSaved={onReread} onUnsaved={onUnsaved} />}
        </div>
      ))}

      <ConfirmDialog
        open={pending !== null}
        title={t('annualReport.filing.title')}
        confirmText={t('annualReport.filing.confirm')}
        confirmDisabled={!(pending?.uploaded ?? false)}
        busy={busy}
        failed={pending?.failed ?? false}
        onConfirm={() => void confirmFiling()}
        onClose={() => {
          // Left without an answer: the filing may be recorded, so the list is read again before anyone records another.
          if (pending?.failed) onFiled();
          setPending(null);
        }}
      >
        {pending !== null && (
          <>
            <dl className="vat-period-facts">
              <dt>{t('annualReport.definition')}</dt>
              <dd>{form}</dd>
              <dt>{t('annualReport.fiscalYear')}</dt>
              <dd>{periodText(start, preview.fiscalYear.end, locale)}</dd>
              <dt>{t('annualReport.on')}</dt>
              <dd>{formatDate(pending.payload.on, locale)}</dd>
              <dt>{t('annualReport.filing.file')}</dt>
              <dd>{pending.fileName}</dd>
              <dt>{t('annualReport.filing.hash')}</dt>
              <dd className="annual-report-hash">{pending.payload.expectedHash}</dd>
            </dl>
            {!wasDownloaded(pending.payload.expectedHash) && (
              <p className="notice notice-warning" role="status">
                {t('annualReport.filing.notDownloaded')}
              </p>
            )}
            <label className="annual-report-tick" htmlFor={`${id}-uploaded`}>
              <input
                {...NO_AUTOFILL}
                id={`${id}-uploaded`}
                type="checkbox"
                required
                disabled={busy}
                checked={pending.uploaded}
                onChange={(e) => {
                  const { checked } = e.target;
                  setPending((p) => p && { ...p, uploaded: checked });
                }}
              />{' '}
              {t('annualReport.filing.uploaded')}
            </label>
          </>
        )}
      </ConfirmDialog>
    </>
  );
}

/** What was filed for the year (AR71): each filing with its date and hash, and its file exactly as filed. */
function Filings({ filings, busy, onDownload }: { filings: readonly AnnualReportFilingSummary[]; busy: boolean; onDownload: (filingNo: number) => void }) {
  const { t, locale } = useI18n();
  const titleId = useId();
  return (
    <section>
      <h2 id={titleId} className="section-title">
        {t('annualReport.filings')}
      </h2>
      <ScrollBox>
        <table className="grid" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('annualReport.filings.no')}</th>
              <th scope="col">{t('annualReport.on')}</th>
              <th scope="col">{t('annualReport.filing.hash')}</th>
              <th scope="col">{t('annualReport.filing.file')}</th>
            </tr>
          </thead>
          <tbody>
            {filings.map((f) => (
              <tr key={f.filingNo}>
                <th scope="row">{f.filingNo}</th>
                <td className="numeric">{formatDate(f.on, locale)}</td>
                <td className="annual-report-hash">{f.sha256}</td>
                <td>
                  <button type="button" className="button button-small" disabled={busy} onClick={() => onDownload(f.filingNo)}>
                    {t('annualReport.filings.download', { no: f.filingNo })}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
    </section>
  );
}
