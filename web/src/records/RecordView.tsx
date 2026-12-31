import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import type { ExplainTarget, Explanation, FieldMeta, QueryMeta, RecordData, RecordHistory, RelatedMeta } from '../contracts/types';
import { compareDecimals, isCanonicalDecimal } from '../format/decimal';
import { todayIso } from '../format/date';
import { useI18n } from '../i18n';
import { Grid, RecordHeader } from '../widgets';
import { ScrollBox } from '../widgets/ScrollBox';
import { WarningList, warningsOf } from '../widgets/WarningList';
import { ExplainableAmount, formatAmount } from './ExplainableAmount';
import { ExplainPanel } from './ExplainPanel';
import { displayRows, fieldColumns, type OpenExplain } from './gridColumns';
import { withPriceRuleMarker } from './PriceRuleMarker';
import { withReversalDifferenceMarker, withReversalDifferenceMarkers } from './ReversalDifferenceMarker';
import { withDueDateRuleMarker, withReservedByRuleMarker } from './RuleMarkers';
import { ProposedByActorName, ProposedByText } from '../bank/proposedByDisplay';
import { ATTACHMENT_ADD, ATTACHMENT_REMOVE } from './AttachmentUpload';
import { AttachmentsPanel, DocumentEmailsSection, DocumentPdfSection, saveBlob } from './DocumentSections';
import { ShowMore } from '../views/ShowMore';
import { usePagedQuery } from '../views/usePagedQuery';
import { HistoryTable } from './HistoryTable';
import { actionsFor, explainTargetFor, formatFieldValue, prefillFor, recordHref, recordTitle, rowRecord } from './recordModel';
import { EachAction } from './EachAction';
import { EInvoiceWarning } from './EInvoiceWarning';
import { isProblemField, RecordProblem } from './RecordProblem';
import type { RecordViewProps } from './types';

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);

type Tab = 'details' | 'history' | 'attachments';

/**
 * The record engine (#118): one record from its metadata, with header, details, lines, journal
 * entries, related lists and the History tab. Amounts with an explain hint open the explain panel (#119).
 */
