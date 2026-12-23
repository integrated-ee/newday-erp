import * as Dialog from '@radix-ui/react-dialog';
import { useState, type ReactElement } from 'react';
import type { SystemCompanyRule, SystemText } from '../api/system';
import type { CommandResult, Locale, TypedError } from '../contracts/types';
import { useI18n } from '../i18n';
import { localizeError } from '../i18n/serverText';
import { useSession } from '../shell/session';
import { oneId, outcomeOf, spendsIds, useBoundIds } from '../views/commandIds';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ApprovalNotice } from '../widgets/ApprovalNotice';

/*
 * The company's decision rules on Setup → System and modules (spec docs/specs/rule-bindings.md §6 and RB83, #549): each
 * rule, its module, who answers it (the built-in rule, the bound provider's title, or an error badge when the bound
 * provider is not installed) and the other registered providers. "Change" is offered only when
 * `permitted('rule-binding.set')` (never for an agent, decision 9) and opens the form of rule-binding.set: the slot
 * prefilled and read-only, a choice of the built-in rule and the installed providers, an optional reason. The form
 * simulates first and commits the same payload; the server stays the judge.
 */

/** The command that binds a decision rule to a provider. */
const SET_BINDING = 'rule-binding.set';

/** The provider name of the built-in rule (RuleBindings.BuiltIn). */
const BUILT_IN = 'built-in';

function textIn(value: SystemText | undefined, locale: Locale, fallback: string): string {
  return value?.[locale] || value?.en || fallback;
}

