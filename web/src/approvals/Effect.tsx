/*
 * What happens if the request is approved (spec docs/specs/approval-review-card.md, "The card" part 6; #116): the answer of
 * a simulation of `approval.approve`, which is the code path of the approval itself, so nothing here is worked out again.
 */
import { useState, type ReactNode } from 'react';
import { adaptLine } from '../api/adapt';
import type { Approval } from '../api/approvals';
import type { TypedError } from '../contracts/types';
import { formatDate, formatTime } from '../format/date';
import { visible } from '../format/visible';
import { useI18n } from '../i18n';
import { recordForStreams } from '../records/recordModel';
import { JournalLinesTable, Tag, WarningList } from '../widgets';
import { drawsReference, inKey, type EffectStep } from './compareEffects';
import { useLineDetails, type Entry } from './journal';
import { textOf, type Contract } from './labels';
import { FromModule, Withheld } from './RequestParts';
import { isObject, MOST, RecordName, Said, useCard, useCut, Value } from './values';

/** An effect as it was worked out. */
export interface ShownEffect {
  steps: readonly EffectStep[];
  warnings: readonly TypedError[];
  /** When its answer came (UTC). */
  at: string;
}

/** The steps the approval runs, without its own: the first of the answer, with the card's id (RVA20). */
export const stepsRun = (steps: readonly EffectStep[], commandId: string): readonly EffectStep[] => (steps[0]?.commandId === commandId ? steps.slice(1) : steps);

/** How many other requests the approval approves with this one (T44). */
export const othersApproved = (run: readonly EffectStep[]): number => run.flatMap((step) => step.events).filter((event) => event.type === 'approval.approved').length;

/**
 * Where each step comes from that this request does not ask for itself: a reactor added it, or it runs because this request
 * approves another one (RVA36). That one's commands, with what they add, run right after the command that approves it, up to
 * the next command of this request.
 */
function originsOf(run: readonly EffectStep[], { steps: asked }: Approval): ('added' | 'other-request' | null)[] {
  /** How many of the commands asked for have run: they run in their order, each once. */
  let done = 0;
  let inAnother = false;
  return run.map((step) => {
    // One whose content may not be seen has no id here (RVA10): when it is its turn, its name tells it.
    const found = asked.findIndex((s, i) => i >= done && (s.commandId ? s.commandId === step.commandId : i === done && s.command === step.command));
    const own = found >= 0;
    if (own) done = found + 1;
    const origin = own ? null : inAnother ? 'other-request' : 'added';
    inAnother = (inAnother && !own) || othersApproved([step]) > 0;
    return origin;
  });
}

/** What an effect makes, as far as the key of a record tells it. */
interface Made {
  /** Whether the record is not there before the approval: one that it creates, or that has a number it draws. */
  has: (key: string) => boolean;
  /**
   * A key as a person reads it: a number that is drawn, without the escapes that a key needs; every other part as it is written.
   * A bank account's code is escaped in its key too, but an item's code and an address are not, and no contract says so (RVA48).
   */
  read: (key: string) => string;
}

export function madeBy(steps: readonly EffectStep[]): Made {
  const created = new Set(steps.flatMap((step) => step.records.filter((r) => Number(r.version) === 1).map((r) => r.record)));
  const drawn = steps.flatMap((step) => step.numbers.map((number) => number.value));
  return {
    has: (key) => created.has(key) || drawn.some((number) => idIn(key).includes(number)),
    read: (key) => key.split(':').map((part) => drawn.find((number) => number === inKey(part)) ?? part).join(':'),
  };
}

/** What a key says without its category and company, and without the ids in it, which hold no document number. */
const idIn = (key: string) => inKey(key.slice(key.indexOf('/') + 1).replace(/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/gi, ''));

/** A warning or an error with a code in place of each character of it that cannot be seen (decision 8). */
export const visibleProblem = (problem: TypedError): TypedError => ({
  ...problem,
  message: visible(problem.message),
  ...(problem.args ? { args: Object.fromEntries(Object.entries(problem.args).map(([name, value]) => [name, visible(value)])) } : {}),
  ...(problem.suggestion ? { suggestion: { ...problem.suggestion, reason: visible(problem.suggestion.reason) } } : {}),
});

/** The whole effect: warnings first, then every step in its order. */
export function EffectView({ effect, request, commandId }: { effect: ShownEffect; request: Approval; commandId: string }) {
  const { t } = useI18n();
  const { company } = useCard();
  const run = stepsRun(effect.steps, commandId);
  const cut = useCut(run.length, MOST.commands);
  const made = madeBy(effect.steps);
  const origins = originsOf(run, request);
  return (
    <>
      <p className="muted">{t('card.workedOut', { time: formatTime(effect.at, company.timeZone ?? undefined) })}</p>
      <WarningList variant="inline" warnings={effect.warnings.map(visibleProblem)} />
      {run.slice(0, cut.shown).map((step, i) => (
        <div key={i} className="effect-step" {...cut.item(i)}>
          <StepRun step={step} origin={origins[i]!} made={made} />
        </div>
      ))}
      {cut.button}
      {run.every((step) => step.journalEntries.length === 0) && <p>{t('card.nothingPosted')}</p>}
      {effect.steps.some((step) => step.numbers.length > 0) && <p className="muted">{t(drawsReference(effect.steps) ? 'card.numbersAndReferences' : 'card.numbers')}</p>}
    </>
  );
}

