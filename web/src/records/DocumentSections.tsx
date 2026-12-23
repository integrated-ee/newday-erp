import * as Dialog from '@radix-ui/react-dialog';
import { useCallback, useContext, useEffect, useId, useState } from 'react';
import type { ApiClient } from '../api/client';
import type { DocumentsClient } from '../api/documents';
import type { AttachmentRow, DocumentStatus, RecordAction } from '../contracts/types';
import { formatDateTime } from '../format/date';
import { useI18n } from '../i18n';
import type { MessageKey } from '../i18n/messages';
import { localizeError, ServerTextContext } from '../i18n/serverText';
import { oneId, outcomeOf, useBoundIds } from '../views/commandIds';
import { Grid } from '../widgets';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { ATTACHMENT_ADD, ATTACHMENT_REMOVE, canUpload, FileDropZone, UploadList, useFileUploads, type LinkOutcome, type StoredUpload } from './AttachmentUpload';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ApprovalNotice } from '../widgets/ApprovalNotice';

/** The command that asks the render worker for a (new) version of a posted document's PDF. */
export const REQUEST_RENDER = 'documents.request-render';

/** The query listing a record's attachments (filter `record`: the record's stream). */
export const ATTACHMENT_LIST = 'attachment.list';

/** The command that sends a posted document's PDF by email (spec slice-4/email.md E43). */
export const SEND_EMAIL = 'email.send';

/** The query listing a document's emails (filters `documentType`, `documentNo`). */
export const EMAIL_LIST = 'email.list';

/** Saves a blob under a file name through a temporary link. */
export function saveBlob(blob: Blob, fileName: string) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

/**
 * The "PDF" section of a posted invoice or credit memo (spec D46-D48): the current version in a viewer with
 * "Download", earlier versions to download, "New version" (opens `documents.request-render` with the document type
 * and number); while pending "The PDF is being made."; after a failure the error and "Render again".
 */