/** The table of the company's decision rules, with Change when permitted; `onChanged` re-reads the page. */
export function DecisionRules({ rules, onChanged }: { rules: readonly SystemCompanyRule[]; onChanged: () => void }): ReactElement {
  const { t, locale } = useI18n();
  const { permitted } = useSession();
  const [editing, setEditing] = useState<SystemCompanyRule | null>(null);
  const mayChange = permitted?.(SET_BINDING) === true;

  return (
    <>
      <ScrollBox>
        <table className="grid">
          <caption>{t('system.rules')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('system.rule')}</th>
              <th scope="col">{t('system.module')}</th>
              <th scope="col">{t('system.answeredBy')}</th>
              <th scope="col">{t('system.otherProviders')}</th>
            </tr>
          </thead>
          <tbody>
            {rules.map((rule) => {
              const bound = rule.providers.find((p) => p.name === rule.provider);
              const others = rule.providers.filter((p) => p.name !== rule.provider);
              return (
                <tr key={rule.slot}>
                  <td title={textIn(rule.description, locale, '')}>
                    {textIn(rule.title, locale, rule.slot)} <code className="muted">{rule.slot}</code>
                  </td>
                  <td>{rule.module}</td>
                  <td>
                    {rule.provider === BUILT_IN ? (
                      t('system.builtInRule')
                    ) : rule.providerMissing ? (
                      <>
                        <code>{rule.provider}</code> <span className="tag tag-danger">{t('system.providerMissing')}</span>
                      </>
                    ) : (
                      <span title={textIn(bound?.description, locale, '')}>{textIn(bound?.title, locale, rule.provider)}</span>
                    )}
                    {mayChange && (
                      <>
                        {' '}
                        <button type="button" className="btn btn-small" onClick={() => setEditing(rule)}>
                          {t('system.change')}
                        </button>
                      </>
                    )}
                  </td>
                  <td>{others.length === 0 ? '—' : others.map((p) => textIn(p.title, locale, p.name)).join('; ')}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>
      {editing && (
        <RuleBindingDialog
          rule={editing}
          onClose={() => setEditing(null)}
          onApplied={() => {
            setEditing(null);
            onChanged();
          }}
        />
      )}
    </>
  );
}

/** `waiting`: the approval id of an Apply a policy rule held for a person's approval (#812); nothing changed yet. */
type Step = { result: CommandResult | null; errors: TypedError[]; busy: boolean; noAnswer: boolean; waiting?: string };

/** The form of rule-binding.set for one rule: simulate, then apply the same payload. */
function RuleBindingDialog({ rule, onClose, onApplied }: { rule: SystemCompanyRule; onClose: () => void; onApplied: () => void }): ReactElement {
  const { t, locale } = useI18n();
  const { client, company, catalog, commandLabel } = useSession();
  const [provider, setProvider] = useState(rule.provider);
  const [reason, setReason] = useState('');
  // The command id is bound to the payload an Apply went out with (#812, commandIds.ts): applying the same rule again
  // while it waits for approval asks about the same approval; any other payload has its own id.
  const bindingIds = useBoundIds(oneId);
  const [step, setStep] = useState<Step>({ result: null, errors: [], busy: false, noAnswer: false });
  const fields = catalog.commands.find((c) => c.name === SET_BINDING)?.fields ?? [];
  const label = (name: string, fallback: string) => {
    const text = fields.find((f) => f.name === name)?.label;
    return text?.[locale] || text?.en || fallback;
  };
  // The reason's limit comes from the contract (maxLength); without one the server's reason-too-long refusal says it.
  const maxReason = fields.find((f) => f.name === 'reason')?.maxLength;
  const body = { slot: rule.slot, provider, reason: reason.trim() === '' ? null : reason.trim() };
  const key = JSON.stringify(body);
  const payload = { commandId: bindingIds.for(key), ...body };

  function edited(update: () => void) {
    // A changed form is another payload, with its own command id, and the preview no longer holds.
    update();
    setStep({ result: null, errors: [], busy: false, noAnswer: false });
  }

  async function simulate() {
    setStep({ result: null, errors: [], busy: true, noAnswer: false });
    try {
      const result = await client.simulate(SET_BINDING, payload, company.id);
      const refused = result.status === 'refused';
      // A rejected approval, or an id the server keeps for another payload: the next preview takes a new id.
      if (refused && spendsIds(result.errors)) bindingIds.spend(key);
      setStep({ result: refused ? null : result, errors: refused ? result.errors : [], busy: false, noAnswer: false });
    } catch {
      setStep({ result: null, errors: [], busy: false, noAnswer: true });
    }
  }

  async function apply() {
    if (!step.result || step.busy) return;
    const current = step;
    setStep({ ...current, busy: true });
    let result: CommandResult;
    try {
      // The same payload as the simulation (the same commandId): a retried Apply is the same command.
      bindingIds.send(key);
      result = await client.execute(SET_BINDING, payload, company.id);
    } catch {
      setStep({ ...current, busy: false, noAnswer: true });
      return;
    }
    bindingIds.settle(key, outcomeOf(result), result.approvalId);
    if (result.status === 'refused') {
      setStep({ result: null, errors: result.errors, busy: false, noAnswer: false });
      return;
    }
    if (result.status === 'pending-approval') {
      setStep({ result: null, errors: [], busy: false, noAnswer: false, waiting: result.approvalId ?? '' });
      return;
    }
    onApplied();
  }

  const title = commandLabel?.(SET_BINDING) ?? SET_BINDING;
  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="dialog" aria-describedby={undefined}>
          <Dialog.Title className="dialog-title">
            {title}: {textIn(rule.title, locale, rule.slot)}
          </Dialog.Title>
          <form
            onSubmit={(e) => {
              e.preventDefault();
              void simulate();
            }}
          >
            <label className="field">
              <span className="field-label">{label('slot', t('system.rule'))}</span>
              <input {...NO_AUTOFILL} type="text" value={rule.slot} readOnly />
            </label>
            <label className="field">
              <span className="field-label">{label('provider', t('system.provider'))}</span>
              <select {...NO_AUTOFILL} value={provider} onChange={(e) => edited(() => setProvider(e.target.value))}>
                <option value={BUILT_IN}>{t('system.builtInRule')}</option>
                {rule.providers.map((p) => (
                  <option key={p.name} value={p.name}>
                    {textIn(p.title, locale, p.name)} ({p.name})
                  </option>
                ))}
              </select>
            </label>
            <label className="field">
              <span className="field-label">{label('reason', t('system.reason'))}</span>
              <input {...NO_AUTOFILL} type="text" value={reason} maxLength={maxReason} onChange={(e) => edited(() => setReason(e.target.value))} />
            </label>

            {step.errors.length > 0 && (
              <div className="notice notice-danger" role="alert">
                {step.errors.map((error, i) => (
                  <p key={`${error.code}-${i}`}>{localizeError(error, catalog.messages, locale).message}</p>
                ))}
              </div>
            )}
            {step.result && (
              <p className="notice notice-info" role="status">
                {t('system.ruleSimulated')}
              </p>
            )}
            {step.noAnswer && (
              <p className="notice notice-warning" role="alert">
                {t('system.ruleNoAnswer')}
              </p>
            )}
            {step.waiting !== undefined && <ApprovalNotice approvalId={step.waiting || undefined} />}

            <div className="actions">
              <button type="submit" className="btn" disabled={step.busy}>
                {t('system.simulate')}
              </button>{' '}
              <button type="button" className="btn btn-primary" disabled={step.busy || !step.result} onClick={() => void apply()}>
                {t('system.apply')}
              </button>{' '}
              <Dialog.Close asChild>
                <button type="button" className="btn" disabled={step.busy}>
                  {t('system.cancel')}
                </button>
              </Dialog.Close>
            </div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
