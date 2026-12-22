import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { Link, Navigate, useLocation, useNavigate, useParams, useSearchParams } from 'react-router';
import type { Company, QueueItem } from '../api/client';
import { isDocumentsClient, type DocumentsClient } from '../api/documents';
import { isDownloadClient } from '../api/downloads';
import { isKeyFiguresClient } from '../api/keyFigures';
import type { CommandMeta, LocalizedText, RecordAction, RecordData, SuggestedCommand, TypedError } from '../contracts/types';
import { companyToday, formatDateTime, isKnownTimeZone } from '../format/date';
import { useAuth } from '../auth/AuthProvider';
import { isPlanClient } from '../api/plans';
import { KeyFiguresPanel } from '../home/KeyFiguresPanel';
import { WaitingCompanyLogo, waitingLogoClient, waitsWithLogo } from '../home/WaitingCompanyLogo';
import { useI18n, type MessageKey } from '../i18n';
import { ATTACHMENT_ADD, ATTACHMENT_UPLOAD } from '../records/AttachmentUpload';
import { REQUEST_RENDER } from '../records/DocumentSections';
import { LazyRecordView } from '../records/lazy';
import { actionSearch, lockedFieldsFor, prefillFor, prefillsContent, recordHref, recordTitle, rowRecord, versionFieldsOf } from '../records/recordModel';
import { applyFieldHints } from '../views/fieldHints';
import { GridViewRenderer } from '../views/GridViewRenderer';
import { listParamsFromSearch, listParamsToSearch } from '../views/listParams';
import { listCreateAction } from '../views/listCreate';
import { listActionPrefill, offeredListActions, readEveryRow } from '../views/listActions';
import type { ViewDefinition } from '../views/viewDefinition';
import { Tag } from '../widgets';
import { WarningList, warningsOf } from '../widgets/WarningList';
import { GuardedFormRenderer } from './LeaveGuard';
import { listViewForEntity, navPath } from './navigation';
import { useSession } from './session';
import { useDocumentTitle } from './useDocumentTitle';

/**
 * Home: the key figures (spec home-key-figures, #403), then the queue of items waiting for this person (the Queue engine grows
 * here); a waiting logo change shows its picture under its title (#920).
 */