export function DocumentPdfSection({
  documentType,
  documentNo,
  documents,
  client,
  companyId,
  onAction,
}: {
  documentType: string;
  documentNo: string;
  documents: DocumentsClient;
  client: ApiClient;
  companyId: string;
  onAction: (action: RecordAction, prefill: Record<string, unknown>) => void;
}) {
  const { t } = useI18n();
  const titleId = useId();
  const [status, setStatus] = useState<DocumentStatus | null | undefined>(undefined);
  const [failed, setFailed] = useState(false);
  const [viewerUrl, setViewerUrl] = useState<string | null>(null);
  const [blob, setBlob] = useState<Blob | null>(null);
  const [busy, setBusy] = useState(false);
  /** "Render again" held for a person's approval (#812): its approval id; no new version is made yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  // Render again sent again while it waits for approval (or after no answer) is the same command (commandIds.ts).
  const renderIds = useBoundIds(oneId);

  const load = useCallback(() => {
    let live = true;
    setFailed(false);
    documents.getDocumentStatus(documentType, documentNo, companyId).then(
      (found) => live && setStatus(found),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [documents, documentType, documentNo, companyId]);

  useEffect(() => load(), [load]);

  // The current version's bytes, for the viewer and "Download".
  const currentAttachment = status?.status === 'rendered' ? status.attachmentId : undefined;
  useEffect(() => {
    if (!currentAttachment) return undefined;
    let live = true;
    let url: string | null = null;
    documents.downloadAttachment(currentAttachment, companyId).then(
      (bytes) => {
        if (!live) return;
        url = URL.createObjectURL(bytes);
        setBlob(bytes);
        setViewerUrl(url);
      },
      () => live && setFailed(true),
    );
    return () => {
      live = false;
      if (url) URL.revokeObjectURL(url);
      setViewerUrl(null);
      setBlob(null);
    };
  }, [documents, currentAttachment, companyId]);

  // No section for a document the server does not know, and none until its status is known (no flicker).
  if (status === null || (status === undefined && !failed)) return null;

  const renderAgain = async () => {
    setBusy(true);
    const key = JSON.stringify([documentType, documentNo]);
    try {
      const result = await client.execute(REQUEST_RENDER, { commandId: renderIds.send(key), documentType, documentNo }, companyId);
      renderIds.settle(key, outcomeOf(result), result.approvalId);
      setWaiting(result.status === 'pending-approval' ? (result.approvalId ?? '') : null);
    } finally {
      setBusy(false);
      load();
    }
  };

  const downloadVersion = async (attachmentId: string, fileName: string) => {
    saveBlob(await documents.downloadAttachment(attachmentId, companyId), fileName);
  };

  let body;
  if (failed) {
    body = (
      <p className="notice notice-danger" role="alert">
        {t('pdf.loadFailed')}
      </p>
    );
  } else if (status === undefined) {
    body = null;
  } else if (status.status === 'pending') {
    body = <p className="muted">{t('pdf.pending')}</p>;
  } else if (status.status === 'failed') {
    body = (
      <>
        <div className="notice notice-danger" role="alert">
          <p>{t('pdf.failed')}</p>
          {status.error && (
            <p>
              <code>{status.error.code}</code>
              {status.error.field && <span className="muted">{` ${t('pdf.field')}: ${status.error.field}`}</span>}
            </p>
          )}
          {status.error?.message && <p>{status.error.message}</p>}
        </div>
        <div className="button-row">
          <button type="button" className="button" disabled={busy} onClick={() => void renderAgain()}>
            {t('pdf.renderAgain')}
          </button>
        </div>
      </>
    );
  } else {
    const fileName = status.fileName ?? `${documentNo}.pdf`;
    const versions = status.versions ?? [];
    const earlier = versions.filter((v) => v.version !== status.version);
    body = (
      <>
        {versions.length > 1 && (
          <p>
            {t('pdf.version', { version: String(status.version ?? versions.length) })}
            {status.reason ? ` · ${status.reason}` : ''}
          </p>
        )}
        <div className="button-row">
          <button type="button" className="button" disabled={!blob} onClick={() => blob && saveBlob(blob, fileName)}>
            {t('pdf.download')}
          </button>
          <button
            type="button"
            className="button"
            onClick={() => onAction({ command: REQUEST_RENDER, prefill: {} }, { documentType, documentNo })}
          >
            {t('pdf.newVersion')}
          </button>
          <button type="button" className="button" onClick={() => onAction({ command: SEND_EMAIL, prefill: {} }, { documentType, documentNo })}>
            {t('pdf.sendByEmail')}
          </button>
        </div>
        {viewerUrl && <iframe className="pdf-viewer" title={fileName} src={viewerUrl} />}
        {earlier.length > 0 && (
          <div className="pdf-versions">
            <h3 className="section-subtitle">{t('pdf.earlier')}</h3>
            <ul>
              {earlier.map((v) => (
                <li key={v.version}>
                  <button type="button" className="button button-link" onClick={() => void downloadVersion(v.attachmentId, v.fileName)}>
                    {t('pdf.downloadVersion', { name: v.fileName })}
                  </button>
                  {v.reason ? <span className="muted">{` ${v.reason}`}</span> : null}
                </li>
              ))}
            </ul>
          </div>
        )}
      </>
    );
  }

  return (
    <section className="record-section" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {t('pdf.title')}
      </h2>
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}
      {body}
    </section>
  );
}

/** A row of `email.list`. */
interface EmailRow {
  id: string;
  to: string;
  status: string;
  detail: string | null;
  updatedAt: string;
}

const EMAIL_STATUSES: readonly string[] = ['requested', 'sent', 'delivered', 'soft-bounce', 'hard-bounce', 'complaint', 'suppressed', 'failed'];

/** Statuses whose detail is shown as an alert: the email did not reach the customer. */
const EMAIL_PROBLEMS = new Set(['hard-bounce', 'complaint', 'suppressed', 'failed']);

/**
 * The "Emails" section of a posted invoice or credit memo (spec slice-4/email.md E44): the document's messages from
 * `email.list` with recipient, status and time; a bounced or failed message shows the server's answer as an alert.
 */
export function DocumentEmailsSection({
  documentType,
  documentNo,
  client,
  companyId,
}: {
  documentType: string;
  documentNo: string;
  client: ApiClient;
  companyId: string;
}) {
  const { t, locale } = useI18n();
  const titleId = useId();
  const [rows, setRows] = useState<EmailRow[] | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    setRows(null);
    setFailed(false);
    client.query(EMAIL_LIST, companyId, { documentType, documentNo }).then(
      (found) => live && setRows(found as unknown as EmailRow[]),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, documentType, documentNo, companyId]);

  const statusText = (status: string) => (EMAIL_STATUSES.includes(status) ? t(`email.status.${status}` as MessageKey) : status);
  const asRow = (r: Record<string, unknown>) => r as unknown as EmailRow;

  let body;
  if (failed) {
    body = (
      <p className="notice notice-danger" role="alert">
        {t('email.loadFailed')}
      </p>
    );
  } else if (rows === null) {
    body = <p className="muted">{t('app.loading')}</p>;
  } else {
    const problems = rows.filter((r) => EMAIL_PROBLEMS.has(r.status) && r.detail);
    body = (
      <>
        {problems.map((r) => (
          <p key={r.id} className="notice notice-danger" role="alert">
            {t('email.problem', { to: r.to, detail: r.detail ?? '' })}
          </p>
        ))}
        <Grid
          caption={t('email.title')}
          boxLabel={`${documentNo} · ${t('email.title')}`}
          columns={[
            { key: 'to', label: t('email.to'), kind: 'text' },
            { key: 'status', label: t('email.status'), kind: 'text', render: (r) => statusText(asRow(r).status) },
            { key: 'updatedAt', label: t('email.when'), kind: 'text', render: (r) => formatDateTime(String(asRow(r).updatedAt), locale) },
          ]}
          rows={rows as unknown as Record<string, unknown>[]}
          rowKey={(r) => String(r.id)}
          emptyText={t('email.empty')}
        />
      </>
    );
  }

  return (
    <section className="record-section" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {t('email.title')}
      </h2>
      {body}
    </section>
  );
}