export function RecordView(props: RecordViewProps) {
  const { meta, id, client, companyId, onLoaded, notFound } = props;
  const { t } = useI18n();
  const [record, setRecord] = useState<RecordData | null | undefined>(undefined);
  const [failed, setFailed] = useState(false);
  // After a plan committed on the record (Activate all, OW55): the record and its lists read again, in place.
  const [refreshed, setRefreshed] = useState(0);
  const refresh = () => {
    client.getRecord(meta.entity, id, companyId).then(
      (found) => {
        if (found) setRecord(found);
        setRefreshed((n) => n + 1);
      },
      () => setRefreshed((n) => n + 1),
    );
  };

  useEffect(() => {
    let live = true;
    setRecord(undefined);
    setFailed(false);
    client.getRecord(meta.entity, id, companyId).then(
      (found) => live && setRecord(found),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, meta.entity, id, companyId]);

  useEffect(() => {
    if (record === null) onLoaded?.(null);
  }, [record, onLoaded]);

  if (failed) {
    return (
      <p className="notice notice-danger" role="alert">
        {t('record.loadFailed')}
      </p>
    );
  }
  if (record === undefined) return <p className="muted">{t('app.loading')}</p>;
  if (record === null) {
    return (
      <div className="page">
        <p className="notice notice-warning">{t('record.notFound')}</p>
        {notFound && <p>{notFound}</p>}
      </div>
    );
  }
  return <LoadedRecord {...props} record={record} refresh={refresh} refreshed={refreshed} />;
}

function LoadedRecord({
  meta,
  record,
  client,
  companyId,
  records,
  queries,
  commands,
  currency: baseCurrency,
  commandLabel,
  onAction,
  onOpenRecord,
  today,
  documents,
  downloads,
  uploadPermitted = true,
  onLoaded,
  focusTitle,
  plans,
  planMaxSteps,
  refresh,
  refreshed,
}: RecordViewProps & { record: RecordData; refresh: () => void; refreshed: number }) {
  const { t, text, locale } = useI18n();
  const words = { yes: t('widget.yes'), no: t('widget.no') };
  const [tab, setTabState] = useState<Tab>('details');
  // The history loads when its tab is first opened and then stays, so switching back does not reload it.
  const [historyOpened, setHistoryOpened] = useState(false);
  const [attachmentsOpened, setAttachmentsOpened] = useState(false);
  const setTab = (next: Tab) => {
    setTabState(next);
    if (next === 'history') setHistoryOpened(true);
    if (next === 'attachments') setAttachmentsOpened(true);
  };
  const [explain, setExplain] = useState<{ target: ExplainTarget; title: string } | null>(null);
  const openExplain: OpenExplain = (target, title) => setExplain({ target, title });
  const baseId = useId();
  const tabRefs = useRef<Record<Tab, HTMLButtonElement | null>>({ details: null, history: null, attachments: null });

  const title = recordTitle(meta, record);
  const values = record.values;
  const root = useRef<HTMLDivElement>(null);
  useEffect(() => {
    onLoaded?.(title);
  }, [title, onLoaded]);
  // Landing on the record from a commit (U50): the heading takes the focus, so a screen reader starts there.
  useEffect(() => {
    if (focusTitle) root.current?.querySelector<HTMLElement>('.record-header h1')?.focus();
  }, [focusTitle]);
  const currency = typeof values.currency === 'string' && values.currency !== '' ? values.currency : baseCurrency;
  const special = new Set([meta.titleField, meta.numberField, meta.statusField].filter(Boolean));
  // UI extensions (#553): hiddenFields hides detail fields only, never title/number/status or warning fields.
  const hiddenByExtension = new Set((meta.hiddenFields ?? []).filter((name) => !special.has(name)));
  const fieldOrderRank = new Map<string, number>();
  (meta.fieldOrder ?? []).forEach((name, idx) => {
    if (!fieldOrderRank.has(name)) fieldOrderRank.set(name, idx);
  });
  const orderFields = (list: FieldMeta[]): FieldMeta[] =>
    fieldOrderRank.size === 0
      ? list
      : [...list].sort((a, b) => {
          const ra = fieldOrderRank.get(a.name) ?? Number.MAX_SAFE_INTEGER;
          const rb = fieldOrderRank.get(b.name) ?? Number.MAX_SAFE_INTEGER;
          return ra - rb;
        });
  const visible = orderFields(
    meta.fields.filter((f) => f.type !== 'id' && !f.hints?.hidden && (!hiddenByExtension.has(f.name) || Boolean(f.hints?.warnings))),
  );
  // [Hidden, Warnings] members (production-web.md mechanism 4, PW114): shown as notices above the details, never as a table.
  const warningFields = meta.fields.filter((f) => f.hints?.warnings);
  // A refusal the record keeps (a record member with a list of stored errors, #748): shown above the details, worded from
  // the message catalogue, never as a detail.
  const problemFields = visible.filter(isProblemField);
  const shownAsDetail = (f: FieldMeta) => f.type !== 'lines' && !special.has(f.name) && !isProblemField(f);
  const primary = visible.filter((f) => f.hints?.importance === 'primary' && shownAsDetail(f));
  const allDetails = visible.filter((f) => f.hints?.importance !== 'primary' && shownAsDetail(f));
  const detailByName = new Map(allDetails.map((f) => [f.name, f]));
  const orderedSections = [...(meta.sections ?? [])]
    .map((sec, idx) => ({ sec, idx }))
    .sort((a, b) => (a.sec.order ?? 100) - (b.sec.order ?? 100) || a.idx - b.idx)
    .map(({ sec }) => ({
      ...sec,
      resolvedFields: sec.fields.map((name) => detailByName.get(name)).filter((f): f is FieldMeta => f !== undefined),
    }))
    .filter((sec) => sec.resolvedFields.length > 0);
  const sectionedNames = new Set(orderedSections.flatMap((s) => s.resolvedFields.map((f) => f.name)));
  const details = allDetails.filter((f) => !sectionedNames.has(f.name));
  const lines = visible.filter((f) => f.type === 'lines');
  const numberValue = meta.numberField ? formatFieldValue(meta.fields.find((f) => f.name === meta.numberField), values[meta.numberField], locale, words) : '';
  const statusField = meta.statusField ? meta.fields.find((f) => f.name === meta.statusField) : undefined;
  const statusText = statusField ? formatFieldValue(statusField, values[statusField.name], locale, words) : '';

  /** One field's value with its marker, if any: the rule that decided a due date (#626), or when a reversal difference is booked (#910). */
  const valueOf = (field: FieldMeta): ReactNode =>
    withReversalDifferenceMarker(field, values, withDueDateRuleMarker(field, meta.fields, values, plainValueOf(field)));

  /** One field's value: an explainable amount, a link to a referenced record, or formatted text. */
  const plainValueOf = (field: FieldMeta): ReactNode => {
    const value = values[field.name];
    const hint = field.hints?.explain;
    if (field.type === 'money' && hint && typeof value === 'string' && value !== '') {
      const target = explainTargetFor(hint, record.id, values);
      const label = text(field.label);
      if (target) {
        return (
          <ExplainableAmount
            value={value}
            label={label}
            scale={field.scale ?? 2}
            currency={currency}
            onExplain={() => openExplain(target, `${label} — ${title}`)}
          />
        );
      }
    }
    // A bank entry's proposal markers (docs/specs/bank-entry-rules.md BER70, BER71, BERE4): who proposed, the fixed texts
    // translated; and who saved an outside proposal, by name.
    if (field.name === 'proposedBy' && typeof value === 'string' && value !== '') return <ProposedByText value={value} />;
    if (field.name === 'proposedByActor' && typeof value === 'string' && value !== '') return <ProposedByActorName id={value} />;
    const shown = formatFieldValue(field, value, locale, words);
    // A reference `{ id, label }`, or a plain id the metadata marks as a reference (spec ui-polish U15: the invoice's
    // credit memo number), links to the record it names.
    const referenced = isObject(value) && typeof value.id === 'string' ? value.id : field.reference && typeof value === 'string' && value !== '' ? value : null;
    if (referenced !== null && (field.type === 'reference' || field.reference)) {
      const entity = field.reference?.entity;
      if (entity && records.some((r) => r.entity === entity)) {
        return (
          <a
            href={`/records/${encodeURIComponent(entity)}/${encodeURIComponent(referenced)}`}
            onClick={(e) => {
              e.preventDefault();
              onOpenRecord(entity, referenced);
            }}
          >
            {shown || referenced}
          </a>
        );
      }
    }
    if (field.type === 'money' && shown) return <span className="numeric">{currency ? `${shown} ${currency}` : shown}</span>;
    if ((field.type === 'integer' || field.type === 'decimal') && shown) return <span className="numeric">{shown}</span>;
    return shown;
  };

  // Files the record offers (spec bank-web BW51): hidden while their field has the value that hides them, and only
  // with a client that downloads.
  const files = downloads
    ? (meta.downloads ?? []).filter((d) => !d.hideWhen || String(values[d.hideWhen.field] ?? '') !== d.hideWhen.equals)
    : [];
  const [downloadFailed, setDownloadFailed] = useState(false);
  const download = async (route: string) => {
    if (!downloads) return;
    setDownloadFailed(false);
    try {
      const file = await downloads.download(route.replaceAll('{id}', encodeURIComponent(record.id)), companyId);
      saveBlob(file.blob, file.fileName ?? record.id);
    } catch {
      setDownloadFailed(true);
    }
  };

  // A warning's or a kept refusal's suggested command: the record's own action for it when it offers one (its prefill
  // names this record), else the command with nothing filled in.
  const runSuggested = (name: string) => {
    const offered = meta.actions?.find((a) => a.command === name && !a.each);
    const command = commands.find((c) => c.name === name);
    onAction(offered ?? { command: name, prefill: {} }, offered && command ? prefillFor(offered, command, meta, record, today ?? todayIso()) : {});
  };

  const actions = actionsFor(meta, record)
    .map((action) => ({ action, command: commands.find((c) => c.name === action.command) }))
    .filter((x): x is { action: typeof x.action; command: NonNullable<typeof x.command> } => x.command !== undefined);

  // History's "Restore this version": the record type's restore command, when the caller has it (slice-1-hardening H17).
  const restoreCommand = meta.restore ? commands.find((c) => c.name === meta.restore!.command) : undefined;
  const restore = meta.restore && restoreCommand ? { action: meta.restore, command: restoreCommand } : undefined;

  // The PDF section and the Attachments tab need the documents client (spec D46-D49).
  const showAttachments = Boolean(meta.attachments && documents);
  const tabs: Tab[] = ['details', ...(meta.history ? (['history'] as const) : []), ...(showAttachments ? (['attachments'] as const) : [])];
  const tabLabel = (name: Tab) => t(name === 'details' ? 'record.details' : name === 'history' ? 'record.history' : 'record.attachments');
  const onTabKey = (e: KeyboardEvent<HTMLButtonElement>) => {
    const index = tabs.indexOf(tab);
    const next =
      e.key === 'ArrowRight' ? tabs[(index + 1) % tabs.length] : e.key === 'ArrowLeft' ? tabs[(index - 1 + tabs.length) % tabs.length] : e.key === 'Home' ? tabs[0] : e.key === 'End' ? tabs[tabs.length - 1] : undefined;
    if (!next) return;
    e.preventDefault();
    setTab(next);
    tabRefs.current[next]?.focus();
  };

  return (
    <div ref={root} className="page record">
      <RecordHeader
        kind={text(meta.label)}
        title={title}
        {...(numberValue && meta.numberField !== meta.titleField ? { number: numberValue } : {})}
        {...(statusText ? { status: { label: statusText, tone: 'neutral' as const } } : {})}
        facts={primary.map((field) => ({ label: text(field.label), value: valueOf(field) || <span className="muted">—</span> }))}
        actions={
          actions.length > 0 || files.length > 0 ? (
            <div className="button-row" role="group" aria-label={t('record.actions')}>
              {actions.map(({ action, command }) =>
                action.each ? (
                  <EachAction
                    key={`${action.command}:each`}
                    action={{ ...action, each: action.each }}
                    command={command}
                    label={action.label ? text(action.label) : commandLabel(action.command)}
                    record={record}
                    client={client}
                    {...(plans ? { plans } : {})}
                    companyId={companyId}
                    {...(planMaxSteps !== undefined ? { planMaxSteps } : {})}
                    today={today ?? todayIso()}
                    commandLabel={commandLabel}
                    onCommitted={refresh}
                  />
                ) : (
                  <button
                    // One command may be offered twice (production's Change and Change lines): its label tells them apart.
                    key={`${action.command}:${action.when?.equals ?? ''}:${action.label ? JSON.stringify(action.label) : ''}`}
                    type="button"
                    className="button"
                    onClick={() => onAction(action, prefillFor(action, command, meta, record, today ?? todayIso()))}
                  >
                    {action.label ? text(action.label) : commandLabel(action.command)}
                  </button>
                ),
              )}
              {files.map((file) => (
                <button key={`download:${file.id}`} type="button" className="button" onClick={() => void download(file.route)}>
                  {text(file.label)}
                </button>
              ))}
            </div>
          ) : undefined
        }
      />
      {downloadFailed && (
        <p className="notice notice-danger" role="alert">
          {t('record.downloadFailed')}
        </p>
      )}

      <div className="tabs" role="tablist" aria-label={t('record.tabs')}>
        {tabs.map((name) => (
          <button
            key={name}
            ref={(el) => {
              tabRefs.current[name] = el;
            }}
            type="button"
            role="tab"
            id={`${baseId}-tab-${name}`}
            aria-controls={`${baseId}-panel-${name}`}
            aria-selected={tab === name}
            tabIndex={tab === name ? 0 : -1}
            className="tab"
            onClick={() => setTab(name)}
            onKeyDown={onTabKey}
          >
            {tabLabel(name)}
          </button>
        ))}
      </div>

      <div role="tabpanel" id={`${baseId}-panel-details`} aria-labelledby={`${baseId}-tab-details`} hidden={tab !== 'details'} className="record-panel">
        {warningFields.flatMap((field) =>
          // One amber notice per warning, in order (PW114), worded by the shared renderer of command-warnings.
          warningsOf(values[field.name]).map((warning, index) => (
            <WarningList
              key={`${field.name}-${index}`}
              warnings={[warning]}
              title={null}
              onSuggestion={(suggestion) => runSuggested(suggestion.command)}
            />
          )),
        )}
        <EInvoiceWarning entity={meta.entity} record={record} records={records} client={client} companyId={companyId} refreshed={refreshed} />
        {problemFields.map((field) => (
          <RecordProblem key={field.name} field={field} value={values[field.name]} onSuggestion={runSuggested} />
        ))}
        {meta.document && documents && (
          <DocumentPdfSection
            documentType={meta.document}
            documentNo={record.id}
            documents={documents}
            client={client}
            companyId={companyId}
            onAction={onAction}
          />
        )}
        {meta.document && documents && (
          <DocumentEmailsSection documentType={meta.document} documentNo={record.id} client={client} companyId={companyId} />
        )}

        {details.length > 0 && (
          <dl className="record-fields">
            {details.map((field) => (
              <div key={field.name} className="record-field">
                <dt>{text(field.label)}</dt>
                <dd>{valueOf(field) || <span className="muted">—</span>}</dd>
              </div>
            ))}
          </dl>
        )}

        {orderedSections.map((section) => {
          const heading = text(section.label);
          const list = (
            <dl className="record-fields">
              {section.resolvedFields.map((field) => (
                <div key={field.name} className="record-field">
                  <dt>{text(field.label)}</dt>
                  <dd>{valueOf(field) || <span className="muted">—</span>}</dd>
                </div>
              ))}
            </dl>
          );
          return section.collapsed ? (
            <section key={section.id} className="record-section" aria-label={heading}>
              <details>
                <summary>{heading}</summary>
                {list}
              </details>
            </section>
          ) : (
            <section key={section.id} className="record-section" aria-label={heading}>
              <h3>{heading}</h3>
              {list}
            </section>
          );
        })}

        {lines.map((field) => {
          const rows = Array.isArray(values[field.name]) ? (values[field.name] as Record<string, unknown>[]) : [];
          const children = (field.fields ?? []).filter((f) => f.type !== 'id' && !f.hints?.hidden);
          return (
            // Named by its label, so the section is a landmark people and tests find by name (planning MRP83).
            <section key={field.name} className="record-section" aria-label={text(field.label)}>
              <Grid
                caption={text(field.label)}
                boxLabel={`${title} · ${text(field.label)}`}
                columns={withReservedByRuleMarker(withPriceRuleMarker(fieldColumns(children, { text, ...(currency ? { currency } : {}), openRecord: onOpenRecord, records }), field.fields ?? []), field.fields ?? [])}
                rows={displayRows(children, rows, text)}
                rowKey={(row) => String(rows.indexOf(row)) + JSON.stringify(row)}
              />
            </section>
          );
        })}

        {meta.journal && meta.numberField && typeof values[meta.numberField] === 'string' && values[meta.numberField] !== '' && (
          <JournalSection documentNo={values[meta.numberField] as string} client={client} companyId={companyId} openExplain={openExplain} />
        )}

        {(meta.related ?? []).map((related) => (
          <RelatedList
            key={`${related.id}:${refreshed}`}
            related={related}
            recordId={record.id}
            title={title}
            recordValues={values}
            client={client}
            companyId={companyId}
            queries={queries}
            records={records}
            {...(baseCurrency ? { currency: baseCurrency } : {})}
            openExplain={openExplain}
            onOpenRecord={onOpenRecord}
          />
        ))}
      </div>

      {meta.history && (
        <div role="tabpanel" id={`${baseId}-panel-history`} aria-labelledby={`${baseId}-tab-history`} hidden={tab !== 'history'} className="record-panel">
          {historyOpened && (
            <HistoryPanel
              stream={record.stream}
              version={record.version}
              meta={meta}
              client={client}
              companyId={companyId}
              commandLabel={commandLabel}
              {...(restore ? { onRestore: (version: number) => onAction(restore.action, prefillFor(restore.action, restore.command, meta, record, today ?? todayIso(), version)) } : {})}
            />
          )}
        </div>
      )}

      {showAttachments && documents && (
        <div role="tabpanel" id={`${baseId}-panel-attachments`} aria-labelledby={`${baseId}-tab-attachments`} hidden={tab !== 'attachments'} className="record-panel">
          {attachmentsOpened && (
            <AttachmentsPanel
              stream={record.stream}
              client={client}
              documents={documents}
              companyId={companyId}
              canAdd={uploadPermitted && commands.some((c) => c.name === ATTACHMENT_ADD)}
              canRemove={commands.some((c) => c.name === ATTACHMENT_REMOVE)}
            />
          )}
        </div>
      )}

      <ExplainPanel
        target={explain?.target ?? null}
        title={explain?.title ?? ''}
        client={client}
        companyId={companyId}
        records={records}
        commandLabel={commandLabel}
        onOpenRecord={onOpenRecord}
        onClose={() => setExplain(null)}
      />
    </div>
  );
}

/** Loads the history the first time the tab opens (and again when the record's version changed). */
function HistoryPanel({
  stream,
  version,
  meta,
  client,
  companyId,
  commandLabel,
  onRestore,
}: {
  stream: string;
  version: number;
  meta: RecordViewProps['meta'];
  client: RecordViewProps['client'];
  companyId: string;
  commandLabel: (command: string) => string;
  onRestore?: (version: number) => void;
}) {
  const { t } = useI18n();
  const [history, setHistory] = useState<RecordHistory | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    setFailed(false);
    client.history(stream, companyId).then(
      (found) => live && setHistory(found),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, stream, version, companyId]);
  if (failed) {
    return (
      <p className="notice notice-danger" role="alert">
        {t('history.loadFailed')}
      </p>
    );
  }
  if (!history) return <p className="muted">{t('app.loading')}</p>;
  return <HistoryTable history={history} meta={meta} commandLabel={commandLabel} {...(onRestore ? { onRestore } : {})} />;
}

