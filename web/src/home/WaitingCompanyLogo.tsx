import { useEffect, useLayoutEffect, useState, type ReactNode } from 'react';
import type { QueueItem } from '../api/client';
import { isWaitingCompanyLogoClient, type CompanyLogoRead, type WaitingCompanyLogoClient } from '../api/companyLogo';
import { useI18n } from '../i18n';

// Spec docs/specs/invoice-logo-and-address.md CL45, CL46 (#920): the queue shows the picture of a company logo that waits for
// approval under the item's title, so that the person who approves it has seen what they approve. So does the approval card
// (docs/specs/approval-review-card.md RV95, #116).

/** The command whose waiting approval shows its picture. */
export const SET_COMPANY_LOGO = 'documents.set-company-logo';

/** The route operation that lets a person upload a logo, and so approve one and see it (spec CL40, erratum E2). */
const UPLOAD_LOGO = 'documents.upload-logo';

/** The server's refusal of a picture whose stored bytes are missing or damaged (CL43). */
const CONTENT_DAMAGED = 'company-logo.content-damaged';

/**
 * The client that reads waiting logos when the person may see them (who may upload logos), else null. A session without
 * `operationPermitted` (a test's) permits it, as for the other route operations.
 */
export function waitingLogoClient(client: unknown, operationPermitted: ((name: string) => boolean) | undefined): WaitingCompanyLogoClient | null {
  return isWaitingCompanyLogoClient(client) && (!operationPermitted || operationPermitted(UPLOAD_LOGO)) ? client : null;
}

/**
 * True for a queue item that is a waiting approval of a logo change. The item names the plan's first command, so a plan that
 * sets the logo later, or an approval that approves another one, shows no picture.
 */
export function waitsWithLogo(item: QueueItem): boolean {
  return item.status === 'waiting' && item.command === SET_COMPANY_LOGO;
}

type Shown = { status: 'loading' } | { status: 'none' } | { status: 'picture'; picture: Blob } | { status: 'damaged' } | { status: 'failed' };

/**
 * The picture that a waiting approval would make the company's logo, in its own proportions and at most 180 × 80 CSS pixels;
 * a line when it cannot be shown; nothing when the approval was answered meanwhile (CL46). `loading` stands there until it is read.
 */
export function WaitingCompanyLogo({ client, approvalId, companyId, loading = null }: { client: WaitingCompanyLogoClient; approvalId: string; companyId: string; loading?: ReactNode }) {
  const { t } = useI18n();
  const [shown, setShown] = useState<Shown>({ status: 'loading' });

  useEffect(() => {
    let live = true;
    client.getWaitingCompanyLogo(approvalId, companyId).then(
      (read) => live && setShown(shownOf(read)),
      () => live && setShown({ status: 'failed' }),
    );
    return () => {
      live = false;
    };
  }, [client, approvalId, companyId]);

  switch (shown.status) {
    case 'picture':
      return <Picture picture={shown.picture} alt={t('home.waitingLogo.alt')} onError={() => setShown({ status: 'failed' })} />;
    case 'damaged':
      return <p className="queue-logo-note">{t('companyLogo.damaged')}</p>;
    case 'failed':
      return <p className="queue-logo-note">{t('home.waitingLogo.failed')}</p>;
    case 'loading':
      return loading;
    case 'none':
      return null;
  }
}

/** Any other refusal (rights taken away since the page loaded, say) is a picture that could not be loaded. */
function shownOf(read: CompanyLogoRead): Shown {
  if (read.ok) return read.logo ? { status: 'picture', picture: read.logo } : { status: 'none' };
  return read.error.code === CONTENT_DAMAGED ? { status: 'damaged' } : { status: 'failed' };
}

/**
 * The picture from memory, given back when the row goes. As an `img`, whatever the file is, nothing in it can run. A file the
 * browser cannot show is a picture that could not be loaded (`onError`), not an empty frame.
 */
function Picture({ picture, alt, onError }: { picture: Blob; alt: string; onError: () => void }) {
  const [url, setUrl] = useState<string | null>(null);
  // Before the browser paints, so the row never stands without the picture it has.
  useLayoutEffect(() => {
    const made = URL.createObjectURL(picture);
    setUrl(made);
    return () => URL.revokeObjectURL(made);
  }, [picture]);
  return url === null ? null : <img className="queue-logo" src={url} alt={alt} onError={onError} />;
}
