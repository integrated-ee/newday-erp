import { useCallback, useContext, useEffect, useId, useReducer, useRef, useState, type DragEvent } from 'react';
import type { DocumentsClient, UploadedContent } from '../api/documents';
import type { TypedError } from '../contracts/types';
import { useI18n } from '../i18n';
import { localizeError, ServerTextContext } from '../i18n/serverText';
import { newId } from '../views/formValues';
import { ApprovalNotice } from '../widgets/ApprovalNotice';

/** The command that links stored content to a record (spec documents D28, file-upload FU21). */
export const ATTACHMENT_ADD = 'attachment.add';

/** The route operation that stores an upload's bytes (`POST /attachments/content`, spec file-upload decision 12). */
export const ATTACHMENT_UPLOAD = 'attachment.upload';

/** The command that unlinks an attachment from its record (spec documents D31, file-upload FU28). */
export const ATTACHMENT_REMOVE = 'attachment.remove';

/** The largest file the upload route takes (50 MiB, the server's `AttachmentUploads.MaxBytes`). */
export const MAX_UPLOAD_BYTES = 52_428_800;

/** The server's refusal of a file over the limit: the browser refuses with the same code before sending (FU24). */
export const TOO_LARGE = 'attachment.too-large';

/**
 * What the file chooser offers: the types the server keeps (PDF, PNG, JPEG, TIFF, XML, CSV). Only a hint for the chooser;
 * the server decides the type from the bytes.
 */
const ACCEPT = [
  '.pdf',
  '.png',
  '.jpg',
  '.jpeg',
  '.tif',
  '.tiff',
  '.xml',
  '.csv',
  '.txt',
  'application/pdf',
  'image/png',
  'image/jpeg',
  'image/tiff',
  'application/xml',
  'text/xml',
  'text/csv',
  'text/plain',
].join(',');

/** Where one chosen file stands. */
export type UploadPhase = 'waiting' | 'uploading' | 'linking' | 'stored' | 'attached' | 'already-listed' | 'held' | 'refused' | 'upload-failed' | 'link-failed';

/** One chosen file. */
export interface UploadItem {
  key: string;
  file: File;
  phase: UploadPhase;
  /** What the next run does: upload the bytes, or link stored content. */
  step: 'upload' | 'link';
  sent: number;
  total: number;
  /** The server's answer: its hash, length, type and cleaned name. */
  content?: UploadedContent;
  /** The `attachment.add` command id: one per file, kept for a retry, so a retry never links twice (FU27). */
  commandId: string;
  /** The refusal, for `refused`. */
  error?: TypedError;
  /** The name a refusal is told under: the chosen name before storing, the stored name after. */
  shownName?: string;
  /** For `held`: the approval the link waits for (#812), when the answer named one. */
  approvalId?: string | undefined;
}

/** An `attachment.add` outcome: linked, refused, or held for a person's approval (#812). A transport failure throws. */
export type LinkOutcome = { ok: true } | { ok: false; error: TypedError } | { ok: false; held: true; approvalId: string | undefined };

/** A stored file with its content. */
export type StoredUpload = UploadItem & { content: UploadedContent };

interface UploadOptions {
  /** The client that uploads; without `uploadAttachmentContent` every upload fails (the screens offer none then). */
  documents: DocumentsClient | undefined;
  companyId: string;
  /** Links a stored file at once (the Attachments tab); without it files stay `stored` (the form links after posting). */
  link?: (item: StoredUpload) => Promise<LinkOutcome>;
  /** Called after each file was linked. */
  onLinked?: () => void;
  /**
   * Files whose stored content (sha256) another file of the list already has are not listed twice (spec file-upload
   * FU42, the form): the later one ends `already-listed`, told by the earlier one's name.
   */
  dedupe?: boolean;
}

/**
 * Uploads chosen files one after another, in the order chosen (spec file-upload open question 8): a file over the limit
 * is refused at once without a request; each file is uploaded with its progress and, given `link`, linked before the
 * next starts. Failures wait for "Try again"; the other files go on.
 */
