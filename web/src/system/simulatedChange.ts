import { useState } from 'react';
import type { CommandResult, TypedError } from '../contracts/types';
import { useSession } from '../shell/session';
import { oneId, outcomeOf, spendsIds, useBoundIds } from '../views/commandIds';

/*
 * The life of a small form on Setup → System and modules that changes one setting (the decision rules, #549; the second
 * person, #1107): it simulates first and commits the same payload with the same command id; the server stays the judge.
 */

/** `waiting`: the approval id of an Apply a policy rule held for a person's approval (#812); nothing changed yet. */
interface Step {
  result: CommandResult | null;
  errors: TypedError[];
  busy: boolean;
  noAnswer: boolean;
  waiting?: string;
}

const NOTHING: Step = { result: null, errors: [], busy: false, noAnswer: false };

/** `body` is the form as it is now, without the command id; `onApplied` follows a commit. */
export function useSimulatedChange(command: string, body: Record<string, unknown>, onApplied: () => void) {
  const { client, company } = useSession();
  // The command id is bound to the payload an Apply went out with (#812, commandIds.ts): applying the same change again
  // while it waits for approval asks about the same approval; any other payload has its own id.
  const ids = useBoundIds(oneId);
  const [step, setStep] = useState<Step>(NOTHING);
  const key = JSON.stringify(body);
  const payload = { commandId: ids.for(key), ...body };

  /** A changed form is another payload, with its own command id, and the preview no longer holds. */
  function edited(update: () => void) {
    update();
    setStep(NOTHING);
  }

  async function simulate() {
    setStep({ ...NOTHING, busy: true });
    try {
      const result = await client.simulate(command, payload, company.id);
      const refused = result.status === 'refused';
      // A rejected approval, or an id the server keeps for another payload: the next preview takes a new id.
      if (refused && spendsIds(result.errors)) ids.spend(key);
      setStep({ ...NOTHING, result: refused ? null : result, errors: refused ? result.errors : [] });
    } catch {
      setStep({ ...NOTHING, noAnswer: true });
    }
  }

  async function apply() {
    if (!step.result || step.busy) return;
    const current = step;
    setStep({ ...current, busy: true });
    let result: CommandResult;
    try {
      // The same payload as the simulation (the same commandId): a retried Apply is the same command.
      ids.send(key);
      result = await client.execute(command, payload, company.id);
    } catch {
      setStep({ ...current, busy: false, noAnswer: true });
      return;
    }
    ids.settle(key, outcomeOf(result), result.approvalId);
    if (result.status === 'refused') {
      setStep({ ...NOTHING, errors: result.errors });
      return;
    }
    if (result.status === 'pending-approval') {
      setStep({ ...NOTHING, waiting: result.approvalId ?? '' });
      return;
    }
    onApplied();
  }

  return { step, edited, simulate, apply };
}
