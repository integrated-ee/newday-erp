/*
 * What waits for this person, on the home page (specs home-key-figures, #403, and approval-review-card RV10, #116). The title
 * of a request opens its card, and under that of a new company logo is its picture (#920); a notice tells of work that ran by
 * itself. After an answer the person is back here, and what became of the request is said once.
 */
import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { approvalPath } from '../api/approvals';
import type { QueueItem } from '../api/client';
import { textOf } from '../approvals/labels';
import type { Answered } from '../approvals/useApproval';
import { formatDateTime } from '../format/date';
import { visible } from '../format/visible';
import { useI18n, type MessageKey } from '../i18n';
import { ActorName } from '../records/ActorName';
import { useSession } from '../shell/session';
import { Tag } from '../widgets';
import { ScrollBox } from '../widgets/ScrollBox';
import { WaitingCompanyLogo, waitingLogoClient, waitsWithLogo } from './WaitingCompanyLogo';

const STATUS: Record<QueueItem['status'], MessageKey> = { waiting: 'home.status.waiting', snoozed: 'home.status.snoozed', notice: 'home.status.notice' };

/** The queue of the active company; the page makes it anew for another one. */
export function Queue() {
  const { t, locale } = useI18n();
  const { client, company, operationPermitted } = useSession();
  const logos = waitingLogoClient(client, operationPermitted);
  const { pathname, search, hash, state } = useLocation();
  const navigate = useNavigate();
  const [items, setItems] = useState<QueueItem[] | null>(null);
  const [failed, setFailed] = useState(false);

  // Opened as `/#queue` (an approval's "Open the queue", #812): the queue comes into view once it has loaded.
  const shown = items !== null || failed;
  useEffect(() => {
    if (hash === '#queue' && shown) document.getElementById('queue')?.scrollIntoView?.({ block: 'start' });
  }, [hash, shown]);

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

  // Taken out of the history, so that it is not said again on a reload or on the way back to this page.
  const arrived = (state as { answered?: Answered } | null)?.answered;
  const [answered] = useState(arrived);
  useEffect(() => {
    if (arrived) void navigate(pathname + search + hash, { replace: true, state: null });
  }, [arrived, navigate, pathname, search, hash]);

  return (
    <div id="queue" className="home-queue">
      <div role="status">
        {answered?.companyId === company.id && (
          <p className="notice notice-success">
            {t(`card.done.${answered.outcome}`, { title: visible(textOf(answered.title, locale) ?? '') })}
            {answered.path && (
              <>
                {' '}
                <Link to={answered.path}>{t('card.done.open')}</Link>
              </>
            )}
          </p>
        )}
      </div>
      {failed && (
        <p className="notice notice-danger" role="alert">
          {t('view.loadFailed')}
        </p>
      )}
      {items === null && !failed && <p className="muted">{t('app.loading')}</p>}
      {items !== null && items.length === 0 && <p className="empty">{t('home.empty')}</p>}
      {items !== null && items.length > 0 && (
        <ScrollBox>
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
              {items.map((item) => {
                const title = <bdi>{visible(textOf(item.labels ?? undefined, locale) ?? item.title)}</bdi>;
                return (
                  <tr key={item.id}>
                    <td>
                      {item.kind === 'approval' ? <Link to={approvalPath(item.id)}>{title}</Link> : title}
                      {logos && waitsWithLogo(item) && <WaitingCompanyLogo client={logos} approvalId={item.id} companyId={company.id} />}
                    </td>
                    {/* The queue names a person or an agent by its id, and the system by its name. */}
                    <td>{item.actor.kind === 'system' ? item.actor.name : <ActorName actor={{ kind: item.actor.kind, id: item.actor.name }} />}</td>
                    <td className="numeric">{formatDateTime(item.createdAt, locale, company.timeZone ?? undefined)}</td>
                    <td>
                      <Tag tone={item.status === 'waiting' ? 'warning' : 'neutral'}>{t(STATUS[item.status] ?? 'home.status.waiting')}</Tag>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </ScrollBox>
      )}
    </div>
  );
}
