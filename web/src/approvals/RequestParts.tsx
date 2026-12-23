/*
 * The parts of the approval card that say who asked for what, and why a person is needed (spec
 * docs/specs/approval-review-card.md, "The card" parts 1 to 5; #116). They show the stored request alone, as
 * `GET /approvals/{approvalId}` answers it: what approving it does comes from a simulation (Effect.tsx).
 */
import { useId, type ReactNode, type Ref } from 'react';
import { Link } from 'react-router';
import { approvalPath, type Approval } from '../api/approvals';
import { formatDateTime } from '../format/date';
import { visible } from '../format/visible';
import { useI18n } from '../i18n';
import { ActorName } from '../records/ActorName';
import { usePrincipal } from '../records/principals';
import { Tag } from '../widgets';
import { fieldOf, textOf } from './labels';
import { CommandFields, isNothing, isObject, MOST, Said, useCard, useCut, Value, type Member } from './values';

/** A part of the card: a region named by its heading. */
export function Part({ title, busy, children }: { title: string; busy?: boolean; children: ReactNode }) {
  const id = useId();
  return (
    <section className="record-section" aria-labelledby={id} aria-busy={busy}>
      <h2 id={id} className="section-title">
        {title}
      </h2>
      {children}
    </section>
  );
}

/** What is asked for, who asked and when, and whether it still waits. `answer` is the line that says who answered it. */
export function Heading({ request, answer }: { request: Approval; answer: Ref<HTMLParagraphElement> }) {
  const { t, locale } = useI18n();
  const { company } = useCard();
  const { openedAt } = request;
  // The name stands in the middle of the sentence in either language.
  const [before = '', after = ''] = (
    openedAt === null ? t('card.askedByWhom') : t('card.askedBy', { time: formatDateTime(openedAt, locale, company.timeZone ?? undefined) })
  ).split('{who}');
  return (
    <header className="card-heading">
      <h1 className="page-title">
        <bdi>{visible(textOf(request.labels, locale) ?? '')}</bdi>
      </h1>
      {request.status === 'pending' ? (
        <p>
          <Tag tone="warning">{t('card.waiting')}</Tag>
        </p>
      ) : (
        <Answer request={request} line={answer} />
      )}
      <p className="muted">
        {before}
        <ActorName actor={request.requestedBy} onBehalfOf={request.onBehalfOf} />
        {after}
      </p>
    </header>
  );
}

/** Who answered the request and how (T28, T29). */
function Answer({ request, line }: { request: Approval; line: Ref<HTMLParagraphElement> }) {
  const { t, locale } = useI18n();
  const { catalog } = useCard();
  const person = usePrincipal(request.decidedBy);
  const name = visible(person === undefined ? '…' : person?.name || person?.email || (request.decidedBy?.id ?? ''));
  const code = request.rejectionReason ?? '';
  const reason = textOf(fieldOf(catalog, 'approval.reject', 'reason')?.options?.find((option) => option.value === code)?.label, locale) ?? visible(code);
  return (
    <>
      <p ref={line} tabIndex={-1} className="notice" role="status">
        {request.status === 'approved' ? t('card.approvedBy', { name }) : t('card.rejectedBy', { name, reason })}
      </p>
      {!isNothing(request.note) && (
        <blockquote className="card-words">
          <Said text={request.note!} />
        </blockquote>
      )}
    </>
  );
}

/** Why a person is needed (T3 to T5). */
export function Why({ request: { policy } }: { request: Approval }) {
  const { t } = useI18n();
  const { commandLabel } = useCard();
  return (
    <Part title={t('card.why')}>
      {policy.followUp && <p>{t('card.alongside', { command: visible(commandLabel(policy.followUp.command)) })}</p>}
      <p>{policy.rule === null || policy.consequenceClass ? t('card.consequence') : t('card.rule', { rule: visible(policy.rule) })}</p>
    </Part>
  );
}

/** The asker's own words: the reason and what it is based on, as text nobody has checked (decision 8). */
export function Words({ request: { reason, sources } }: { request: Approval }) {
  const { t, locale } = useI18n();
  const { records } = useCard();
  const cut = useCut(sources.length, MOST.values);
  const silent = isNothing(reason);
  return (
    <Part title={t('card.words')}>
      {(!silent || sources.length > 0) && <p className="muted">{t('card.unchecked')}</p>}
      {silent ? (
        <p>{t('card.noReason')}</p>
      ) : (
        <blockquote className="card-words">
          <Said text={reason!} />
        </blockquote>
      )}
      {sources.length > 0 && (
        <>
          <h3 className="section-subtitle">{t('card.sources')}</h3>
          <ul className="value-list">
            {sources.slice(0, cut.shown).map(({ kind, id, label }, i) => (
              <li key={i} {...cut.item(i)}>
                <span className="muted">{textOf(records.find((r) => r.entity === kind)?.label, locale) ?? visible(kind)}:</span> <Said text={label || id} />
              </li>
            ))}
          </ul>
          {cut.button}
        </>
      )}
    </Part>
  );
}

/** What was asked: every stored command with its input (decision 7), numbered when there are several. */
export function Asked({ request: { steps } }: { request: Approval }) {
  const { t } = useI18n();
  const cut = useCut(steps.length, MOST.commands);
  return (
    <Part title={t('card.asked')}>
      {steps.length === 1 ? (
        <AskedCommand command={steps[0]!} />
      ) : (
        <ol className="card-commands">
          {steps.slice(0, cut.shown).map((step, i) => (
            <li key={i} {...cut.item(i)}>
              <AskedCommand command={step} />
            </li>
          ))}
        </ol>
      )}
      {cut.button}
    </Part>
  );
}

function AskedCommand({ command }: { command: Approval['steps'][number] }) {
  const { t } = useI18n();
  const { contracts, commandLabel } = useCard();
  const { command: name, input, partnerModule } = command;
  const contract = contracts.command(name);
  const inner = name === 'approval.approve' && isObject(input) && typeof input.approvalId === 'string' ? input.approvalId : undefined;
  // The command's own id says nothing to a person; the link to the inner request stands for its id.
  const leaveOut = ({ name: field, value }: Member) => (field === 'commandId' && value === command.commandId) || (field === 'approvalId' && inner !== undefined);
  return (
    <>
      <h3 className="section-subtitle">
        <bdi>{visible(commandLabel(name))}</bdi>
      </h3>
      {partnerModule && <FromModule name={name} module={partnerModule} />}
      {inner !== undefined && (
        <p>
          <Link to={approvalPath(inner)}>{t('card.openInner')}</Link>
        </p>
      )}
      {command.withheld ? (
        <Withheld />
      ) : isObject(input) ? (
        <CommandFields value={input} contract={contract} leaveOut={leaveOut} />
      ) : (
        <Value name="" value={input} schema={contract.schema} contract={contract} />
      )}
    </>
  );
}

/** Says that somebody may not see what this command or change holds (T15). */
export function Withheld() {
  return <p className="muted">{useI18n().t('card.withheld')}</p>;
}

/** Says whose words the label and the names of the fields are, when they are not the product's (RVA9, T56). */
export function FromModule({ name, module }: { name: string; module: string }) {
  const { t } = useI18n();
  return (
    <p className="muted">
      <code>{visible(name)}</code> {t('card.partner', { module: visible(module) })}
    </p>
  );
}