export function useFileUploads({ documents, companyId, link, onLinked, dedupe = false }: UploadOptions) {
  const { t } = useI18n();
  const items = useRef<UploadItem[]>([]);
  const [, render] = useReducer((n: number) => n + 1, 0);
  const running = useRef(false);
  const live = useRef(true);
  useEffect(() => {
    live.current = true;
    return () => {
      live.current = false;
    };
  }, []);

  // The latest callbacks, so a run that started earlier uses what the screen holds now.
  const current = useRef({ documents, companyId, link, onLinked, dedupe });
  current.current = { documents, companyId, link, onLinked, dedupe };

  const update = useCallback((key: string, patch: Partial<UploadItem>) => {
    items.current = items.current.map((item) => (item.key === key ? { ...item, ...patch } : item));
    if (live.current) render();
  }, []);

  const run = useCallback(
    async (item: UploadItem) => {
      const { documents: docs, companyId: company, link: linkNow, onLinked: linked, dedupe: once } = current.current;
      let content = item.content;
      if (item.step === 'upload' || !content) {
        update(item.key, { phase: 'uploading', sent: 0, total: item.file.size });
        try {
          if (!docs?.uploadAttachmentContent) throw new Error('This client cannot upload.');
          const outcome = await docs.uploadAttachmentContent(item.file, company, (sent, total) => update(item.key, { sent, total }));
          if (!outcome.ok) {
            update(item.key, { phase: 'refused', error: outcome.error, shownName: item.file.name });
            return;
          }
          content = outcome.content;
        } catch {
          update(item.key, { phase: 'upload-failed', step: 'upload' });
          return;
        }
      }
      const earlier = once
        ? items.current.find((other) => other.key !== item.key && other.content?.sha256 === content.sha256 && (other.phase === 'stored' || other.phase === 'linking' || other.phase === 'attached'))
        : undefined;
      if (earlier) {
        update(item.key, { phase: 'already-listed', content, shownName: earlier.content?.fileName ?? earlier.file.name });
        return;
      }
      if (!linkNow) {
        update(item.key, { phase: 'stored', content, step: 'link' });
        return;
      }
      update(item.key, { phase: 'linking', content, step: 'link', sent: 1, total: 1 });
      try {
        const outcome = await linkNow({ ...item, content });
        if (outcome.ok) {
          update(item.key, { phase: 'attached' });
          linked?.();
        } else if ('held' in outcome) {
          update(item.key, { phase: 'held', approvalId: outcome.approvalId, shownName: content.fileName });
        } else {
          update(item.key, { phase: 'refused', error: outcome.error, shownName: content.fileName });
        }
      } catch {
        update(item.key, { phase: 'link-failed' });
      }
    },
    [update],
  );

  const pump = useCallback(async () => {
    if (running.current) return;
    running.current = true;
    try {
      for (;;) {
        const next = items.current.find((item) => item.phase === 'waiting');
        if (!next) break;
        await run(next);
      }
    } finally {
      running.current = false;
    }
  }, [run]);

  const add = useCallback(
    (files: readonly File[]) => {
      const added = files.map<UploadItem>((file) => {
        const base = { key: newId(), file, step: 'upload' as const, sent: 0, total: file.size, commandId: newId() };
        // Refused in the browser before anything is sent, with the route's own code (FU24).
        return file.size > MAX_UPLOAD_BYTES
          ? { ...base, phase: 'refused', error: { code: TOO_LARGE, field: 'file', message: t('upload.tooLarge') }, shownName: file.name }
          : { ...base, phase: 'waiting' };
      });
      items.current = [...items.current, ...added];
      render();
      void pump();
    },
    [pump, t],
  );

  const retry = useCallback(
    (key: string) => {
      const item = items.current.find((i) => i.key === key);
      if (!item || (item.phase !== 'upload-failed' && item.phase !== 'link-failed')) return;
      update(key, { phase: 'waiting' });
      void pump();
    },
    [pump, update],
  );

  const remove = useCallback((key: string) => {
    const removed = items.current.find((item) => item.key === key);
    let rest = items.current.filter((item) => item.key !== key);
    // FU42: a copy that was told "already in the list" takes the removed file's place, so the file stays listed once.
    const sha = removed?.phase === 'stored' ? removed.content?.sha256 : undefined;
    const copy = sha ? rest.find((item) => item.phase === 'already-listed' && item.content?.sha256 === sha) : undefined;
    if (copy) {
      rest = rest.map((item) => (item.key === copy.key ? { ...item, phase: 'stored' as const, step: 'link' as const, shownName: undefined } : item));
    }
    items.current = rest;
    render();
  }, []);

  const clear = useCallback(() => {
    items.current = [];
    render();
  }, []);

  const list = items.current;
  return {
    items: list,
    /** True while a file waits, uploads or is being linked. */
    busy: list.some((item) => item.phase === 'waiting' || item.phase === 'uploading' || item.phase === 'linking'),
    /** True while a file that failed or was refused is still listed (spec file-upload FU43). */
    blocked: list.some((item) => item.phase === 'refused' || item.phase === 'upload-failed' || item.phase === 'link-failed'),
    /** The files stored and not yet linked, in the order chosen. */
    stored: list.filter((item): item is StoredUpload => item.phase === 'stored' && item.content !== undefined),
    add,
    retry,
    remove,
    clear,
  };
}

/** True when the client can upload (the screens offer no upload otherwise). */
export function canUpload(documents: DocumentsClient | undefined): documents is DocumentsClient & Required<Pick<DocumentsClient, 'uploadAttachmentContent'>> {
  return typeof documents?.uploadAttachmentContent === 'function';
}

const hasFiles = (event: DragEvent) => Array.from(event.dataTransfer?.types ?? []).includes('Files');

/**
 * "Add files" and the drop zone (FU20, FU23, FU29): the button opens the file chooser (several files), dropping files on
 * the zone chooses them too; the drop zone is never the only way.
 */
