import * as Dialog from '@radix-ui/react-dialog';
import { useContext, useId, useState } from 'react';
import type { ApiClient } from '../api/client';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { CommandMeta, JournalLine, RecordAction, RecordActionEach, RecordData, TypedError } from '../contracts/types';
import { compareDecimals, formatDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import { localizeError, ServerTextContext } from '../i18n/serverText';
import { inOrder, namedIds, placeholderIds, planOutcomeOf, useBoundIds } from '../views/commandIds';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { WarningList } from '../widgets/WarningList';
import { buildEachPlan, eachMessage, eachRowKey } from './eachPlan';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ApprovalNotice } from '../widgets/ApprovalNotice';

// A record action with `each` (spec operations-web "Each (one plan from a list)", OW55-OW58): reads every row of the
// list, asks the `asked` fields once, builds one plan, simulates it and shows each step; Execute posts the same body.

type Step =
  | { kind: 'ask' }
  | { kind: 'busy'; text: 'each.reading' | 'each.simulating' | 'each.executing' }
  | { kind: 'message'; text: string }
  | { kind: 'simulated'; plan: PlanBody; planKey: string; keys: string[]; outcome: PlanOutcome }
  | { kind: 'done'; count: number; warnings: Labelled[] }
  | { kind: 'waiting'; count: number; warnings: Labelled[]; approvalId: string | undefined }
  | { kind: 'refused'; plan: PlanBody; planKey: string; keys: string[]; outcome: PlanOutcome };

export interface EachActionProps {
  action: RecordAction & { each: RecordActionEach };
  command: CommandMeta;
  label: string;
  record: RecordData;
  client: ApiClient;
  /** Without it the server cannot be asked to run plans: the action explains it is not available. */
  plans?: PlanClient;
  companyId: string;
  /** `limits.planMaxSteps` of the UI metadata; undefined: not available (the web never supplies its own number). */
  planMaxSteps?: number;
  today: string;
  commandLabel: (command: string) => string;
  /** The plan committed: the record and its lists may have changed. */
  onCommitted: () => void;
}

/**
 * Every row of a query with `filters` (`$self` → the record id), page after page, in the list's order; it stops reading
 * once the rows exceed `cap` (one plan could not hold them anyway), and then says the count is only a lower bound.
 */
async function allRows(
  client: ApiClient,
  each: RecordActionEach,
  recordId: string,
  companyId: string,
  cap: number,
): Promise<{ rows: Record<string, unknown>[]; truncated: boolean }> {
  const filter = Object.fromEntries(Object.entries(each.filters).map(([name, value]) => [name, value === '$self' ? recordId : value]));
  const rows: Record<string, unknown>[] = [];
  let after: string | undefined;
  for (;;) {
    const page = await client.queryPage(each.query, companyId, filter, after);
    rows.push(...page.rows);
    const last = page.nextAfter === null || page.nextAfter === undefined || page.nextAfter === after;
    if (last) return { rows, truncated: false };
    if (rows.length > cap) return { rows, truncated: true };
    after = page.nextAfter ?? undefined;
  }
}

/** A warning with what it is about: the row's key (`E-2`), or a follow-up's command label. */
interface Labelled {
  warning: TypedError;
  label: string | undefined;
}

/**
 * Every warning of an accepted plan in step order (spec command-warnings decision 11): a step of the plan is named by its
 * row's key, a follow-up (a command id not in the plan) by its command's label; top-level warnings no step carries are
 * listed unnamed.
 */
function labelledWarnings(plan: PlanBody, keys: readonly string[], outcome: PlanOutcome, commandLabel: (command: string) => string): Labelled[] {
  const fromSteps = outcome.steps.flatMap((s) => {
    const index = plan.steps.findIndex((p) => String(p.input.commandId) === s.commandId);
    const label = index >= 0 ? keys[index] : s.command ? commandLabel(s.command) : undefined;
    return s.warnings.map((warning) => ({ warning, label }));
  });
  return fromSteps.length > 0 ? fromSteps : outcome.warnings.map((warning) => ({ warning, label: undefined }));
}

/** The index of the first refused step of the plan (by its command id, else the `steps[i]` of the first error), or -1. */
function firstRefused(plan: PlanBody, outcome: PlanOutcome): { index: number; error: TypedError | undefined } {
  const index = plan.steps.findIndex((step) => outcome.steps.find((s) => s.commandId === step.input.commandId)?.succeeded === false);
  if (index >= 0) {
    const step = outcome.steps.find((s) => s.commandId === plan.steps[index]!.input.commandId);
    return { index, error: step?.errors[0] ?? outcome.errors[0] };
  }
  const error = outcome.errors[0];
  const at = /^steps\[(\d+)\]/.exec(error?.field ?? '');
  return { index: at ? Number(at[1]) : -1, error };
}