/** The document's journal entries; every amount opens the explain panel on its line (E2). */
function JournalSection({
  documentNo,
  client,
  companyId,
  openExplain,
}: {
  documentNo: string;
  client: RecordViewProps['client'];
  companyId: string;
  openExplain: OpenExplain;
}) {
  const { t, locale } = useI18n();
  const [explanation, setExplanation] = useState<Explanation | null | undefined>(undefined);
  const [failed, setFailed] = useState(false);
  const [more, setMore] = useState<'idle' | 'loading' | 'failed'>('idle');
  const live = useRef(true);
  useEffect(() => {
    live.current = true;
    setExplanation(undefined);
    setFailed(false);
    client.explain({ kind: 'document', documentNo }, companyId).then(
      (found) => live.current && setExplanation(found),
      () => live.current && setFailed(true),
    );
    return () => {
      live.current = false;
    };
  }, [client, documentNo, companyId]);

  /** The next page of a document with many entries (after the last sequence shown). */
  const loadMore = () => {
    const current = explanation;
    const last = current?.entries[current.entries.length - 1];
    if (!current || !last) return;
    setMore('loading');
    client.explain({ kind: 'document', documentNo }, companyId, { after: last.sequence }).then(
      (next) => {
        if (!live.current) return;
        setExplanation(next ? { ...next, entries: [...current.entries, ...next.entries] } : { ...current, truncated: false });
        setMore('idle');
      },
      () => live.current && setMore('failed'),
    );
  };

  const titleId = useId();
  const heading = (
    <h2 id={titleId} className="section-title">
      {t('record.journal')}
    </h2>
  );
  if (failed) {
    return (
      <section className="record-section" aria-labelledby={titleId}>
        {heading}
        <p className="notice notice-danger" role="alert">
          {t('explain.failed')}
        </p>
      </section>
    );
  }
  if (explanation === undefined) return null;
  if (explanation === null || explanation.entries.length === 0) return null;
  const show = (value: string) => (isCanonicalDecimal(value) && compareDecimals(value, '0') !== 0 ? formatAmount(value, locale, 2) : '');

  return (
    <section className="record-section" aria-labelledby={titleId}>
      {heading}
      {explanation.entries.map((entry) => {
        const currencies = [...new Set(entry.lines.map((l) => l.currency))];
        const currency = currencies.length === 1 ? currencies[0] : undefined;
        const header = (label: string) => (currency ? `${label} (${currency})` : label);
        const document = entry.documentNo ?? documentNo;
        return (
          <ScrollBox key={entry.sequence} className="grid-scroll journal-entry">
            <table className="grid">
              <caption className="grid-caption">{`${document} · ${formatAmountDate(entry.postingDate, locale)}`}</caption>
              <thead>
                <tr>
                  <th scope="col">{t('journal.account')}</th>
                  <th scope="col">{t('journal.description')}</th>
                  <th scope="col" data-align="right">
                    {header(t('journal.debit'))}
                  </th>
                  <th scope="col" data-align="right">
                    {header(t('journal.credit'))}
                  </th>
                </tr>
              </thead>
              <tbody>
                {entry.lines.map((line) => {
                  const cell = (value: string) => {
                    const text = show(value);
                    if (!text) return '';
                    return (
                      <button
                        type="button"
                        className="explain-amount"
                        aria-label={t('explain.amountLabel', { label: t('explain.accountLabel', { account: line.account }), amount: text })}
                        onClick={() =>
                          openExplain(
                            { kind: 'line', sequence: entry.sequence, line: line.index },
                            t('explain.lineTitle', { document, account: line.account }),
                          )
                        }
                      >
                        {text}
                      </button>
                    );
                  };
                  return (
                    <tr key={line.index}>
                      <td>
                        <span className="journal-account">{line.account}</span>
                        {line.accountName && <span className="journal-account-name"> {line.accountName}</span>}
                      </td>
                      <td>{line.description ?? ''}</td>
                      <td data-align="right">{cell(line.debit)}</td>
                      <td data-align="right">{cell(line.credit)}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </ScrollBox>
        );
      })}
      {explanation.truncated && (
        <div className="form-actions">
          <button type="button" className="button" disabled={more === 'loading'} onClick={loadMore}>
            {t('explain.more')}
          </button>
          {more === 'failed' && (
            <span className="field-error-message" role="alert">
              {t('explain.failed')}
            </span>
          )}
        </div>
      )}
    </section>
  );
}

function formatAmountDate(iso: string, locale: 'et' | 'en'): string {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(iso);
  if (!m) return iso;
  return locale === 'et' ? `${m[3]}.${m[2]}.${m[1]}` : iso;
}

/**
 * What clicking a related row does: open its record when the entity has one; for an account's journal lines
 * (entity `journal-line`, id `{sequence}:{index}`, spec chart-of-accounts A8) explain that line; otherwise nothing.
 */
/** The record a related row opens (its id, or its query's openField and link, OW17, OW19), when that record type exists. */
function openedRecord(query: QueryMeta, records: RecordViewProps['records'], row: Record<string, unknown>): { entity: string; id: string } | undefined {
  const target = rowRecord(query.entity, row, query);
  return target && records.some((r) => r.entity === target.entity) ? target : undefined;
}

/** The openField names a column with a link hint: each row names its own record type (the stock ledger, OW19). */
function linkedOpenField(query: QueryMeta): boolean {
  return query.openField !== undefined && query.columns.some((c) => c.name === query.openField && c.hints?.link !== undefined);
}

function rowActivation(
  query: QueryMeta,
  records: RecordViewProps['records'],
  recordId: string,
  onOpenRecord: (entity: string, id: string) => void,
  openExplain: OpenExplain,
  t: ReturnType<typeof useI18n>['t'],
): ((row: Record<string, unknown>) => void) | undefined {
  const entity = query.entity;
  if (linkedOpenField(query) || records.some((r) => r.entity === entity)) {
    return (row) => {
      const target = openedRecord(query, records, row);
      if (target) onOpenRecord(target.entity, target.id);
    };
  }
  if (entity === 'journal-line') {
    return (row) => {
      const key = /^(\d+):(\d+)$/.exec(typeof row.id === 'string' ? row.id : '');
      if (!key) return;
      const document = typeof row.documentNo === 'string' && row.documentNo !== '' ? row.documentNo : `#${key[1]}`;
      openExplain({ kind: 'line', sequence: key[1]!, line: Number(key[2]) }, t('explain.lineTitle', { document, account: recordId }));
    };
  }
  return undefined;
}

/** Rows of a query that belong to this record; each opens its own record. */
function RelatedList({
  related,
  recordId,
  title,
  recordValues,
  client,
  companyId,
  queries,
  records,
  currency,
  openExplain,
  onOpenRecord,
}: {
  related: RelatedMeta;
  recordId: string;
  /** The record's title: the box around the table is named by it and the list, the section by the list alone (#955). */
  title: string;
  /** The record's own values: an order's unit costs say what is not booked yet, which the order knows (#910). */
  recordValues: Record<string, unknown>;
  client: RecordViewProps['client'];
  companyId: string;
  queries: RecordViewProps['queries'];
  records: RecordViewProps['records'];
  currency?: string;
  openExplain: OpenExplain;
  onOpenRecord: (entity: string, id: string) => void;
}) {
  const { t, text } = useI18n();
  const query = queries.find((q) => q.name === related.query);
  // Every page of the related list, the record's id as the filter (spec slice-1-hardening H14).
  const filter = useMemo(() => ({ [related.filter]: recordId }), [related.filter, recordId]);
  const { rows, failed, more, loadingMore } = usePagedQuery(client, related.query, companyId, filter);

  const fields = useMemo(() => {
    const all = (query?.columns ?? []).filter((c) => c.type !== 'id' && !c.hints?.hidden);
    if (!related.columns) return all;
    return related.columns.map((name) => all.find((c) => c.name === name)).filter((c): c is FieldMeta => c !== undefined);
  }, [query, related.columns]);

  const titleId = useId();
  const label = text(related.label);
  if (!query) return null;
  const titleField = fields.find((f) => f.type === 'text');
  const activate = rowActivation(query, records, recordId, onOpenRecord, openExplain, t);
  // Amounts carry the rows' own currency when they say it; otherwise the company's.
  const rowCurrencies = new Set((rows ?? []).map((r) => r.currency).filter((c): c is string => typeof c === 'string' && c !== ''));
  const listCurrency = rowCurrencies.size === 1 ? [...rowCurrencies][0] : rowCurrencies.size === 0 ? currency : undefined;
  return (
    <section className="record-section" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {label}
      </h2>
      {failed && (
        <p className="notice notice-danger" role="alert">
          {t('view.loadFailed')}
        </p>
      )}
      {rows === null && !failed && <p className="muted">{t('app.loading')}</p>}
      {rows !== null && (
        <Grid
          caption={label}
          boxLabel={`${title} · ${label}`}
          columns={withReversalDifferenceMarkers(
            fieldColumns(fields, {
              text,
              ...(listCurrency ? { currency: listCurrency } : {}),
              openExplain,
              rowTitle: (row) => (titleField ? String(row[titleField.name] ?? '') : ''),
              openRecord: onOpenRecord,
              records,
            }),
            (row) => ({ ...row, status: recordValues.status, wip: recordValues.wip, costPending: recordValues.costPending }),
          )}
          rows={displayRows(fields, rows, text)}
          rowKey={(row) => String(row.id ?? JSON.stringify(row))}
          {...(activate ? { onRowActivate: activate } : {})}
          {...(linkedOpenField(query) || records.some((r) => r.entity === query.entity)
            ? { rowHref: (row: Record<string, unknown>) => (openedRecord(query, records, row) ? recordHref(query.entity, row, query) : undefined) }
            : {})}
          emptyText={t('grid.empty')}
        />
      )}
      {more && <ShowMore onClick={more} loading={loadingMore} />}
    </section>
  );
}
