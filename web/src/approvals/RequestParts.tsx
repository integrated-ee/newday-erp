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
import { SET_COMPANY_LOGO, WaitingCompanyLogo, waitingLogoClient } from '../home/WaitingCompanyLogo';
import { useI18n } from '../i18n';
import { ActorName } from '../records/ActorName';
import { usePrincipal } from '../records/principals';
import { useSession } from '../shell/session';
import { Tag } from '../widgets';
import { fieldOf, textOf } from './labels';
import { CommandFields, isNothing, isObject, MOST, RecordName, Said, useCard, useCut, useTitle, Value, type Member } from './values';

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

/**
 * What the request is based on: a record by its name, with the link to its page (RVA49). What the asker calls it stands
 * beside the name when it says something else, and in its place when the reader cannot read the record.
 */
function Source({ kind, id, label }: Approval['sources'][number]) {
  const { locale } = useI18n();
  const { records } = useCard();
  const title = useTitle(kind, id);
  const words = isNothing(label) ? '' : label!;
  return (
    <>
      <span className="muted">{textOf(records.find((r) => r.entity === kind)?.label, locale) ?? visible(kind)}:</span> <RecordName entity={kind} id={id} title={words} />
      {title && words && !title.toLowerCase().includes(words.trim().toLowerCase()) && (
        <>
          {' · '}
          <Said text={words} />
        </>
      )}
    </>
  );
}

/** The asker's own words: the reason and what it is based on, as text nobody has checked (decision 8). */
export function Words({ request: { reason, sources } }: { request: Approval }) {
  const { t } = useI18n();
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
            {sources.slice(0, cut.shown).map((source, i) => (
              <li key={i} {...cut.item(i)}>
                <Source {...source} />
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
export function Asked({ request: { id, status, steps } }: { request: Approval }) {
  const { t } = useI18n();
  const cut = useCut(steps.length, MOST.commands);
  // A request that sets the logo twice has one picture that waits, that of the last command that does (RVA47).
  const logoAt = status === 'pending' ? steps.findLastIndex((step) => step.command === SET_COMPANY_LOGO) : -1;
  const asked = (step: Approval['steps'][number], i: number) => <AskedCommand command={step} picture={i === logoAt && <LogoAsked approvalId={id} />} />;
  return (
    <Part title={t('card.asked')}>
      {steps.length === 1 ? (
        asked(steps[0]!, 0)
      ) : (
        <ol className="card-commands">
          {steps.slice(0, cut.shown).map((step, i) => (
            <li key={i} {...cut.item(i)}>
              {asked(step, i)}
            </li>
          ))}
        </ol>
      )}
      {cut.button}
    </Part>
  );
}

/** The picture of a logo that waits, for whoever may upload one (RV95, #920); for anyone else, that they may not see it (T45). */
function LogoAsked({ approvalId }: { approvalId: string }) {
  const { t } = useI18n();
  const { client, company, operationPermitted } = useSession();
  const logos = waitingLogoClient(client, operationPermitted);
  if (!logos) return <p className="muted">{t('card.noPicture')}</p>;
  // The card says that the picture is still to come: *Approve* does not wait for it.
  return <WaitingCompanyLogo client={logos} approvalId={approvalId} companyId={company.id} loading={<p className="muted">{t('app.loading')}</p>} />;
}

function AskedCommand({ command, picture }: { command: Approval['steps'][number]; picture: ReactNode }) {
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
      {picture}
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
