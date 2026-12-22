import { useCallback, useEffect, useLayoutEffect, useRef, useState, type ReactElement } from 'react';
import { isCompanyLogoClient, type CompanyLogoClient, type CompanyLogoRead } from '../api/companyLogo';
import type { TypedError } from '../contracts/types';
import { useI18n, type MessageKey } from '../i18n';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { newId } from '../views/formValues';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ErrorDisplay } from '../widgets/ErrorDisplay';

/*
 * Setup → Company logo (spec docs/specs/invoice-logo-and-address.md CL34-CL38, #503): the logo printed on sales documents, with
 * Upload or Replace and Remove. A chosen file is shown first and can be saved only once the browser has drawn it: the server
 * does not decode a JPEG, and the browser that makes the PDF would leave a broken one out without a word. After a save the
 * page shows what the server has, never the chosen file.
 */

const CLEAR_LOGO = 'documents.clear-company-logo';
const UPLOAD_LOGO = 'documents.upload-logo';
const CONTENT_DAMAGED = 'company-logo.content-damaged';

/** What the server has: `damaged` is a logo whose picture cannot be read, which is not "no logo" (CL35a). */
type Current = { status: 'loading' | 'failed' | 'none' | 'damaged' } | { status: 'logo'; picture: Blob } | { status: 'refused'; error: TypedError };

/** A chosen file, not saved yet; `drawn` once the browser has shown it or could not. */
type Chosen = { file: File; drawn: 'waiting' | 'shown' | 'failed' };

type Notice = { tone: 'success' | 'danger'; text: MessageKey } | { approvalId: string };

export function CompanyLogoPage(): ReactElement {
  const { t } = useI18n();
  const { client, company } = useSession();
  useDocumentTitle(t('companyLogo.title'));
  return (
    <div className="page">
      <h1 className="page-title">{t('companyLogo.title')}</h1>
      <p>{t('companyLogo.help')}</p>
      <p className="muted">{t('companyLogo.hidden')}</p>
      {isCompanyLogoClient(client) ? <CompanyLogoView key={company.id} client={client} /> : <Failed text="companyLogo.failed" />}
    </div>
  );
}

