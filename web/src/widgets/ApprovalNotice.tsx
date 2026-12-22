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
 * text (a plan's own wording); the link stays. Outside a router (a component test) the link is a plain anchor.
 */
export function ApprovalNotice({ approvalId, message }: { approvalId?: string | undefined; message?: string }) {
  const { t } = useI18n();
  const routed = useInRouterContext();
  const label = t('approval.openQueue');
  return (
    <p className="notice notice-warning" role="status" {...(approvalId ? { 'data-approval-id': approvalId } : {})}>
      {message ?? t('approval.waiting')}{' '}
      {routed ? <Link to={QUEUE_HREF}>{label}</Link> : <a href={QUEUE_HREF}>{label}</a>}
    </p>
  );
}
