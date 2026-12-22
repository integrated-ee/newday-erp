import { useEffect, useRef } from 'react';
import { Link, useInRouterContext } from 'react-router';
import type { CommandResult, RecordMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { landingAfterCommit } from '../shell/landing';
import { QUEUE_HREF } from '../widgets/ApprovalNotice';

/**
 * What a form says when earlier sends of it, whose answer was lost, turned out committed as other content was to go out
 * (review 3 of #871; `lookUpUnanswered` in commandIds.ts). Nothing else was sent, and the form keeps what is on it. The
 * notice says what was done, by its numbers (*What you sent before was posted as SI-1. Your changes since then were
 * not.*; *saved as Q-3* when nothing was posted, *saved* without a number), that no draft was saved when *Save draft* was
 * pressed (`noDraft`), that the files on the form were not attached (`files`), that the form now holds the changed record
 * as it is, so that sending again saves the changes (`versionUpdated`, only when nobody else changed the record since),
 * and that another lost send may have been saved, or may still wait for approval (`mayWait`, with the queue link). Each
 * document found has its *Open* link. The notice is scrolled to and focused each time `shown` changes. Outside a router
 * (a component test) the queue link is a plain anchor.
 */
export function FoundNotice({
  results,
  mayWait,
  versionUpdated,
  noDraft = false,
  files = [],
  shown,
  records,
  companyId,
  onOpenRecord,
}: {
  results: readonly CommandResult[];
  mayWait: boolean;
  versionUpdated: boolean;
  noDraft?: boolean;
  files?: readonly string[];
  shown: number;
  records: readonly RecordMeta[];
  companyId: string;
  onOpenRecord: ((entity: string, id: string) => void) | undefined;
}) {
  const { t } = useI18n();
  const routed = useInRouterContext();
  const notice = useRef<HTMLParagraphElement>(null);
  useEffect(() => {
    notice.current?.scrollIntoView?.({ block: 'nearest' });
    notice.current?.focus();
  }, [shown]);
  const drawn = results.flatMap((r) => r.numbers.filter((n) => !n.preview).map((n) => n.number));
  // As the landing words a commit (landing.ts): posted when it posted journal lines and drew a number, else saved.
  const posted = results.some((r) => r.journalLines.length > 0);
  const said = drawn.length === 0 ? t('form.foundSaved') : t(posted ? 'form.foundPosted' : 'form.foundSavedAs', { number: drawn.join(', ') });
  const documents = onOpenRecord
    ? results.flatMap((r) => {
        const number = r.numbers.find((n) => !n.preview)?.number;
        const target = number ? landingAfterCommit({ ...r, duplicate: false }, records, companyId) : null;
        return target && number ? [{ target, number }] : [];
      })
    : [];
  const queue = t('approval.openQueue');
  return (
    <p ref={notice} className="notice notice-warning" role="status" tabIndex={-1} data-found-earlier="">
      {said}
      {noDraft && <span> {t('form.foundNoDraft')}</span>}
      {drawn.length > 0 && files.length > 0 && <span> {t('form.foundFilesNotAttached', { names: files.join(', ') })}</span>}
      {versionUpdated && <span> {t('form.foundSendAgain')}</span>}
      {mayWait && <span> {t('form.foundAlsoMayWait')}</span>}
      {documents.map(({ target, number }) => (
        <span key={target.path}>
          {' '}
          <a
            href={target.path}
            onClick={(e) => {
              e.preventDefault();
              onOpenRecord?.(target.entity, target.id);
            }}
          >
            {t('result.open', { name: number })}
          </a>
        </span>
      ))}
      {mayWait && (
        <span>
          {' '}
          {routed ? <Link to={QUEUE_HREF}>{queue}</Link> : <a href={QUEUE_HREF}>{queue}</a>}
        </span>
      )}
    </p>
  );
}