/** "12.3 kB", "800 B": decimal units, one decimal from kB on. */
function formatSize(bytes: number, locale: 'et' | 'en'): string {
  if (!Number.isFinite(bytes) || bytes < 1000) return `${bytes} B`;
  const units = ['kB', 'MB', 'GB'];
  let value = bytes / 1000;
  let unit = 0;
  while (value >= 1000 && unit < units.length - 1) {
    value /= 1000;
    unit++;
  }
  const text = value.toFixed(1);
  return `${locale === 'et' ? text.replace('.', ',') : text} ${units[unit]}`;
}

const SOURCE_KEYS: Record<string, MessageKey> = {
  upload: 'attachments.source.upload',
  email: 'attachments.source.email',
  import: 'attachments.source.import',
  rendered: 'attachments.source.rendered',
};

/**
 * The Attachments tab (spec D49): the record's attachments from the `attachments` query filtered by the record's
 * stream; the file name downloads the content under that name. A person who may run `attachment.add`, with a client
 * that can upload, adds files with "Add files" or by dropping them (spec file-upload FU20-FU27): one after another, each
 * linked to the record as soon as it is stored. With `attachment.remove` permitted, an attachment that is not a
 * rendered document can be removed (FU28).
 */
export function AttachmentsPanel({
  stream,
  client,
  documents,
  companyId,
  canAdd = false,
  canRemove = false,
}: {
  stream: string;
  client: ApiClient;
  documents: DocumentsClient;
  companyId: string;
  /** The person may run `attachment.add`. */
  canAdd?: boolean;
  /** The person may run `attachment.remove`. */
  canRemove?: boolean;
}) {
  const { t, locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  const [rows, setRows] = useState<AttachmentRow[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [reloads, setReloads] = useState(0);
  const reload = useCallback(() => setReloads((n) => n + 1), []);
  useEffect(() => {
    setRows(null);
    setFailed(false);
  }, [client, stream, companyId]);
  useEffect(() => {
    let live = true;
    // A reload after an upload or a removal keeps the rows shown until the new ones arrive.
    client.query(ATTACHMENT_LIST, companyId, { record: stream }).then(
      (found) => live && setRows(found as unknown as AttachmentRow[]),
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, stream, companyId, reloads]);

  const link = useCallback(
    async (item: StoredUpload): Promise<LinkOutcome> => {
      const result = await client.execute(
        ATTACHMENT_ADD,
        {
          commandId: item.commandId,
          record: stream,
          // The server's values, never the browser's (FU21).
          sha256: item.content.sha256,
          length: item.content.length,
          fileName: item.content.fileName,
          mediaType: item.content.mediaType,
          source: 'upload',
        },
        companyId,
      );
      if (result.status === 'committed') return { ok: true };
      // Held for approval (#812): the file is not linked until a person approves it; the list says where it waits.
      if (result.status === 'pending-approval') return { ok: false, held: true, approvalId: result.approvalId };
      return { ok: false, error: result.errors[0] ?? { code: 'client.request-failed', message: t('form.requestFailed') } };
    },
    [client, stream, companyId, t],
  );
  const uploading = canAdd && canUpload(documents);
  const uploads = useFileUploads({ documents, companyId, link, onLinked: reload });

  const [removing, setRemoving] = useState<AttachmentRow | null>(null);
  const [removeError, setRemoveError] = useState<string | null>(null);
  /** A removal a policy rule held for a person's approval (#812): its approval id; the file is still attached. */
  const [removeWaiting, setRemoveWaiting] = useState<string | null>(null);
  // The same removal sent again while it waits for approval (or after no answer) is the same command (commandIds.ts).
  const removeIds = useBoundIds(oneId);

  if (failed) {
    return (
      <p className="notice notice-danger" role="alert">
        {t('attachments.loadFailed')}
      </p>
    );
  }

  const download = async (row: AttachmentRow) => saveBlob(await documents.downloadAttachment(row.id, companyId), row.fileName);
  const asRow = (r: Record<string, unknown>) => r as unknown as AttachmentRow;

  const remove = async (row: AttachmentRow, reason: string) => {
    setRemoveError(null);
    setRemoveWaiting(null);
    const key = JSON.stringify([stream, row.id, reason.trim()]);
    try {
      const result = await client.execute(
        ATTACHMENT_REMOVE,
        { commandId: removeIds.send(key), record: stream, attachmentId: row.id, ...(reason.trim() !== '' ? { reason: reason.trim() } : {}) },
        companyId,
      );
      removeIds.settle(key, outcomeOf(result), result.approvalId);
      if (result.status === 'pending-approval') setRemoveWaiting(result.approvalId ?? '');
      else if (result.status !== 'committed' && result.errors[0]) {
        setRemoveError(t('upload.refused', { name: row.fileName, message: localizeError(result.errors[0], catalog, locale).message }));
      }
    } catch {
      setRemoveError(t('upload.removeFailed', { name: row.fileName }));
    }
    reload();
  };

  return (
    <div className="attachments">
      {uploading && (
        <>
          <FileDropZone onFiles={uploads.add} />
          <UploadList items={uploads.items} onRetry={uploads.retry} />
        </>
      )}
      {removeError && (
        <p className="notice notice-danger" role="alert">
          {removeError}
        </p>
      )}
      {removeWaiting !== null && <ApprovalNotice approvalId={removeWaiting || undefined} />}
      {rows === null ? (
        <p className="muted">{t('app.loading')}</p>
      ) : (
        <Grid
          caption={t('record.attachments')}
          columns={[
            {
              key: 'fileName',
              label: t('attachments.fileName'),
              kind: 'text',
              render: (r) => (
                <span className="attachment-name">
                  <button type="button" className="button-link" onClick={() => void download(asRow(r))}>
                    {asRow(r).fileName}
                  </button>
                  {canRemove && asRow(r).source !== 'rendered' && (
                    <button
                      type="button"
                      className="button-link attachment-remove"
                      aria-label={t('upload.remove', { name: asRow(r).fileName })}
                      onClick={() => setRemoving(asRow(r))}
                    >
                      {t('upload.confirmRemove')}
                    </button>
                  )}
                </span>
              ),
            },
            { key: 'mediaType', label: t('attachments.type'), kind: 'text' },
            { key: 'size', label: t('attachments.size'), kind: 'text', render: (r) => formatSize(Number(asRow(r).length), locale) },
            {
              key: 'source',
              label: t('attachments.source'),
              kind: 'text',
              render: (r) => {
                const key = SOURCE_KEYS[asRow(r).source];
                return key ? t(key) : asRow(r).source;
              },
            },
            { key: 'addedBy', label: t('attachments.addedBy'), kind: 'text' },
            { key: 'addedAt', label: t('attachments.addedAt'), kind: 'text', render: (r) => formatDateTime(String(asRow(r).addedAt), locale) },
          ]}
          rows={rows as unknown as Record<string, unknown>[]}
          rowKey={(r) => String(r.id)}
          emptyText={t('attachments.empty')}
        />
      )}
      <RemoveAttachmentDialog
        row={removing}
        onCancel={() => setRemoving(null)}
        onRemove={(row, reason) => {
          setRemoving(null);
          void remove(row, reason);
        }}
      />
    </div>
  );
}

/** "Remove attachment" (FU28): says the file itself is kept, asks an optional reason; Cancel removes nothing. */
function RemoveAttachmentDialog({ row, onCancel, onRemove }: { row: AttachmentRow | null; onCancel: () => void; onRemove: (row: AttachmentRow, reason: string) => void }) {
  const { t } = useI18n();
  const [reason, setReason] = useState('');
  const reasonId = useId();
  const open = row !== null;
  const returnFocus = useReturnFocus(open);
  useEffect(() => {
    if (open) setReason('');
  }, [open]);
  return (
    <Dialog.Root open={open} onOpenChange={(next) => !next && onCancel()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="dialog dialog-sm" onCloseAutoFocus={returnFocus}>
          <Dialog.Title className="dialog-title">{t('upload.removeTitle')}</Dialog.Title>
          <Dialog.Description className="dialog-text">{t('upload.removeText', { name: row?.fileName ?? '' })}</Dialog.Description>
          <form
            onSubmit={(event) => {
              event.preventDefault();
              if (row) onRemove(row, reason);
            }}
          >
            <div className="field">
              <label htmlFor={reasonId} className="field-label">{t('upload.reason')}</label>
              <input {...NO_AUTOFILL} id={reasonId} type="text" className="input" value={reason} onChange={(event) => setReason(event.target.value)} />
            </div>
            <div className="dialog-actions">
              <button type="submit" className="button button-primary">
                {t('upload.confirmRemove')}
              </button>
              <button type="button" className="button" onClick={onCancel}>
                {t('upload.cancel')}
              </button>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
