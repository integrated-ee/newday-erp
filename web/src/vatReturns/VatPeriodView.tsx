import * as Dialog from '@radix-ui/react-dialog';
import { IconX } from '@tabler/icons-react';
import { useId, useState } from 'react';
import { Link } from 'react-router';
import type {
  TaxDocumentRef,
  TaxPeriodDetail,
  TaxReturnAnnex,
  TaxReturnAnnexLayout,
  TaxReturnAnnexRow,
  TaxReturnFile,
  TaxReturnFiling,
  TaxReturnPartyRow,
  TaxReturnSource,
} from '../api/vatReturns';
import type { CommandResult, TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { formatDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import { localizeError } from '../i18n/serverText';
import { ExplainableAmount } from '../records/ExplainableAmount';
import { useSession } from '../shell/session';
import { oneId, outcomeOf, sessionBoundIds, spendsIds } from '../views/commandIds';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { boxCode, labelIn, money, periodText, signedMoney } from './format';
import { PeriodStatus } from './status';
import { NO_AUTOFILL } from '../widgets/noAutofill';

/*
 * One tax period (spec vat-returns-web VR52-VR62): the return as it would be filed now, every amount the server's;
 * explain lists the sources the preview carries (no request); the XML as previewed and as filed; filing and amending
 * simulate first with the preview's hash, then execute the same payload; the filings with the authority's answer;
 * late documents and the changes since the last filing; the reconciliation with the books and its warnings.
 */

/** What an explain dialog lists: a box's or a buyer amount's documents, or a formula box's terms. */
type Explained =
  | { kind: 'sources'; title: string; sources: TaxReturnSource[]; total: string }
  | { kind: 'terms'; title: string; terms: { label: string; amount: string }[]; total: string };

/** A filing simulated and waiting for the person's confirmation. */
interface Pending {
  command: 'vat.file-return' | 'vat.amend-return';
  /** The payload without its id: what its command id is bound to (commandIds.ts). */
  key: string;
  /** Sent again as it is when the person retries, so a lost answer cannot file twice (same command id). */
  payload: Record<string, unknown>;
  /** The file the command files; null when it files nothing (an amendment whose late documents change nothing). */
  fileName: string | null;
  payable: string | null;
  /** Why the last attempt to execute got no answer; null before one. */
  failed: string | null;
}

const FILE = 'vat.file-return';
const AMEND = 'vat.amend-return';

/** Saves `file` exactly as the server wrote it. */
function download(file: TaxReturnFile): void {
  const url = URL.createObjectURL(new Blob([file.content], { type: file.mediaType }));
  const link = document.createElement('a');
  link.href = url;
  link.download = file.fileName;
  link.style.display = 'none';
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/** The payable a simulated filing settles (`vat.return-settled`), as the server wrote it; null when it settles nothing. */
function payableOf(result: CommandResult): string | null {
  const settled = result.events.find((e) => e.type === 'vat.return-settled');
  const payable = settled?.data.payable;
  return typeof payable === 'string' || typeof payable === 'number' ? String(payable) : null;
}

/** The file name of a simulated filing; null when it files nothing. */
function fileNameOf(result: CommandResult): string | null {
  const filed = result.events.find((e) => e.type === 'vat.return-filed' || e.type === 'vat.return-amended');
  const file = filed?.data.file;
  return typeof file === 'object' && file !== null && typeof (file as Record<string, unknown>).fileName === 'string' ? ((file as Record<string, unknown>).fileName as string) : null;
}

export function VatPeriodView({ detail, onReread }: { detail: TaxPeriodDetail; onReread: () => void }) {
  const { t, locale } = useI18n();
  const { client, company, catalog, permitted } = useSession();
  const preview = detail.preview;
  const may = (command: string) => permitted?.(command) ?? true;
  const [channel, setChannel] = useState('manual');
  const [explained, setExplained] = useState<Explained | null>(null);
  const [pending, setPending] = useState<Pending | null>(null);
  const [refusal, setRefusal] = useState<string[] | null>(null);
  /** The filing or marking a policy rule held for a person's approval (#812): its approval id; nothing changed yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const filingIds = sessionBoundIds(client, `${company.id}:vat-filing`, oneId);
  // What the person confirmed: the preview's file hash and keys at the time, so a reread that changes either asks again
  // (review of #409, m1).
  const [confirmedFor, setConfirmedFor] = useState<string | null>(null);
  const channelId = useId();
  const confirmId = useId();
  const returnName = labelIn(detail.returnLabels, locale, detail.returnCode);
  const errorText = (error: TypedError) => localizeError(error, catalog.messages, locale).message;
  const amountOf = (code: string) => preview.return.boxes.find((b) => b.code === code)?.amount ?? '0';

  const command = preview.next === 'file' && may(FILE) ? FILE : preview.next === 'amend' && may(AMEND) ? AMEND : null;
  // Spec issued-numbers-and-annex-warnings decision 12: a warning with a confirmKey (a party an annex leaves out) holds
  // filing back until the person ticks the confirmation; filing then confirms every such key.
  const confirmKeys = preview.warnings.flatMap((w) => (w.args?.confirmKey ? [w.args.confirmKey] : []));
  const needsConfirmation = confirmKeys.length > 0;
  const confirmation = `${preview.file?.hash ?? ''}\n${confirmKeys.join('\n')}`;
  const confirmed = confirmedFor === confirmation;
  const blocked = preview.file === null || preview.errors.length > 0 || (needsConfirmation && !confirmed);
  const channels = preview.channels.some((c) => c.code === 'manual') ? preview.channels : [{ code: 'manual', electronic: false, formats: null }, ...preview.channels];
  const channelName = (code: string) => (code === 'manual' ? t('vat.channel.manual') : code);

  async function start(name: typeof FILE | typeof AMEND) {
    if (busy || preview.file === null) return;
    const body = {
      returnCode: detail.returnCode,
      periodStart: detail.start,
      channel,
      expectedHash: preview.file.hash,
      ...(needsConfirmation ? { confirmedWarnings: confirmKeys } : {}),
    };
    // Filing the same return again while it waits for approval (or after no answer) is the same command: the same id,
    // so the server answers the same approval instead of a second filing (#812, commandIds.ts). The filings recorded so
    // far are part of it: once one more is recorded (a filing approved, then rejected by the authority), filing the same
    // file again is a new filing, with a new id (review 2 of #871).
    const key = JSON.stringify([name, body, detail.filings.length]);
    const payload = { commandId: filingIds.for(key), ...body };
    setRefusal(null);
    setWaiting(null);
    setBusy(true);
    try {
      const result = await client.simulate(name, payload, company.id);
      if (result.status === 'refused') {
        if (spendsIds(result.errors)) filingIds.spend(key);
        setRefusal(result.errors.map(errorText));
        return;
      }

      const fileName = fileNameOf(result) ?? (name === FILE ? preview.file.fileName : null);
      setPending({ command: name, key, payload, fileName, payable: fileName === null ? null : payableOf(result), failed: null });
    } catch {
      setRefusal([t('vat.failed')]);
    } finally {
      setBusy(false);
    }
  }

  async function confirm() {
    if (!pending || busy) return;
    const { command: name, key, payload } = pending;
    setBusy(true);
    let answered = false;
    try {
      filingIds.send(key);
      const result = await client.execute(name, payload, company.id);
      filingIds.settle(key, outcomeOf(result), result.approvalId);
      answered = true;
      setPending(null);
      if (result.status === 'refused') setRefusal(result.errors.map(errorText));
      // Held for approval (#812): the period is reread and shows it unchanged; this says why.
      if (result.status === 'pending-approval') setWaiting(result.approvalId ?? '');
    } catch {
      // No answer: the command may or may not have run. The dialog stays with the same payload, so File sends the
      // same command id again and the server answers the first run instead of filing twice.
      setPending((p) => (p ? { ...p, failed: t('vat.noAnswer') } : p));
    } finally {
      setBusy(false);
      if (answered) onReread();
    }
  }

  const sourcesOf = (title: string, sources: TaxReturnSource[], total: string): Explained => ({ kind: 'sources', title, sources, total });

  return (
    <>
      <h1 className="page-title">{returnName}</h1>
      <dl className="vat-period-facts">
        <dt>{t('vat.period')}</dt>
        <dd>{periodText(detail.start, detail.end, locale)}</dd>
        {detail.dueDate !== null && (
          <>
            <dt>{t('vat.dueDate')}</dt>
            <dd>{formatDate(detail.dueDate, locale)}</dd>
          </>
        )}
        <dt>{t('vat.status')}</dt>
        <dd>
          <PeriodStatus period={{ status: detail.status, overdue: detail.overdue, filingPending: detail.filingPending, lateDocuments: detail.lateDocuments.length }} />
        </dd>
      </dl>

      {!detail.ended && <p className="notice notice-warning">{t('vat.notEnded')}</p>}
      {!detail.required && <p className="notice">{t('vat.notRequired')}</p>}
      {preview.errors.length > 0 && (
        <div className="notice notice-danger" role="alert">
          {preview.errors.map((error, i) => (
            <p key={`${error.code}-${i}`}>{errorText(error)}</p>
          ))}
        </div>
      )}
      {needsConfirmation && (
        <div className="notice notice-warning" role="status">
          {preview.warnings
            .filter((w) => w.args?.confirmKey)
            .map((warning, i) => {
              // The warning names the party by number only; its current name comes from the period read, in bold
              // before the text (spec command-warnings CW58, issued-numbers IN52).
              const party = preview.warningParties.find((p) => p.confirmKey === warning.args?.confirmKey);
              return (
                <p key={`${warning.code}-${i}`}>
                  {party && party.name !== '' && (
                    <>
                      <strong>{party.name}</strong>{' '}
                    </>
                  )}
                  <span>{errorText(warning)}</span>
                </p>
              );
            })}
          {command !== null && (
            <label className="vat-confirm" htmlFor={confirmId}>
              <input {...NO_AUTOFILL} id={confirmId} type="checkbox" checked={confirmed} onChange={(e) => setConfirmedFor(e.target.checked ? confirmation : null)} /> {t('vat.confirmLeftOut')}
            </label>
          )}
        </div>
      )}
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}
      {refusal !== null && refusal.length > 0 && (
        <div className="notice notice-danger" role="alert">
          {refusal.map((message, i) => (
            <p key={i}>{message}</p>
          ))}
        </div>
      )}

      <div className="button-row vat-actions no-print">
        {preview.file !== null && (
          <button type="button" className="button" onClick={() => download(preview.file!)}>
            {t('vat.downloadPreview')}
          </button>
        )}
        {command !== null && (
          <>
            <div className="field field-inline">
              <label className="field-label" htmlFor={channelId}>
                {t('vat.channel')}
              </label>
              <select {...NO_AUTOFILL} id={channelId} className="input" value={channel} onChange={(e) => setChannel(e.target.value)}>
                {channels.map((c) => (
                  <option key={c.code} value={c.code}>
                    {channelName(c.code)}
                  </option>
                ))}
              </select>
            </div>
            <button type="button" className="button button-primary" disabled={blocked || busy} onClick={() => void start(command)}>
              {command === FILE ? t('vat.file') : t('vat.amend')}
            </button>
          </>
        )}
      </div>

      <BoxesTable detail={detail} onExplain={setExplained} amountOf={amountOf} />

      {detail.layout.annexes.map((layout) => {
        const annex = preview.return.annexes.find((a) => a.code === layout.code);
        return annex ? <AnnexTable key={layout.code} layout={layout} annex={annex} onExplain={(title, sources, total) => setExplained(sourcesOf(title, sources, total))} /> : null;
      })}

      {detail.filings.length > 0 && <FilingsTable filings={detail.filings} channelName={channelName} />}
      {detail.lateDocuments.length > 0 && <LateDocuments documents={detail.lateDocuments} />}
      <Changes detail={detail} />
      <Reconciliation detail={detail} errorText={errorText} />

      <ExplainDialog explained={explained} onClose={() => setExplained(null)} />

      <Dialog.Root open={pending !== null} onOpenChange={(open) => !open && !busy && setPending(null)}>
        <Dialog.Portal>
          <Dialog.Overlay className="overlay" />
          <Dialog.Content className="explain-panel vat-confirm" aria-describedby={undefined}>
            <div className="explain-panel-header">
              <Dialog.Title className="explain-panel-title">{pending?.command === AMEND ? t('vat.confirmAmend') : t('vat.confirmFile')}</Dialog.Title>
            </div>
            <div className="explain-panel-body">
              {pending !== null && pending.fileName === null ? (
                <p>{t('vat.nothingToFile')}</p>
              ) : (
                <dl className="vat-period-facts">
                  <dt>{t('vat.fileName')}</dt>
                  <dd>{pending?.fileName}</dd>
                  {pending?.payable != null && (
                    <>
                      <dt>{t('vat.payable')}</dt>
                      <dd className="numeric">{`${money(pending.payable, locale)} ${company.baseCurrency ?? ''}`.trim()}</dd>
                    </>
                  )}
                </dl>
              )}
              {pending?.failed != null && (
                <p className="notice notice-danger" role="alert">
                  {pending.failed}
                </p>
              )}
              <div className="button-row">
                <button type="button" className="button button-primary" disabled={busy} onClick={() => void confirm()}>
                  {t('vat.confirm')}
                </button>
                <Dialog.Close className="button" disabled={busy}>
                  {t('vat.cancel')}
                </Dialog.Close>
              </div>
            </div>
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </>
  );
}

function BoxesTable({ detail, onExplain, amountOf }: { detail: TaxPeriodDetail; onExplain: (explained: Explained) => void; amountOf: (code: string) => string }) {
  const { t, locale } = useI18n();
  const titleId = useId();
  const values = new Map(detail.preview.return.boxes.map((b) => [b.code, b]));
  const boxName = (code: string) => t('vat.boxNamed', { code: boxCode(code) });
  return (
    <section className="vat-section">
      <h2 id={titleId} className="section-title">
        {t('vat.boxes')}
      </h2>
      <ScrollBox>
        <table className="grid" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('vat.box')}</th>
              <th scope="col">{t('vat.description')}</th>
              <th scope="col" data-align="right">
                {t('vat.amount')}
              </th>
            </tr>
          </thead>
          <tbody>
            {detail.layout.boxes.map((box) => {
              const value = values.get(box.code);
              const amount = value?.amount ?? '0';
              const sources = value?.sources ?? [];
              const name = boxName(box.code);
              let explain: Explained | null = null;
              if (box.formula !== null) {
                explain = {
                  kind: 'terms',
                  title: name,
                  terms: box.formula.map((term) => ({ label: `${boxName(term.box)} × ${formatDecimal(term.factor, locale)}`, amount: amountOf(term.box) })),
                  total: amount,
                };
              } else if (sources.length > 0) {
                explain = { kind: 'sources', title: name, sources, total: amount };
              }

              return (
                <tr key={box.code}>
                  <th scope="row">{boxCode(box.code)}</th>
                  <td>{labelIn(box.labels, locale, box.code)}</td>
                  <td data-align="right" className="numeric">
                    {explain !== null ? <ExplainableAmount value={amount} label={name} scale={2} onExplain={() => onExplain(explain)} /> : money(amount, locale)}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>
    </section>
  );
}

function AnnexTable({ layout, annex, onExplain }: { layout: TaxReturnAnnexLayout; annex: TaxReturnAnnex; onExplain: (title: string, sources: TaxReturnSource[], total: string) => void }) {
  const { locale } = useI18n();
  const titleId = useId();
  const title = labelIn(layout.labels, locale, layout.code);
  return (
    <section className="vat-section">
      <h2 id={titleId} className="section-title">
        {title}
      </h2>
      <ScrollBox>
        <table className="grid" aria-labelledby={titleId}>
          {layout.grouping === 'per-party' ? (
            <PartyRows layout={layout} rows={annex.partyRows ?? []} onExplain={onExplain} />
          ) : (
            <DocumentRows rows={annex.rows} />
          )}
        </table>
      </ScrollBox>
    </section>
  );
}

function DocumentRows({ rows }: { rows: TaxReturnAnnexRow[] }) {
  const { t, locale } = useI18n();
  return (
    <>
      <thead>
        <tr>
          <th scope="col">{t('vat.registryCode')}</th>
          <th scope="col">{t('vat.name')}</th>
          <th scope="col">{t('vat.document')}</th>
          <th scope="col">{t('vat.date')}</th>
          <th scope="col" data-align="right">
            {t('vat.net')}
          </th>
          <th scope="col" data-align="right">
            {t('vat.rate')}
          </th>
          <th scope="col" data-align="right">
            {t('vat.base')}
          </th>
          <th scope="col" data-align="right">
            {t('vat.tax')}
          </th>
          <th scope="col">{t('vat.codes')}</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((row, i) => (
          <tr key={`${row.documentKind}:${row.documentNo}:${row.rate ?? ''}:${i}`}>
            <td>{row.partyRegistrationNumber ?? ''}</td>
            <td>{row.partyName}</td>
            <td>
              <DocumentLink kind={row.documentKind} no={row.documentNo} text={row.listedNo} />
            </td>
            <td className="numeric">{formatDate(row.documentDate, locale)}</td>
            <td data-align="right" className="numeric">
              {money(row.documentNet, locale)}
            </td>
            <td data-align="right" className="numeric">
              {row.rate !== null ? formatDecimal(row.rate, locale) : ''}
            </td>
            <td data-align="right" className="numeric">
              {money(row.base, locale)}
            </td>
            <td data-align="right" className="numeric">
              {money(row.tax, locale)}
            </td>
            <td>{row.codes.join(', ')}</td>
          </tr>
        ))}
      </tbody>
    </>
  );
}

function PartyRows({ layout, rows, onExplain }: { layout: TaxReturnAnnexLayout; rows: TaxReturnPartyRow[]; onExplain: (title: string, sources: TaxReturnSource[], total: string) => void }) {
  const { t, locale } = useI18n();
  return (
    <>
      <thead>
        <tr>
          <th scope="col">{t('vat.vatNumber')}</th>
          <th scope="col">{t('vat.name')}</th>
          {layout.columns.map((c) => (
            <th key={c.code} scope="col" data-align="right">
              {labelIn(c.labels, locale, c.code)}
            </th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map((row) => {
          const party = row.vatNumber ?? t('vat.noVatNumber');
          return (
            <tr key={row.vatNumber ?? ''}>
              <th scope="row">{party}</th>
              <td>{row.partyName}</td>
              {layout.columns.map((c) => {
                const amount = row.amounts.find((a) => a.column === c.code);
                const value = amount?.amount ?? '0';
                const title = `${party} · ${labelIn(c.labels, locale, c.code)}`;
                return (
                  <td key={c.code} data-align="right" className="numeric">
                    {amount && amount.sources.length > 0 ? (
                      <ExplainableAmount value={value} label={title} scale={2} onExplain={() => onExplain(title, amount.sources, value)} />
                    ) : (
                      money(value, locale)
                    )}
                  </td>
                );
              })}
            </tr>
          );
        })}
      </tbody>
    </>
  );
}

/** A document as a link to its record (`/records/{kind}/{no}`). */
function DocumentLink({ kind, no, text }: { kind: string; no: string; text?: string }) {
  return <Link to={`/records/${encodeURIComponent(kind)}/${encodeURIComponent(no)}`}>{text ?? no}</Link>;
}

/** The label of a document kind: its record type's label in the contracts, else the kind. */
function useDocumentKind(): (kind: string) => string {
  const { text } = useI18n();
  const { catalog } = useSession();
  return (kind) => {
    const record = (catalog.records ?? []).find((r) => r.entity === kind);
    return record ? text(record.label) : kind;
  };
}

function ExplainDialog({ explained, onClose }: { explained: Explained | null; onClose: () => void }) {
  const { t, locale } = useI18n();
  const kindLabel = useDocumentKind();
  const returnFocus = useReturnFocus(explained !== null);
  return (
    // Not modal: the page stays readable beside the explanation, so another amount can be explained next.
    <Dialog.Root open={explained !== null} onOpenChange={(open) => !open && onClose()} modal={false}>
      <Dialog.Portal>
        <Dialog.Content className="explain-panel report-explain" aria-describedby={undefined} onCloseAutoFocus={returnFocus}>
          <div className="explain-panel-header">
            <Dialog.Title className="explain-panel-title">{explained?.title ?? ''}</Dialog.Title>
            <Dialog.Close className="button button-small button-quiet">
              <IconX size={14} stroke={1.75} aria-hidden="true" />
              {t('explain.close')}
            </Dialog.Close>
          </div>
          <div className="explain-panel-body">
            {explained?.kind === 'terms' && <h3 className="section-title">{t('vat.computedFrom')}</h3>}
            {explained?.kind === 'sources' && <h3 className="section-title">{t('vat.documents')}</h3>}
            {explained !== null && (
              <ScrollBox label={explained.title}>
                <table className="grid">
                  <tbody>
                    {explained.kind === 'sources'
                      ? explained.sources.map((s) => (
                          <tr key={`${s.documentKind}:${s.documentNo}`}>
                            <th scope="row">{kindLabel(s.documentKind)}</th>
                            <td>
                              <DocumentLink kind={s.documentKind} no={s.documentNo} />
                            </td>
                            <td data-align="right" className="numeric">
                              {money(s.amount, locale)}
                            </td>
                          </tr>
                        ))
                      : explained.terms.map((term) => (
                          <tr key={term.label}>
                            <th scope="row">{term.label}</th>
                            <td data-align="right" className="numeric">
                              {money(term.amount, locale)}
                            </td>
                          </tr>
                        ))}
                  </tbody>
                  <tfoot>
                    <tr>
                      <th scope="row">{t('vat.total')}</th>
                      {explained.kind === 'sources' && <td />}
                      <td data-align="right" className="numeric">
                        {money(explained.total, locale)}
                      </td>
                    </tr>
                  </tfoot>
                </table>
              </ScrollBox>
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function FilingsTable({ filings, channelName }: { filings: TaxReturnFiling[]; channelName: (code: string) => string }) {
  const { t } = useI18n();
  const titleId = useId();
  return (
    <section className="vat-section">
      <h2 id={titleId} className="section-title">
        {t('vat.filings')}
      </h2>
      <ScrollBox>
        <table className="grid" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('vat.filingNo')}</th>
              <th scope="col">{t('vat.kind')}</th>
              <th scope="col">{t('vat.channel')}</th>
              <th scope="col">{t('vat.status')}</th>
              <th scope="col">{t('vat.answer')}</th>
              <th scope="col">{t('vat.fileName')}</th>
            </tr>
          </thead>
          <tbody>
            {filings.map((filing) => (
              <tr key={filing.filingNo}>
                <th scope="row">{filing.filingNo}</th>
                <td>{filing.kind === 'amendment' ? t('vat.kind.amendment') : t('vat.kind.original')}</td>
                <td>{channelName(filing.channel)}</td>
                <td>{t(`vat.filing.${filing.status}`)}</td>
                <td>{[filing.reference, ...filing.problems].filter((x): x is string => x !== null && x !== '').join(', ')}</td>
                <td>
                  <button type="button" className="button button-small" onClick={() => download(filing.file)}>
                    {t('vat.download', { file: filing.file.fileName })}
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

function LateDocuments({ documents }: { documents: TaxDocumentRef[] }) {
  const { t } = useI18n();
  const kindLabel = useDocumentKind();
  const titleId = useId();
  return (
    <section className="vat-section" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {t('vat.lateDocuments')}
      </h2>
      <ul className="vat-documents">
        {documents.map((d) => (
          <li key={`${d.kind}:${d.no}`}>
            {kindLabel(d.kind)} <DocumentLink kind={d.kind} no={d.no} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function Changes({ detail }: { detail: TaxPeriodDetail }) {
  const { t, locale } = useI18n();
  const titleId = useId();
  const difference = detail.preview.difference;
  if (difference === null || (difference.boxes.length === 0 && difference.annexes.length === 0)) return null;
  const annexName = (code: string) => {
    const layout = detail.layout.annexes.find((a) => a.code === code);
    return layout ? labelIn(layout.labels, locale, code) : code;
  };
  const documents = (rows: TaxReturnAnnexRow[]) => rows.map((r) => (r.rate !== null ? `${r.listedNo} (${formatDecimal(r.rate, locale)}%)` : r.listedNo)).join(', ');
  const parties = (rows: TaxReturnPartyRow[]) => rows.map((r) => r.vatNumber ?? t('vat.noVatNumber')).join(', ');
  return (
    <section className="vat-section" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {t('vat.changes')}
      </h2>
      {difference.boxes.length > 0 && (
        <ScrollBox>
          <table className="grid" aria-labelledby={titleId}>
            <thead>
              <tr>
                <th scope="col">{t('vat.box')}</th>
                <th scope="col" data-align="right">
                  {t('vat.changeFiled')}
                </th>
                <th scope="col" data-align="right">
                  {t('vat.changeNow')}
                </th>
                <th scope="col" data-align="right">
                  {t('vat.change')}
                </th>
              </tr>
            </thead>
            <tbody>
              {difference.boxes.map((b) => (
                <tr key={b.code}>
                  <th scope="row">{boxCode(b.code)}</th>
                  <td data-align="right" className="numeric">
                    {money(b.before, locale)}
                  </td>
                  <td data-align="right" className="numeric">
                    {money(b.after, locale)}
                  </td>
                  <td data-align="right" className="numeric">
                    {signedMoney(b.change, locale)}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </ScrollBox>
      )}
      {difference.annexes.length > 0 && (
        <ul className="vat-annex-changes">
          {difference.annexes.flatMap((a) => {
            const added = a.partyAdded !== null ? parties(a.partyAdded) : documents(a.added);
            const removed = a.partyRemoved !== null ? parties(a.partyRemoved) : documents(a.removed);
            return [
              ...(added !== '' ? [<li key={`${a.code}:added`}>{t('vat.annexAdded', { annex: annexName(a.code), rows: added })}</li>] : []),
              ...(removed !== '' ? [<li key={`${a.code}:removed`}>{t('vat.annexRemoved', { annex: annexName(a.code), rows: removed })}</li>] : []),
            ];
          })}
        </ul>
      )}
    </section>
  );
}

function Reconciliation({ detail, errorText }: { detail: TaxPeriodDetail; errorText: (error: TypedError) => string }) {
  const { t, locale } = useI18n();
  const titleId = useId();
  const checks = detail.preview.reconciliation;
  if (checks.length === 0) return null;
  return (
    <section className="vat-section">
      <h2 id={titleId} className="section-title">
        {t('vat.reconciliation')}
      </h2>
      <ScrollBox>
        <table className="grid" aria-labelledby={titleId}>
          <thead>
            <tr>
              <th scope="col">{t('vat.check')}</th>
              <th scope="col" data-align="right">
                {t('vat.declared')}
              </th>
              <th scope="col" data-align="right">
                {t('vat.booked')}
              </th>
              <th scope="col" data-align="right">
                {t('vat.ledger')}
              </th>
            </tr>
          </thead>
          <tbody>
            {checks.map((c) => (
              <tr key={c.code} data-reconciles={c.reconciles || undefined}>
                <th scope="row">{labelIn(c.labels, locale, c.code)}</th>
                <td data-align="right" className="numeric">
                  {money(c.declared, locale)}
                </td>
                <td data-align="right" className="numeric">
                  {money(c.booked, locale)}
                </td>
                <td data-align="right" className="numeric">
                  {c.ledgerKnown ? money(c.ledger, locale) : '—'}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
      {detail.preview.warnings.some((w) => !w.args?.confirmKey) && (
        <div className="notice notice-warning" role="status">
          {detail.preview.warnings.filter((w) => !w.args?.confirmKey).map((warning, i) => (
            <p key={`${warning.code}-${i}`}>{errorText(warning)}</p>
          ))}
        </div>
      )}
    </section>
  );
}