/** Something a step does: an event, or a record as it is afterwards. */
interface Change {
  /** What it is called: the event's label, or the kind of record. */
  label: string;
  /** The stream or the record, `category/key`; the category alone when the person may not see what it holds. */
  key: string;
  data: unknown;
  contract: Contract;
  event: boolean;
}

function StepRun({ step, origin, made }: { step: EffectStep; origin: 'added' | 'other-request' | null; made: Made }) {
  const { t, locale } = useI18n();
  const { contracts, company, records, commandLabel } = useCard();
  const changes: Change[] = [
    ...step.events.map(({ type, stream, data }) => ({ label: contracts.eventLabel(type, locale), key: stream, data, contract: contracts.event(type), event: true })),
    ...step.records.map(({ record, data }) => {
      const entity = recordForStreams([record], records, company.id)?.entity;
      return { label: contracts.recordLabel(record, locale), key: record, data, contract: contracts.record(entity), event: false };
    }),
  ];
  const cut = useCut(changes.length, MOST.values);
  const brought = [[step.command, contracts.command(step.command)] as const, ...step.events.map(({ type }) => [type, contracts.event(type)] as const)];
  const modules = new Map(brought.flatMap(([name, { own, module }]) => (own || module === undefined ? [] : [[module, name] as const])).reverse());
  return (
    <>
      <h3 className="section-subtitle">
        <bdi>{visible(commandLabel(step.command))}</bdi> {origin === 'added' && <Tag>{t('card.added')}</Tag>}
      </h3>
      {origin === 'other-request' && <p className="muted">{t('card.fromOther')}</p>}
      {[...modules].map(([module, name]) => (
        <FromModule key={module} name={name} module={module} />
      ))}
      {changes.length > 0 && (
        <ul className="effect-changes">
          {changes.slice(0, cut.shown).map((change, i) => (
            <li key={i} {...cut.item(i)}>
              <ChangeMade change={change} made={made} />
            </li>
          ))}
        </ul>
      )}
      {cut.button}
      <Entries entries={step.journalEntries} />
    </>
  );
}

function ChangeMade({ change: { label, key, data, contract, event }, made }: { change: Change; made: Made }) {
  return (
    <>
      <bdi>{visible(label)}</bdi>{' '}
      {key.includes('/') ? (
        <>
          <ChangedRecord of={key} data={data} made={made} kind={event} />{' '}
          <Details of={label}>{() => <Value name="" value={data} schema={contract.schema} contract={contract} />}</Details>
        </>
      ) : (
        <Withheld />
      )}
    </>
  );
}

/**
 * The record that a stream or a record key leads to, by its title. A key that leads to no kind of record says nothing beside
 * an event (`kind`), whose own label tells what happened; else it is shown without its company, whose own record has its name.
 */
export function ChangedRecord({ of: key, data, made, kind = false }: { of: string; data?: unknown; made: Made; kind?: boolean }) {
  const { locale } = useI18n();
  const { records, company } = useCard();
  const about = recordForStreams([key], records, company.id);
  const meta = records.find((r) => r.entity === about?.entity);
  const id = key.slice(key.indexOf('/') + 1);
  if (!about || !meta) return kind ? null : <Said text={id === company.id ? company.name : made.read(id.replace(`${company.id}:`, ''))} />;
  const title = isObject(data) ? data[meta.titleField] : undefined;
  const isMade = made.has(key);
  return (
    <>
      {kind && <span className="muted">{textOf(meta.label, locale)}</span>}{' '}
      <RecordName {...about} title={typeof title === 'string' ? title : isMade ? made.read(about.id) : undefined} made={isMade} />
    </>
  );
}

/** What is only shown when it is asked for. */
function Details({ of, children }: { of: string; children: () => ReactNode }) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="button button-small button-quiet" aria-expanded={open} onClick={() => setOpen(!open)}>
        {t('record.details')}
        <span className="visually-hidden">: {visible(of)}</span>
      </button>
      {open && <div className="effect-details">{children()}</div>}
    </>
  );
}

/** The journal entries of a step. Lines that are cut still count in the totals, so part of an entry never looks unbalanced. */
function Entries({ entries }: { entries: readonly Entry[] }) {
  const { t, locale } = useI18n();
  const detailsOf = useLineDetails();
  const cut = useCut(
    entries.reduce((count, entry) => count + entry.lines.length, 0),
    MOST.rows,
  );
  let before = 0;
  return (
    <>
      {entries.map(({ postingDate, documentNo, description, currency, lines, closing }, i) => {
        const first = before;
        before += lines.length;
        if (first >= cut.shown && lines.length > 0) return null;
        return (
          <JournalLinesTable
            key={i}
            caption={
              <>
                {t('card.entry', { of: formatDate(postingDate, locale) })}
                {closing && (
                  <>
                    {' '}
                    <Tag>{t('journal.closing')}</Tag>
                  </>
                )}
                {[documentNo, description].map((text, part) => text && <span key={part}> · <Said text={text} /></span>)}
              </>
            }
            lines={lines.map((line) => adaptLine({ currency, ...line }))}
            shown={cut.shown - first}
            row={(line) => cut.item(first + line)}
            text={(said) => <Said text={said} />}
            details={(line) => {
              const details = detailsOf(lines[line]!);
              return (
                details.length > 0 && (
                  <div className="muted">
                    <Said text={details.join(' · ')} />
                  </div>
                )
              );
            }}
          />
        );
      })}
      {cut.button}
    </>
  );
}