export function EachAction({ action, command, label, record, client, plans, companyId, planMaxSteps, today, commandLabel, onCommitted }: EachActionProps) {
  const { t, text, locale } = useI18n();
  const serverText = useContext(ServerTextContext);
  const [open, setOpen] = useState(false);
  const [step, setStep] = useState<Step>({ kind: 'ask' });
  const askedFields = action.each.asked.map((name) => ({ name, field: command.fields.find((f) => f.name === name) }));
  const initialAsked = () => Object.fromEntries(askedFields.map(({ name, field }) => [name, field?.type === 'date' ? today : '']));
  const [asked, setAsked] = useState<Record<string, string>>(initialAsked);
  const baseId = useId();
  const returnFocus = useReturnFocus(open);
  // The plan's ids (its own and its steps'), bound to the plan they went out with (#812, commandIds.ts): the same rows
  // and answers make the same plan again while it waits for approval, so the server answers the same approval.
  const planIds = useBoundIds(namedIds);
  const available = plans !== undefined && planMaxSteps !== undefined;

  const start = () => {
    setStep({ kind: 'ask' });
    setAsked(initialAsked());
    setOpen(true);
  };

  const errorText = (error: TypedError | undefined) => (error ? localizeError(error, serverText, locale, { commandLabel }).message : t('each.failed'));

  const simulate = async () => {
    if (!plans || planMaxSteps === undefined) return;
    try {
      setStep({ kind: 'busy', text: 'each.reading' });
      const { rows, truncated } = await allRows(client, action.each, record.id, companyId, planMaxSteps);
      // More rows than one plan may hold, and more pages unread: the count is only "more than" (OW58).
      if (truncated) return setStep({ kind: 'message', text: t('each.tooManyMore', { max: planMaxSteps }) });
      const args = { command: action.command, each: action.each, record, rows, asked, maxSteps: planMaxSteps, today };
      // The plan with placeholder ids tells plans apart; built again with the ids bound to it (or new ones).
      const sketch = buildEachPlan({ ...args, newId: inOrder(placeholderIds) });
      const planKey = JSON.stringify(sketch.kind === 'plan' ? sketch.plan : null);
      const built = buildEachPlan({ ...args, newId: inOrder(planIds.for(planKey)) });
      // Nothing to do, or more than one plan may hold: nothing is sent (OW57, OW58).
      if (built.kind !== 'plan') return setStep({ kind: 'message', text: eachMessage(built, locale) });
      const keys = rows.map((row) => eachRowKey(action.each, row));
      setStep({ kind: 'busy', text: 'each.simulating' });
      const outcome = await plans.simulatePlan(built.plan, companyId);
      if (!outcome.succeeded && planOutcomeOf(outcome) === 'spent') planIds.spend(planKey);
      setStep({ kind: outcome.succeeded ? 'simulated' : 'refused', plan: built.plan, planKey, keys, outcome });
    } catch {
      setStep({ kind: 'message', text: t('each.failed') });
    }
  };

  const execute = async (plan: PlanBody, planKey: string, keys: string[]) => {
    if (!plans) return;
    try {
      setStep({ kind: 'busy', text: 'each.executing' });
      // The very body that was simulated: same planId, same command ids (OW55).
      planIds.send(planKey);
      const outcome = await plans.executePlan(plan, companyId);
      planIds.settle(planKey, planOutcomeOf(outcome), outcome.approvalId);
      if (outcome.succeeded && outcome.committed) {
        setStep({ kind: 'done', count: plan.steps.length, warnings: labelledWarnings(plan, keys, outcome, commandLabel) });
        onCommitted();
      } else if (outcome.succeeded) {
        // Accepted but not committed: the plan waits for a person's approval (policy), nothing has changed yet; the
        // proposal's warnings show as after a commit (decision 11).
        setStep({ kind: 'waiting', count: plan.steps.length, warnings: labelledWarnings(plan, keys, outcome, commandLabel), approvalId: outcome.approvalId });
      } else {
        setStep({ kind: 'refused', plan, planKey, keys, outcome });
      }
    } catch {
      setStep({ kind: 'message', text: t('each.failed') });
    }
  };

  const lineText = (line: JournalLine) => {
    const debit = compareDecimals(line.debit, '0') !== 0;
    const amount = formatDecimal(debit ? line.debit : line.credit, locale, 2);
    return `${line.account} ${debit ? '+' : '−'}${amount}`;
  };

  return (
    <>
      <button type="button" className="button" onClick={start}>
        {label}
      </button>
      <Dialog.Root open={open} onOpenChange={setOpen}>
        <Dialog.Portal>
          <Dialog.Overlay className="overlay" />
          <Dialog.Content className="dialog" onCloseAutoFocus={returnFocus} aria-describedby={undefined}>
            <Dialog.Title className="dialog-title">{label}</Dialog.Title>
            {!available ? (
              <p className="notice notice-warning" role="alert">
                {t('each.unavailable')}
              </p>
            ) : step.kind === 'ask' ? (
              <form
                onSubmit={(event) => {
                  event.preventDefault();
                  void simulate();
                }}
              >
                {askedFields.map(({ name, field }) => (
                  <div key={name} className="field">
                    <label htmlFor={`${baseId}-${name}`} className="field-label">
                      {field ? text(field.label) : name}
                    </label>
                    <input {...NO_AUTOFILL}
                      id={`${baseId}-${name}`}
                      type={field?.type === 'date' ? 'date' : 'text'}
                      className="input"
                      required={field?.required ?? true}
                      value={asked[name] ?? ''}
                      onChange={(event) => setAsked((current) => ({ ...current, [name]: event.target.value }))}
                    />
                  </div>
                ))}
                <div className="dialog-actions">
                  <button type="submit" className="button button-primary">
                    {t('form.simulate')}
                  </button>
                  <button type="button" className="button" onClick={() => setOpen(false)}>
                    {t('form.cancel')}
                  </button>
                </div>
              </form>
            ) : step.kind === 'busy' ? (
              <p className="muted" role="status">
                {t(step.text)}
              </p>
            ) : step.kind === 'message' ? (
              <p className="notice notice-warning" role="status">
                {step.text}
              </p>
            ) : step.kind === 'done' ? (
              <>
                <p className="notice notice-success" role="status">
                  {t('each.done', { count: step.count })}
                </p>
                <ExecutedWarnings warnings={step.warnings} commandLabel={commandLabel} />
              </>
            ) : step.kind === 'waiting' ? (
              <>
                <ApprovalNotice approvalId={step.approvalId} message={t('each.waiting', { count: step.count })} />
                <ExecutedWarnings warnings={step.warnings} commandLabel={commandLabel} />
              </>
            ) : step.kind === 'refused' ? (
              (() => {
                const refused = firstRefused(step.plan, step.outcome);
                const row = refused.index >= 0 ? step.keys[refused.index] : undefined;
                const error = errorText(refused.error);
                return (
                  <p className="notice notice-danger" role="alert">
                    {row ? t('each.refused', { row, error }) : error}
                  </p>
                );
              })()
            ) : (
              <>
                {step.outcome.warnings.length > 0 && (
                  <p className="notice notice-warning each-warning-count" role="status">
                    {step.outcome.warnings.length === 1 ? t('each.warningsOne') : t('each.warningsMany', { count: step.outcome.warnings.length })}
                  </p>
                )}
                <ScrollBox className="table-scroll" label={t('each.steps')}>
                  <table className="grid">
                    <thead>
                      <tr>
                        <th scope="col">{t('each.row')}</th>
                        <th scope="col">{t('each.outcome')}</th>
                      </tr>
                    </thead>
                    <tbody>
                      {step.plan.steps.map((planStep, index) => {
                        const outcome = step.outcome.steps.find((s) => s.commandId === planStep.input.commandId);
                        const lines = outcome?.journalLines ?? [];
                        return (
                          <tr key={String(planStep.input.commandId)}>
                            <td>{step.keys[index]}</td>
                            <td>
                              {lines.length > 0 ? lines.map(lineText).join(' / ') : <span className="muted">{t('each.noEntry')}</span>}
                              {/* The row's warnings, the text alone (decision 14). */}
                              <WarningList warnings={outcome?.warnings ?? []} title={null} variant="inline" commandLabel={commandLabel} />
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </ScrollBox>
                {/* Follow-ups (command ids not in the plan) have no row: their warnings, named by the command (CW89). */}
                {(() => {
                  const inPlan = new Set(step.plan.steps.map((p) => String(p.input.commandId)));
                  const followUps = step.outcome.steps.filter((s) => !inPlan.has(s.commandId) && s.warnings.length > 0);
                  const warnings = followUps.flatMap((s) => s.warnings.map((warning) => ({ warning, label: s.command ? commandLabel(s.command) : undefined })));
                  return (
                    <WarningList
                      warnings={warnings.map((w) => w.warning)}
                      label={(_, index) => warnings[index]?.label}
                      commandLabel={commandLabel}
                    />
                  );
                })()}
                <div className="dialog-actions">
                  <button type="button" className="button button-primary" onClick={() => void execute(step.plan, step.planKey, step.keys)}>
                    {t('each.execute')}
                  </button>
                  <button type="button" className="button" onClick={() => setOpen(false)}>
                    {t('form.cancel')}
                  </button>
                </div>
              </>
            )}
            {(!available || (step.kind !== 'ask' && step.kind !== 'simulated' && step.kind !== 'busy')) && (
              <div className="dialog-actions">
                <button type="button" className="button" onClick={() => setOpen(false)}>
                  {t('explain.close')}
                </button>
              </div>
            )}
          </Dialog.Content>
        </Dialog.Portal>
      </Dialog.Root>
    </>
  );
}

/** After executing (or while waiting for approval): *With warnings:* and each warning named by its row or command. */
function ExecutedWarnings({ warnings, commandLabel }: { warnings: readonly Labelled[]; commandLabel: (command: string) => string }) {
  const { t } = useI18n();
  return (
    <WarningList
      warnings={warnings.map((w) => w.warning)}
      title={t('each.doneWarnings')}
      label={(_, index) => warnings[index]?.label}
      commandLabel={commandLabel}
    />
  );
}