export function FileDropZone({ onFiles }: { onFiles: (files: File[]) => void }) {
  const { t } = useI18n();
  const [dragging, setDragging] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  const hintId = useId();
  // While the zone is on the page, a file dropped beside it is not opened by the browser in place of the app.
  useEffect(() => {
    const keep = (event: globalThis.DragEvent) => {
      if (Array.from(event.dataTransfer?.types ?? []).includes('Files')) event.preventDefault();
    };
    window.addEventListener('dragover', keep);
    window.addEventListener('drop', keep);
    return () => {
      window.removeEventListener('dragover', keep);
      window.removeEventListener('drop', keep);
    };
  }, []);
  return (
    <div
      className={dragging ? 'file-drop file-drop-active' : 'file-drop'}
      onDragEnter={(event) => {
        if (!hasFiles(event)) return;
        event.preventDefault();
        setDragging(true);
      }}
      onDragOver={(event) => {
        if (!hasFiles(event)) return;
        event.preventDefault();
        if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy';
        setDragging(true);
      }}
      onDragLeave={(event) => {
        if (event.relatedTarget instanceof Node && event.currentTarget.contains(event.relatedTarget)) return;
        setDragging(false);
      }}
      onDrop={(event) => {
        event.preventDefault();
        setDragging(false);
        const files = Array.from(event.dataTransfer?.files ?? []);
        if (files.length > 0) onFiles(files);
      }}
    >
      <p className="file-drop-text">{t('upload.dropZone')}</p>
      <button type="button" className="button" aria-describedby={hintId} onClick={() => input.current?.click()}>
        {t('upload.addFiles')}
      </button>
      <input
        ref={input}
        type="file"
        multiple
        hidden
        tabIndex={-1}
        accept={ACCEPT}
        onChange={(event) => {
          const files = Array.from(event.currentTarget.files ?? []);
          event.currentTarget.value = '';
          if (files.length > 0) onFiles(files);
        }}
      />
      <p id={hintId} className="file-drop-hint muted">
        {t('upload.accepted')}
      </p>
    </div>
  );
}

/** A progress bar named "Uploading {name}" at the share sent (FU22). */
function UploadProgress({ item }: { item: UploadItem }) {
  const { t } = useI18n();
  const percent = item.total > 0 ? Math.min(100, Math.round((item.sent / item.total) * 100)) : 0;
  return (
    <div className="upload-progress">
      <span className="upload-progress-name">{item.file.name}</span>
      <div
        className="upload-progress-bar"
        role="progressbar"
        aria-label={t('upload.progress', { name: item.file.name })}
        aria-valuemin={0}
        aria-valuemax={100}
        aria-valuenow={percent}
      >
        <span className="upload-progress-fill" style={{ width: `${percent}%` }} />
      </div>
    </div>
  );
}

/**
 * The files of an upload as they go (FU21-FU27): progress bars, a status line per attached file (announced), an alert per
 * refused or failed file with "Try again" for a failure and, given `onRemove`, "Remove {name}" (FU43). `stored` files
 * are shown by the caller.
 */
export function UploadList({ items, onRetry, onRemove }: { items: readonly UploadItem[]; onRetry: (key: string) => void; onRemove?: (key: string) => void }) {
  const { t, locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  const moving = items.filter((item) => item.phase === 'uploading' || item.phase === 'linking');
  const announced = items.filter((item) => item.phase === 'attached' || item.phase === 'already-listed');
  const remove = (item: UploadItem) =>
    onRemove ? (
      <>
        {' '}
        <button type="button" className="button" aria-label={t('upload.remove', { name: item.file.name })} onClick={() => onRemove(item.key)}>
          {t('upload.confirmRemove')}
        </button>
      </>
    ) : null;
  const problems = items.filter((item) => item.phase === 'refused' || item.phase === 'upload-failed' || item.phase === 'link-failed');
  return (
    <div className="upload-list">
      {moving.map((item) => (
        <UploadProgress key={item.key} item={item} />
      ))}
      {items
        .filter((item) => item.phase === 'held')
        .map((item) => (
          <ApprovalNotice key={item.key} approvalId={item.approvalId} message={t('upload.waiting', { name: item.shownName ?? item.file.name })} />
        ))}
      {problems.map((item) =>
        item.phase === 'refused' && item.error ? (
          <div key={item.key} className="notice notice-danger" role="alert">
            <span>{t('upload.refused', { name: item.shownName ?? item.file.name, message: localizeError(item.error, catalog, locale).message })}</span>
            {remove(item)}
          </div>
        ) : (
          <div key={item.key} className="notice notice-danger" role="alert">
            <span>{t('upload.failed', { name: item.file.name })}</span>{' '}
            <button type="button" className="button" onClick={() => onRetry(item.key)}>
              {t('upload.tryAgain')}
            </button>
            {remove(item)}
          </div>
        ),
      )}
      <div role="status" aria-live="polite" className="upload-status">
        {announced.map((item) => (
          <p key={item.key}>
            {item.phase === 'attached'
              ? t('upload.attached', { name: item.content?.fileName ?? item.file.name })
              : t('upload.alreadyListed', { name: item.shownName ?? item.file.name })}
          </p>
        ))}
      </div>
    </div>
  );
}