export function HomePage() {
  const { t, locale } = useI18n();
  const { client, company, operationPermitted } = useSession();
  const logos = waitingLogoClient(client, operationPermitted);
  const statusText = (status: string) => {
    const key = QUEUE_STATUS.get(status);
    return key ? t(key) : status;
  };
  const [items, setItems] = useState<QueueItem[] | null>(null);
  const [failed, setFailed] = useState(false);
  const { hash } = useLocation();
  useDocumentTitle(t('home.title'));

  // Opened as `/#queue` (an approval's "Open the queue", #812): the queue comes into view once it has loaded.
  const queueShown = items !== null || failed;
  useEffect(() => {
    if (hash === '#queue' && queueShown) document.getElementById('queue')?.scrollIntoView?.({ block: 'start' });
  }, [hash, queueShown]);

  useEffect(() => {
    let live = true;
    client.listQueue(company.id).then(
      (found) => live && setItems(found),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, company.id]);


  return (
    <div className="page">
      <h1 className="page-title">{t('home.title')}</h1>
      <p className="muted">{t('home.paletteHint', { key: 'Ctrl+K' })}</p>
      {isKeyFiguresClient(client) && <KeyFiguresPanel client={client} companyId={company.id} />}
      <div id="queue" className="home-queue">
        {failed && (
          <p className="notice notice-danger" role="alert">
            {t('view.loadFailed')}
          </p>
        )}
        {items === null && !failed && <p className="muted">{t('app.loading')}</p>}
        {items !== null && items.length === 0 && <p className="empty">{t('home.empty')}</p>}
        {items !== null && items.length > 0 && (
          <div className="grid-scroll">
            <table className="grid">
              <caption className="visually-hidden">{t('home.title')}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('home.item')}</th>
                  <th scope="col">{t('home.from')}</th>
                  <th scope="col">{t('home.received')}</th>
                  <th scope="col">{t('home.status')}</th>
                </tr>
              </thead>
              <tbody>
                {items.map((item) => (
                  <tr key={item.id}>
                    <td>
                      {item.title}
                      {logos && waitsWithLogo(item) && <WaitingCompanyLogo client={logos} approvalId={item.id} companyId={company.id} />}
                    </td>
                    <td>
                      {item.actor.kind === 'agent' ? (
                        <Tag>
                          {t('tag.agent')} · {item.actor.name}
                        </Tag>
                      ) : (
                        item.actor.name
                      )}
                    </td>
                    <td className="numeric">{formatDateTime(item.createdAt, locale)}</td>
                    <td>
                      <Tag tone={item.status === 'waiting' ? 'warning' : 'neutral'}>{statusText(item.status)}</Tag>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}

/** The words of a queue item's status (#920); a status the app does not know yet is shown as the server names it. */
const QUEUE_STATUS: ReadonlyMap<string, MessageKey> = new Map<QueueItem['status'], MessageKey>([
  ['waiting', 'home.status.waiting'],
  ['notice', 'home.status.notice'],
  ['snoozed', 'home.status.snoozed'],
]);

/** Opens the suggested command of a typed error. */
function useSuggestionNavigation() {
  const navigate = useNavigate();
  return (suggestion: SuggestedCommand) => navigate(`/commands/${encodeURIComponent(suggestion.command)}`);
}

/** Opens a record page. */
export function useOpenRecord() {
  const navigate = useNavigate();
  return useCallback((entity: string, id: string) => navigate(`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`), [navigate]);
}

/**
 * A form's "today" settings from the session company (spec company-time-zone W1–W6): its zone, or the browser's with a
 * note on forms that have a date field when the company has none or one the browser does not know (W7).
 */
function zoneProps(company: Company): { timeZone?: string; browserZoneNote: boolean } {
  return isKnownTimeZone(company.timeZone) ? { timeZone: company.timeZone, browserZoneNote: false } : { browserZoneNote: true };
}

/**
 * The documents client a form uploads source documents with (spec file-upload FU35): only when the client serves
 * documents and the session permits `attachment.add` and the route operation `attachment.upload` (decision 12);
 * otherwise the form has no such section.
 */
function formDocuments(
  client: unknown,
  permitted: ((command: string) => boolean) | undefined,
  operationPermitted: ((operation: string) => boolean) | undefined,
): { documents?: DocumentsClient } {
  const may = (!permitted || permitted(ATTACHMENT_ADD)) && (!operationPermitted || operationPermitted(ATTACHMENT_UPLOAD));
  return isDocumentsClient(client) && may ? { documents: client } : {};
}

/**
 * The metadata of a form view's draft command (docs/specs/sales-invoice-drafts.md, Web), only when the session permits
 * it: the form then has *Save draft*. Otherwise the form ignores the view's `draft` and is still the designed form (DR79).
 */
function draftCommandOf(
  view: ViewDefinition | undefined,
  commands: readonly CommandMeta[],
  permitted: ((command: string) => boolean) | undefined,
): { draftCommand?: CommandMeta } {
  const command = view?.draft !== undefined ? commands.find((c) => c.name === view.draft) : undefined;
  return command && (!permitted || permitted(command.name)) ? { draftCommand: command } : {};
}

/** /commands/:name — the command's designed form view when there is one, else the generated form. */
export function CommandPage() {
  const { name = '' } = useParams();
  const location = useLocation();
  // A list action's starting values (Web.md "List actions"), carried by this history entry; simulated as the form opens.
  const prefill = prefillOf(location.state);
  const { t } = useI18n();
  const { catalog, views, client, company, commandLabel, permitted, operationPermitted } = useSession();
  const onSuggestion = useSuggestionNavigation();
  const onOpenRecord = useOpenRecord();
  const command = catalog.commands.find((c) => c.name === name);
  useDocumentTitle(command ? commandLabel(command.name) : null);
  if (!command) return <NotAvailable message={t('form.unknownCommand', { name })} />;
  const view = views.find((v) => v.kind === 'form' && v.command === command.name);
  return (
    <GuardedFormRenderer
      key={prefill ? `${command.name}/${location.key}` : command.name}
      command={command}
      view={view}
      {...draftCommandOf(view, catalog.commands, permitted)}
      client={client}
      companyId={company.id}
      currency={company.baseCurrency}
      {...zoneProps(company)}
      {...(prefill ? { initialValues: prefill, simulateOnOpen: true } : {})}
      commandLabel={commandLabel}
      onSuggestion={onSuggestion}
      records={catalog.records ?? []}
      queries={catalog.queries ?? []}
      onOpenRecord={onOpenRecord}
      {...formDocuments(client, permitted, operationPermitted)}
    />
  );
}

/** The prefill a list action put in the history entry's state, or undefined. */
function prefillOf(state: unknown): Record<string, unknown> | undefined {
  const prefill = typeof state === 'object' && state !== null ? (state as { prefill?: unknown }).prefill : undefined;
  return typeof prefill === 'object' && prefill !== null && !Array.isArray(prefill) ? (prefill as Record<string, unknown>) : undefined;
}

/** A list action's button: busy while it reads the list's rows; a failed read says so and the list stays. */
function ListActionButton({ label, onRun }: { label: string; onRun: () => Promise<void> }) {
  const { t } = useI18n();
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  return (
    <>
      <button
        type="button"
        className="button"
        disabled={busy}
        onClick={() => {
          setBusy(true);
          setFailed(false);
          onRun().then(
            () => setBusy(false),
            () => {
              setBusy(false);
              setFailed(true);
            },
          );
        }}
      >
        {label}
      </button>
      {failed && (
        <span role="alert" className="field-error">
          {t('list.actionFailed')}
        </span>
      )}
    </>
  );
}

/** /views/:id — a grid view, or a form view of its command. */
export function ViewPage() {
  const { id = '' } = useParams();
  const location = useLocation();
  const navigate = useNavigate();
  const { t, text } = useI18n();
  const { user } = useAuth();
  const { catalog, views, client, company, commandLabel, permitted, operationPermitted } = useSession();
  const onSuggestion = useSuggestionNavigation();
  const onOpenRecord = useOpenRecord();
  const view = views.find((v) => v.id === id);
  useDocumentTitle(view ? text(view.title) : null);
  if (!view) return <NotAvailable message={t('view.unknown', { id })} />;
  // A page view opens its app page (spec reports-and-navigation-ui RN64).
  if (view.kind === 'page') return <Navigate to={navPath(view)} replace />;

  if (view.kind === 'grid') {
    const query = catalog.queries.find((q) => q.name === view.query);
    if (!query) return <NotAvailable message={t('view.unknown', { id })} />;
    const records = catalog.records ?? [];
    // The record a row opens: row.id, or the query's openField, or the record its openField's link names (OW17, OW19).
    const opened = (row: Record<string, unknown>) => {
      const target = rowRecord(query.entity, row, query);
      return target && records.some((r) => r.entity === target.entity) ? target : undefined;
    };
    const linked = query.openField !== undefined && query.columns.some((c) => c.name === query.openField && c.hints?.link);
    const opens = linked || records.some((r) => r.entity === query.entity);
    // The form that creates the list's rows (#221): a named form view (Sales invoices → New sales invoice),
    // else the entity's create command (ADR 0009 item 10: Customers → Create customer); only when the session
    // permits its command (ui-permissions U69).
    const create = listCreateAction(view, views, catalog, user?.scopes ?? [], permitted);
    const params = listParamsFromSearch(location.search, query, view);
    // List actions (Web.md "List actions"): offered once the list's required filters are filled in; each reads every page
    // of the list and opens its command's form prefilled from the filters and rows.
    const ready = (query.filterRequired ?? []).every((f) => (params[f] ?? '') !== '');
    const listActions = ready ? offeredListActions(view, catalog.commands, permitted) : [];
    const actions =
      create || listActions.length > 0 ? (
        <>
          {listActions.map((action) => (
            <ListActionButton
              key={action.command}
              label={text(action.label)}
              onRun={async () => {
                const rows = await readEveryRow(client, query, view, company.id, params);
                const prefill = listActionPrefill(action, { filters: params, rows });
                void navigate(`/commands/${encodeURIComponent(action.command)}`, { state: { prefill } });
              }}
            />
          ))}
          {create && (
            <Link className="button" to={create.to}>
              {text(create.label)}
            </Link>
          )}
        </>
      ) : undefined;
    return (
      <GridViewRenderer
        {...(actions ? { actions } : {})}
        key={view.id}
        query={query}
        view={view}
        client={client}
        companyId={company.id}
        currency={company.baseCurrency}
        records={records}
        commandLabel={commandLabel}
        onOpenRecord={onOpenRecord}
        {...(opens
          ? {
              onOpen: (row: Record<string, unknown>) => {
                const target = opened(row);
                if (target) onOpenRecord(target.entity, target.id);
              },
              rowHref: (row: Record<string, unknown>) => (opened(row) ? recordHref(query.entity, row, query) : undefined),
            }
          : {})}
        params={params}
        onParamsChange={(params) => {
          // The list's state in the address (LU59, LU60), replacing the entry: Back leaves the list.
          const search = listParamsToSearch(params);
          navigate({ pathname: location.pathname, search: search ? `?${search}` : '' }, { replace: true });
        }}
      />
    );
  }
  const command = catalog.commands.find((c) => c.name === view.command);
  if (!command) return <NotAvailable message={t('form.unknownCommand', { name: view.command ?? '' })} />;
  return (
    <GuardedFormRenderer
      key={view.id}
      command={command}
      view={view}
      {...draftCommandOf(view, catalog.commands, permitted)}
      client={client}
      companyId={company.id}
      currency={company.baseCurrency}
      {...zoneProps(company)}
      commandLabel={commandLabel}
      onSuggestion={onSuggestion}
      records={catalog.records ?? []}
      queries={catalog.queries ?? []}
      onOpenRecord={onOpenRecord}
      {...formDocuments(client, permitted, operationPermitted)}
    />
  );
}

/** The warnings a commit landed with (history state set by the form's landing), or none. */
function landedWarnings(state: unknown): { warnings: TypedError[]; fieldLabels: Record<string, LocalizedText> } {
  const s = (typeof state === 'object' && state !== null ? state : {}) as { warnings?: unknown; fieldLabels?: unknown };
  const fieldLabels = typeof s.fieldLabels === 'object' && s.fieldLabels !== null ? (s.fieldLabels as Record<string, LocalizedText>) : {};
  return { warnings: warningsOf(s.warnings), fieldLabels };
}

/** /records/:entity/:id — one record (U3): header, details, related lists, History tab. */
export function RecordPage() {
  const { entity = '', id = '' } = useParams();
  const { t, text } = useI18n();
  const { catalog, views, client, company, commandLabel, permitted, operationPermitted } = useSession();
  const navigate = useNavigate();
  const location = useLocation();
  const onOpenRecord = useOpenRecord();
  const records = catalog.records ?? [];
  const meta = records.find((r) => r.entity === entity);
  // The record's title once loaded (null: it does not exist), for the tab title and the breadcrumb (U53, U54).
  const [loaded, setLoaded] = useState<{ key: string; title: string | null } | null>(null);
  const key = `${entity}/${id}`;
  const title = loaded?.key === key ? loaded.title : null;
  const onLoaded = useCallback((shown: string | null) => setLoaded({ key, title: shown }), [key]);
  // After a commit lands here (U50): "Posted SI-2", "Saved". Taken once from the history entry, which is then cleared,
  // so a reload, Back or Forward does not say it again.
  const [arrived] = useState(() => (location.state as { notice?: LocalizedText } | null)?.notice);
  // With it, the commit's warnings and the labels of the fields they name (spec command-warnings CW76, decision 10).
  // Kept with the record they landed on: navigating to another record (the page stays mounted) does not show them.
  const [arrivedLanding] = useState(() => ({ key, ...landedWarnings(location.state) }));
  const arrivedWarnings = arrivedLanding.key === key ? arrivedLanding : { warnings: [], fieldLabels: {} as typeof arrivedLanding.fieldLabels };
  useEffect(() => {
    if ((location.state as { notice?: LocalizedText } | null)?.notice) void navigate(`${location.pathname}${location.search}`, { replace: true, state: null });
  }, [location.state, location.pathname, location.search, navigate]);
  // The status region is always there and filled after it is mounted: a live region mounted with its text is often not
  // announced by screen readers.
  const [notice, setNotice] = useState<LocalizedText | undefined>(undefined);
  useEffect(() => {
    if (arrived) setNotice(arrived);
  }, [arrived]);
  // The list the record belongs to: breadcrumb, the way back when it does not exist (U54, U55).
  const { user } = useAuth();
  const list = meta ? listViewForEntity(meta.entity, views, catalog.queries, user?.scopes ?? []) : null;
  useDocumentTitle(title, meta ? text(meta.label) : null);
  if (!meta) return <NotAvailable message={t('view.unknown', { id: entity })} />;
  const onAction = (action: RecordAction, prefill: Record<string, unknown>) => {
    const search = actionSearch(action, prefill);
    navigate(`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}/do/${encodeURIComponent(action.command)}${search}`);
  };
  const listPath = list ? `/views/${encodeURIComponent(list.id)}` : null;
  return (
    <div className="record-page">
      {list && listPath && (
        <nav className="breadcrumb" aria-label={t('record.breadcrumb')}>
          <ol>
            <li>
              <PageLink to={listPath}>{text(list.title)}</PageLink>
            </li>
            {title && <li aria-current="page">{title}</li>}
          </ol>
        </nav>
      )}
      <p className={notice ? 'notice notice-success' : 'visually-hidden'} role="status">
        {notice ? text(notice) : ''}
      </p>
      <WarningList warnings={arrivedWarnings.warnings} label={(w) => (w.field && arrivedWarnings.fieldLabels[w.field] ? text(arrivedWarnings.fieldLabels[w.field]) : undefined)} />
      <LazyRecordView
      key={key}
      onLoaded={onLoaded}
      focusTitle={arrived !== undefined}
      notFound={list && listPath ? <PageLink to={listPath}>{t('record.back', { name: text(list.title) })}</PageLink> : <PageLink to="/">{t('shell.back')}</PageLink>}
      meta={meta}
      id={id}
      client={client}
      companyId={company.id}
      records={records}
      queries={catalog.queries}
      // Only actions the user may run are offered (explain-palette-et E26).
      commands={permitted ? catalog.commands.filter((c) => permitted(c.name)) : catalog.commands}
      currency={company.baseCurrency}
      today={companyToday(company.timeZone)}
      commandLabel={commandLabel}
      onAction={onAction}
      onOpenRecord={onOpenRecord}
      {...(isDocumentsClient(client) ? { documents: client } : {})}
      {...(isDownloadClient(client) ? { downloads: client } : {})}
      {...(isPlanClient(client) ? { plans: client } : {})}
      {...(catalog.limits ? { planMaxSteps: catalog.limits.planMaxSteps } : {})}
      uploadPermitted={!operationPermitted || operationPermitted(ATTACHMENT_UPLOAD)}
    />
    </div>
  );
}

/**
 * /records/:entity/:id/do/:command — a command offered on a record (Credit, Edit), prefilled from the
 * record and simulated as soon as it opens (U6: the credit memo shows its reversing lines at once).
 */
export function RecordActionPage() {
  const { entity = '', id = '', command: name = '' } = useParams();
  const { t } = useI18n();
  const { catalog, views, client, company, commandLabel, permitted, operationPermitted } = useSession();
  const onSuggestion = useSuggestionNavigation();
  const onOpenRecord = useOpenRecord();
  const records = catalog.records ?? [];
  const meta = records.find((r) => r.entity === entity);
  const [search] = useSearchParams();
  // A record action, or the record type's restore opened from a History row (?version=, spec slice-1-hardening H17).
  // "New version" of a posted document's PDF (spec D46) is offered by the PDF section, not by meta.actions.
  const documentAction: RecordAction | undefined = meta?.document && name === REQUEST_RENDER ? { command: name, prefill: {} } : undefined;
  const action =
    meta?.actions?.find((a) => a.command === name) ?? (meta?.restore?.command === name ? meta.restore : undefined) ?? documentAction;
  const versionParam = (name: string) => {
    const text = search.get(name);
    return text !== null && /^[1-9]\d*$/.test(text) ? Number(text) : undefined;
  };
  const historyVersion = versionParam('version');
  // The version the record page showed (review minor 4); without it, the version loaded here. An action that prefills the
  // record's content shows the content loaded here, so it checks against that content's version: after a conflict,
  // reloading this address shows the new content and "reload and try again" works (review of #876).
  const expectedVersion = action && !prefillsContent(action) ? versionParam('expected') : undefined;
  const command = catalog.commands.find((c) => c.name === name);
  const [record, setRecord] = useState<RecordData | null | undefined>(undefined);
  useDocumentTitle(command ? commandLabel(command.name) : null);

  useEffect(() => {
    if (!meta) return;
    let live = true;
    // Another record in the same route: never prefill from the previous one.
    setRecord(undefined);
    client.getRecord(meta.entity, id, company.id).then(
      (found) => live && setRecord(found),
      () => live && setRecord(null),
    );
    return () => {
      live = false;
    };
  }, [client, meta, id, company.id]);

  if (!meta || !action || !command) return <NotAvailable message={t('form.unknownCommand', { name })} />;
  if (record === undefined) return <p className="muted">{t('app.loading')}</p>;
  if (record === null) return <NotAvailable message={t('record.notFound')} />;

  const view = views.find((v) => v.kind === 'form' && v.command === command.name);
  const title = recordTitle(meta, record);
  const shown = expectedVersion !== undefined ? { ...record, version: expectedVersion } : record;
  const initial =
    action === documentAction
      ? { documentType: meta.document, documentNo: record.id }
      : prefillFor(action, applyFieldHints(command, view), meta, shown, companyToday(company.timeZone), historyVersion);
  return (
    <div className="record-action">
      <p className="record-back">
        <Link to={`/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`}>{t('record.back', { name: title })}</Link>
      </p>
      <GuardedFormRenderer
        key={`${entity}/${id}/${command.name}`}
        command={command}
        view={view}
        {...draftCommandOf(view, catalog.commands, permitted)}
        client={client}
        companyId={company.id}
        currency={company.baseCurrency}
        {...zoneProps(company)}
        initialValues={initial}
        lockedFields={lockedFieldsFor(action, initial)}
        landingOrigin={{ entity: meta.entity, id: record.id }}
        versionFields={action === documentAction ? [] : versionFieldsOf(action)}
        simulateOnOpen
        prefilledFromRecord
        commandLabel={commandLabel}
        onSuggestion={onSuggestion}
        records={records}
        queries={catalog.queries ?? []}
        onOpenRecord={onOpenRecord}
        {...formDocuments(client, permitted, operationPermitted)}
      />
    </div>
  );
}

/**
 * A link to another page whose content replaces this one together with the address (a synchronous navigation, not a
 * transition), so the page never shows the new address over the old content. Modified clicks open as usual.
 */
function PageLink({ to, children }: { to: string; children: ReactNode }) {
  const navigate = useNavigate();
  return (
    <Link
      to={to}
      onClick={(e) => {
        if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
        e.preventDefault();
        void navigate(to, { flushSync: true });
      }}
    >
      {children}
    </Link>
  );
}

function NotAvailable({ message }: { message: string }) {
  const { t } = useI18n();
  return (
    <div className="page">
      <p className="notice notice-warning">{message}</p>
      <Link to="/">{t('shell.back')}</Link>
    </div>
  );
}

export function NotFoundPage() {
  const { t } = useI18n();
  return <NotAvailable message={t('shell.notFound')} />;
}