function CompanyLogoView({ client }: { client: CompanyLogoClient }) {
  const { t } = useI18n();
  const { company, client: api, permitted, operationPermitted } = useSession();
  const [current, setCurrent] = useState<Current>({ status: 'loading' });
  const [chosen, setChosen] = useState<Chosen | null>(null);
  const [errors, setErrors] = useState<TypedError[]>([]);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [busy, setBusy] = useState(false);
  const input = useRef<HTMLInputElement>(null);
  // Set before the state is: a second click in the same moment sends nothing.
  const sending = useRef(false);
  const open = useRef(true);

  const read = useCallback(async (): Promise<Current> => {
    const answer = await client.getCompanyLogo(company.id).then(currentOf, (): Current => ({ status: 'failed' }));
    if (open.current) setCurrent(answer);
    return answer;
  }, [client, company.id]);

  useEffect(() => {
    open.current = true;
    void read();
    return () => {
      open.current = false;
    };
  }, [read]);

  /** Runs one change at a time; without an answer it is not known whether the change was made. */
  async function change(run: () => Promise<void>) {
    if (sending.current) return;
    sending.current = true;
    setBusy(true);
    setErrors([]);
    setNotice(null);
    try {
      await run();
    } catch {
      setNotice({ tone: 'danger', text: 'companyLogo.noAnswer' });
    } finally {
      sending.current = false;
      setBusy(false);
    }
  }

  const choose = (file: File | undefined) => {
    if (!file) return;
    setErrors([]);
    setNotice(null);
    setChosen({ file, drawn: 'waiting' });
  };

  const drawn = (file: File, outcome: 'shown' | 'failed') => setChosen((now) => (now?.file === file ? { file, drawn: outcome } : now));

  const save = (file: File) =>
    change(async () => {
      const answer = await client.uploadCompanyLogo(file, company.id);
      if (!answer.ok) {
        setErrors([answer.error]);
        return;
      }
      if (answer.uploaded.approvalId === null) await read();
      setChosen(null);
      setNotice(
        answer.uploaded.approvalId !== null
          ? { approvalId: answer.uploaded.approvalId }
          : { tone: 'success', text: answer.uploaded.changed ? 'companyLogo.saved' : 'companyLogo.same' },
      );
    });

  const remove = () =>
    change(async () => {
      const result = await api.execute(CLEAR_LOGO, { commandId: newId() }, company.id);
      if (result.status === 'refused') {
        setErrors(result.errors);
        return;
      }
      setChosen(null);
      if (result.status === 'pending-approval') {
        setNotice({ approvalId: result.approvalId ?? '' });
        return;
      }
      // Removed, whatever the page reads next: a logo that is there then was uploaded by somebody else since.
      const after = await read();
      setNotice({ tone: 'success', text: after.status === 'logo' || after.status === 'damaged' ? 'companyLogo.removedOther' : 'companyLogo.removed' });
    });

  if (current.status === 'loading') return <p className="muted">{t('app.loading')}</p>;
  if (current.status === 'failed') {
    return (
      <>
        <Outcome notice={notice} />
        <Failed text="companyLogo.failed" />
      </>
    );
  }
  if (current.status === 'refused') return <ErrorDisplay errors={[current.error]} />;

  const isSet = current.status !== 'none';
  const mayUpload = operationPermitted?.(UPLOAD_LOGO) ?? true;
  return (
    <div className="card company-logo">
      {current.status === 'logo' && <Picture picture={current.picture} alt={t('companyLogo.current')} />}
      {current.status === 'damaged' && <p className="notice notice-warning">{t('companyLogo.damaged')}</p>}
      {current.status === 'none' && <p className="muted">{t('companyLogo.none')}</p>}

      {chosen && (
        <section className="company-logo-chosen" aria-label={t('companyLogo.chosen')}>
          <Picture
            key={`${chosen.file.name}:${chosen.file.lastModified}:${chosen.file.size}`}
            picture={chosen.file}
            alt={t('companyLogo.chosen')}
            onLoad={() => drawn(chosen.file, 'shown')}
            onError={() => drawn(chosen.file, 'failed')}
          />
          {chosen.drawn === 'failed' && <Failed text="companyLogo.cannotShow" />}
        </section>
      )}

      {errors.length > 0 && <ErrorDisplay errors={errors} />}
      <Outcome notice={notice} />

      <div className="form-actions">
        {chosen?.drawn === 'shown' && (
          <button type="button" className="button button-primary" disabled={busy} onClick={() => void save(chosen.file)}>
            {t('companyLogo.save')}
          </button>
        )}
        {chosen && (
          <button type="button" className="button" disabled={busy} onClick={() => setChosen(null)}>
            {t('companyLogo.cancel')}
          </button>
        )}
        {mayUpload && (
          <>
            <button type="button" className="button" disabled={busy} onClick={() => input.current?.click()}>
              {t(isSet ? 'companyLogo.replace' : 'companyLogo.upload')}
            </button>
            <input
              ref={input}
              type="file"
              hidden
              accept="image/png,image/jpeg"
              aria-label={t(isSet ? 'companyLogo.replace' : 'companyLogo.upload')}
              disabled={busy}
              onChange={(e) => {
                choose(e.target.files?.[0]);
                e.target.value = ''; // so that the same file can be chosen again
              }}
            />
          </>
        )}
        {isSet && (permitted?.(CLEAR_LOGO) ?? true) && (
          <button type="button" className="button" disabled={busy} onClick={() => void remove()}>
            {t('companyLogo.remove')}
          </button>
        )}
      </div>
    </div>
  );
}

function currentOf(read: CompanyLogoRead): Current {
  if (read.ok) return read.logo ? { status: 'logo', picture: read.logo } : { status: 'none' };
  return read.error.code === CONTENT_DAMAGED ? { status: 'damaged' } : { status: 'refused', error: read.error };
}

/** A picture from memory. As an `img`, whatever the file is, nothing in it can run. */
function Picture({ picture, alt, onLoad, onError }: { picture: Blob; alt: string; onLoad?: () => void; onError?: () => void }) {
  const [url, setUrl] = useState<string | null>(null);
  // Before the browser paints, so the page never stands without the picture it has.
  useLayoutEffect(() => {
    const made = URL.createObjectURL(picture);
    setUrl(made);
    return () => URL.revokeObjectURL(made);
  }, [picture]);
  return url === null ? null : <img className="company-logo-picture" src={url} alt={alt} onLoad={onLoad} onError={onError} />;
}

/** What became of the last change; one that waits for an approval links to the queue. */
function Outcome({ notice }: { notice: Notice | null }) {
  const { t } = useI18n();
  if (notice === null) return null;
  if ('approvalId' in notice) return <ApprovalNotice approvalId={notice.approvalId || undefined} message={t('companyLogo.waiting')} />;
  if (notice.tone === 'danger') return <Failed text={notice.text} />;
  return (
    <p className="notice notice-success" role="status">
      {t(notice.text)}
    </p>
  );
}

function Failed({ text }: { text: MessageKey }) {
  const { t } = useI18n();
  return (
    <p className="notice notice-danger" role="alert">
      {t(text)}
    </p>
  );
}
