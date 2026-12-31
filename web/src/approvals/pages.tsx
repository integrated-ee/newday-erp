/*
 * `/approvals/:approvalId`, the approval card (spec docs/specs/approval-review-card.md, increment A2; #116): a request that
 * waits for a person, what approving it does, and the person's answer. The parts stand in the order they are to be read:
 * the effect before the buttons.
 */
import { useEffect, useMemo, useRef, useState, type ReactNode, type Ref } from 'react';
import { Link, useParams } from 'react-router';
import { isApprovalsClient, type Approval, type ApprovalsClient } from '../api/approvals';
import type { ApiClient } from '../api/client';
import { visible } from '../format/visible';
import { useI18n, type MessageKey } from '../i18n';
import { cachedResolver } from '../records/principals';
import { useSession } from '../shell/session';
import { useDocumentTitle } from '../shell/useDocumentTitle';
import { ErrorDisplay } from '../widgets';
import { QUEUE_HREF } from '../widgets/ApprovalNotice';
import { CommandInfoContext } from '../widgets/commandInfo';
import { ChangedTable } from './ChangedTable';
import { EffectView, othersApproved, stepsRun, visibleProblem } from './Effect';
import { Contracts, textOf } from './labels';
import { RejectQuestion } from './RejectQuestion';
import { Asked, Heading, Part, Why, Words } from './RequestParts';
import { useApproval, type EffectState, type Told } from './useApproval';
import { CardContext, type Card } from './values';

export function ApprovalPage() {
  const { approvalId = '' } = useParams();
  const { client, company } = useSession();
  const { t } = useI18n();
  if (!isApprovalsClient(client)) return <Problem text={t('card.loadFailed')} />;
  // Another request, or another company, is another card: nothing of this one is left on it (RV24).
  return <ApprovalCard key={`${company.id}/${approvalId}`} client={client} approvalId={approvalId} />;
}

/** A request for nothing but to take the company out of the archive: the one that can be answered in there (#885). */
const asksToUnarchive = ({ steps }: Approval): boolean => steps.length === 1 && steps[0]!.command === 'company.unarchive';

/** An agent's request for nothing but general journals (spec agent-journals decision 8): its person checks the lines. */
const isAgentsJournal = ({ requestedBy, steps }: Approval): boolean =>
  requestedBy.kind === 'agent' && steps.length > 0 && steps.every(({ command }) => command === 'journal.post' || command === 'journal.reverse');

function BackToQueue() {
  return <Link to={QUEUE_HREF}>{useI18n().t('card.back')}</Link>;
}

/** The page when there is no request to show. */
function Problem({ text, children }: { text: string; children?: ReactNode }) {
  return (
    <div className="page">
      <p className="notice notice-danger" role="alert">
        {text}
      </p>
      <div className="button-row">
        {children}
        <BackToQueue />
      </div>
    </div>
  );
}

const TOLD: Record<Told, MessageKey> = {
  checking: 'card.checking',
  'approval-waits': 'card.approvalStillWaits',
  'rejection-waits': 'card.answerStillWaits',
  unknown: 'card.noConnection',
  archived: 'shell.archivedBanner',
};

