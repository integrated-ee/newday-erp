import { useEffect, useRef } from 'react';
import { Link, useInRouterContext } from 'react-router';
import { useI18n } from '../i18n';

/**
 * The home page's queue, where an approval waits (GET /queue lists it; its item's id is the approval id,
 * docs/specs/slice-4/policy-engine.md PE58). The key figure "Waiting for you" links there too.
 */
export const QUEUE_HREF = '/#queue';

/**
 * What a screen says when a policy rule held its command for a person's approval (#812; policy-engine decision 5):
 * nothing is saved yet, and the approval waits in the queue, which the notice links to. `message` replaces the standard
 * text (a plan's own wording, or what was sent earlier); `details` follow it (an earlier approval that still waits, files
 * not attached yet); the link stays. Outside a router (a component test) the link is a plain anchor. Given `focusKey`,
 * the notice is scrolled to and focused whenever the key changes: each time a hold is answered.
 */
export function ApprovalNotice({
  approvalId,
  message,
  details = [],
  focusKey,
}: {
  approvalId?: string | undefined;
  message?: string;
  details?: readonly string[];
  focusKey?: number | string;
}) {
  const { t } = useI18n();
  const routed = useInRouterContext();
  const label = t('approval.openQueue');
  const notice = useRef<HTMLParagraphElement>(null);
  useEffect(() => {
    if (focusKey === undefined) return;
    notice.current?.scrollIntoView?.({ block: 'nearest' });
    notice.current?.focus();
  }, [focusKey]);
  return (
    <p
      ref={notice}
      className="notice notice-warning"
      role="status"
      {...(focusKey !== undefined ? { tabIndex: -1 } : {})}
      {...(approvalId ? { 'data-approval-id': approvalId } : {})}
    >
      {message ?? t('approval.waiting')}{' '}
      {details.map((detail) => (
        <span key={detail}>{detail} </span>
      ))}
      {routed ? <Link to={QUEUE_HREF}>{label}</Link> : <a href={QUEUE_HREF}>{label}</a>}
    </p>
  );
}