function ApprovalCard({ client, approvalId }: { client: ApiClient & ApprovalsClient; approvalId: string }) {
  const { t, locale } = useI18n();
  const { catalog, company, companies, permitted } = useSession();
  const { request, readFailed, load, effect, canBeApproved, told, busy, outcome, commandId, approve, reject, tryAgain } = useApproval(client, approvalId);
  const [asking, setAsking] = useState(false);
  const toldAt = useRef<HTMLDivElement>(null);
  const effectAt = useRef<HTMLDivElement>(null);
  const answerAt = useRef<HTMLParagraphElement>(null);
  const rejectButton = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (outcome) ({ told: toldAt, effect: effectAt, answer: answerAt })[outcome.of].current?.focus();
  }, [outcome]);

  const readRecord = useMemo(
    () =>
      cachedResolver((address) => {
        const slash = address.indexOf('/');
        return client.getRecord(address.slice(0, slash), address.slice(slash + 1), company.id);
      }),
    [client, company.id],
  );
  const card = useMemo<Card>(() => {
    const contracts = Contracts.of(catalog);
    // The request says what its commands are called, also one that runs along and that nobody could send.
    const named = new Map([...(request?.steps ?? []), ...(request?.followUps ?? [])].map((command) => [command.command, command.labels]));
    const commandLabel = (command: string) => textOf(named.get(command), locale) ?? contracts.commandLabel(command, locale);
    return { catalog, contracts, records: catalog.records ?? [], company, companies, readRecord, commandLabel };
  }, [catalog, company, companies, readRecord, request, locale]);
  // The next step of an error is told, not offered: the card answers the request and starts nothing else.
  const commandInfo = useMemo(() => ({ label: card.commandLabel, isAvailable: () => false }), [card]);
  useDocumentTitle(request && visible(textOf(request.labels, locale) ?? ''));

  if (readFailed) {
    return (
      <Problem text={t('card.loadFailed')}>
        <button type="button" className="button" onClick={() => void load()}>
          {t('app.retry')}
        </button>
      </Problem>
    );
  }
  if (request === undefined) return <p className="app-status">{t('app.loading')}</p>;
  if (request === null) return <Problem text={t('card.notFound')} />;

  const { own } = request;
  const pending = request.status === 'pending';
  const mayApprove = permitted?.('approval.approve') ?? true;
  const mayReject = permitted?.('approval.reject') ?? true;
  // In an archived company nothing can be changed, so nothing is answered either (decision 19), but for the way out of there.
  const closed = (company.archived === true && !asksToUnarchive(request)) || told === 'archived' || (effect.kind === 'refused' && effect.why === 'archived');
  // A person's own request, or their agent's, is for another person, unless the server says they may approve it:
  // a journal their agent prepared, or anything of theirs in a company that needs no second person (#1107).
  const mine = own && request.ownMayApprove && mayApprove;
  const forAnother = own && !mine;
  const canApprove = pending && !forAnother && mayApprove && !closed && effect.kind !== 'refused';
  const canReject = pending && mayReject && !closed;
  // Nothing is sent while something runs, nor while nobody knows what became of the last answer.
  const waits = busy !== null || told === 'unknown';
  const others = canApprove && effect.kind === 'shown' ? othersApproved(stepsRun(effect.effect.steps, commandId)) : 0;
  const retry = (
    <button type="button" className="button" disabled={busy !== null} onClick={() => void tryAgain()}>
      {t('app.retry')}
    </button>
  );
  const closeQuestion = () => {
    setAsking(false);
    rejectButton.current?.focus();
  };

  return (
    <CardContext.Provider value={card}>
      <CommandInfoContext.Provider value={commandInfo}>
        <div className="page approval-card">
          <Heading request={request} answer={answerAt} />
          <Why request={request} />
          <Words request={request} />
          <Asked request={request} />
          {pending && (
            <Part title={t('card.effect')} busy={!forAnother && mayApprove && effect.kind === 'working'}>
              {forAnother ? (
                <p>{t('card.own')}</p>
              ) : !mayApprove ? (
                <p>{t(mayReject ? 'card.rejectOnly' : 'card.readOnly')}</p>
              ) : (
                <EffectPart state={effect} request={request} commandId={commandId} mayReject={mayReject} at={effectAt} retry={told === 'unknown' ? null : retry} />
              )}
            </Part>
          )}
          <div className="card-actions">
            <div ref={toldAt} tabIndex={-1} role="status">
              {told && <p className="notice notice-warning">{t(TOLD[told])}</p>}
            </div>
            {told === 'unknown' && retry}
            {canApprove && mine && <p>{t(isAgentsJournal(request) ? 'card.agentPrepared' : 'card.ownCheck')}</p>}
            {others > 0 && <p>{t('card.inner', { count: others })}</p>}
            <div className="button-row">
              {canApprove && (
                <button type="button" className="button button-primary" disabled={waits || !canBeApproved} onClick={() => void approve()}>
                  {t(busy === 'approve' ? 'card.approving' : 'card.approve')}
                </button>
              )}
              {canReject && (
                <button ref={rejectButton} type="button" className="button" disabled={waits} aria-expanded={asking} onClick={() => setAsking(!asking)}>
                  {t(own ? 'card.withdraw' : 'card.reject')}
                </button>
              )}
              <BackToQueue />
            </div>
            {canReject && asking && <RejectQuestion own={own} busy={waits} onSend={reject} onCancel={closeQuestion} />}
          </div>
        </div>
      </CommandInfoContext.Provider>
    </CardContext.Provider>
  );
}

interface EffectPartProps {
  state: EffectState;
  request: Approval;
  commandId: string;
  mayReject: boolean;
  /** What takes the focus when this is what came of a press. */
  at: Ref<HTMLDivElement>;
  /** *Try again*; null while another one stands on the card. */
  retry: ReactNode;
}

/** What approving does, or why nobody can say it or it cannot be done. */
function EffectPart({ state, request, commandId, mayReject, at, retry }: EffectPartProps) {
  const { t } = useI18n();
  const run = state.kind === 'shown' ? stepsRun(state.effect.steps, commandId) : [];
  const changed = state.kind === 'shown' ? state.changed : null;
  return (
    <>
      <div ref={state.kind === 'shown' && !changed ? at : undefined} tabIndex={-1} role="status">
        {state.kind === 'working' && <p className="muted">{t('card.working')}</p>}
        {state.kind === 'shown' && <p>{t('card.counts', { steps: run.length, entries: run.reduce((count, step) => count + step.journalEntries.length, 0) })}</p>}
      </div>
      {state.kind === 'failed' && (
        <div ref={at} tabIndex={-1} role="alert" className="notice notice-danger">
          {t('card.effectUnknown')}
        </div>
      )}
      {state.kind === 'refused' && (
        <div ref={at} tabIndex={-1} role="alert" className="notice notice-danger">
          {state.why === 'now' && <p>{t('card.cannotNow')}</p>}
          <ErrorDisplay variant="inline" errors={state.errors.map(visibleProblem)} />
          {state.why === 'right' && <p>{t(mayReject ? 'card.rejectOnly' : 'card.readOnly')}</p>}
          {state.why === 'sign-in' && <p>{t('card.signInAgain')}</p>}
        </div>
      )}
      {(state.kind === 'failed' || (state.kind === 'refused' && state.why === 'now')) && retry}
      {changed && (
        <>
          <div ref={at} tabIndex={-1} role="alert" className="notice notice-warning">
            {t('card.changed')}
          </div>
          <ChangedTable changed={changed} commandId={commandId} />
        </>
      )}
      {state.kind === 'shown' && <EffectView effect={state.effect} request={request} commandId={commandId} />}
    </>
  );
}
