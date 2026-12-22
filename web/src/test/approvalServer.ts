import type { CommandPayload } from '../api/client';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { CommandResult } from '../contracts/types';
import { type fakeClient, result } from './fixtures';

type Client = Pick<ReturnType<typeof fakeClient>, 'simulate' | 'execute'>;

/** An approval the stand-in server keeps, by the command id it holds. */
export interface HeldCommand {
  id: string;
  command: string;
  commandId: string;
  /** The payload without its provenance: what the approval is bound to. */
  payload: string;
  status: 'pending' | 'approved' | 'rejected';
  reason: string | undefined;
}

/**
 * Gives `client.simulate` and `client.execute` the server's answers around approvals (#812), as the review of #871
 * measured them on the kernel: a command id is kept with the payload it was executed with (without its provenance); the
 * same id with another payload is refused (`kernel.command-id-reused`) by simulate and execute; a rejected approval
 * refuses its command (`approval.rejected`); while it waits, simulate answers as usual and execute answers the same
 * approval (no duplicate); once approved, execute answers committed, and so does a retry of a committed command, both
 * from what the server keeps: `duplicate`, and a simulation of a committed id too (review 2 of #871). A new id with the
 * same payload is a new command: a second approval.
 *
 * `hold` says which executes a policy rule holds (all, by default); the others commit with `committed`.
 * `failNextExecute` makes the next execute get no answer at all (a network failure before the server got it);
 * `loseNextAnswer` lets the server do it and loses the answer on the way back; `failNextSimulate` fails the next
 * simulation (review 2 of #871).
 */
export function approvalServer(
  client: Client,
  options: {
    hold?: (command: string, payload: CommandPayload) => boolean;
    committed?: (command: string, payload: CommandPayload) => CommandResult;
    simulated?: (command: string, payload: CommandPayload) => CommandResult;
  } = {},
) {
  const approvals = new Map<string, HeldCommand>();
  const done = new Map<string, { payload: string; result: CommandResult }>();
  let failNext = false;
  let loseNext = false;
  let failNextSimulation = false;
  const bare = (payload: CommandPayload) => {
    const { provenance: _omitted, ...rest } = payload as Record<string, unknown>;
    return JSON.stringify(rest);
  };
  const refusal = (payload: CommandPayload, code: string) =>
    result({
      status: 'refused',
      commandId: String(payload.commandId),
      errors: [{ code, message: `Refused: ${code}`, ...(code === 'kernel.command-id-reused' ? { field: 'commandId' } : {}) }],
    });
  const check = (payload: CommandPayload): CommandResult | null => {
    const id = String(payload.commandId);
    const kept = done.get(id);
    if (kept && kept.payload !== bare(payload)) return refusal(payload, 'kernel.command-id-reused');
    const approval = approvals.get(id);
    if (approval && approval.payload !== bare(payload)) return refusal(payload, 'kernel.command-id-reused');
    if (approval?.status === 'rejected') return refusal(payload, 'approval.rejected');
    return null;
  };

  /** What a person's approval committed (the approval runs the command; the result is kept from then on). */
  const approvedCommit = (command: string, payload: CommandPayload) => {
    const id = String(payload.commandId);
    const kept = done.get(id);
    if (kept) return kept.result;
    const committed = options.committed?.(command, payload) ?? result({ status: 'committed', commandId: id });
    done.set(id, { payload: bare(payload), result: committed });
    return committed;
  };
  client.simulate.mockImplementation(async (command, payload) => {
    if (failNextSimulation) {
      failNextSimulation = false;
      throw new TypeError('Failed to fetch');
    }
    const refused = check(payload);
    if (refused) return refused;
    const id = String(payload.commandId);
    const kept = done.get(id)?.result ?? (approvals.get(id)?.status === 'approved' ? approvedCommit(command, payload) : undefined);
    if (kept) return { ...kept, status: 'simulated', duplicate: true, numbers: kept.numbers.map((n) => ({ ...n, preview: true })) };
    return options.simulated?.(command, payload) ?? result({ status: 'simulated', commandId: id });
  });
  const answer = (command: string, payload: CommandPayload): CommandResult => {
    const refused = check(payload);
    if (refused) return refused;
    const id = String(payload.commandId);
    const kept = done.get(id);
    if (kept) return { ...kept.result, duplicate: true };
    const approval = approvals.get(id);
    if (approval?.status === 'approved') return { ...approvedCommit(command, payload), duplicate: true };
    if (approval?.status === 'pending') return result({ status: 'pending-approval', commandId: id, approvalId: approval.id });
    if (!approval && (options.hold?.(command, payload) ?? true)) {
      const held: HeldCommand = {
        id: `approval-${approvals.size + 1}`,
        command,
        commandId: id,
        payload: bare(payload),
        status: 'pending',
        reason: (payload.provenance as { reason?: string } | undefined)?.reason,
      };
      approvals.set(id, held);
      return result({ status: 'pending-approval', commandId: id, approvalId: held.id });
    }
    const committed = options.committed?.(command, payload) ?? result({ status: 'committed', commandId: id });
    done.set(id, { payload: bare(payload), result: committed });
    return committed;
  };
  client.execute.mockImplementation(async (command, payload) => {
    if (failNext) {
      failNext = false;
      throw new TypeError('Failed to fetch');
    }
    const answered = answer(command, payload);
    if (loseNext) {
      loseNext = false;
      throw new TypeError('Failed to fetch');
    }
    return answered;
  });

  // A person's approval runs the command then (the kernel commits it as the approver decides), so what it does is there
  // before anyone sends it again.
  const decide = (status: 'approved' | 'rejected') =>
    approvals.forEach((a) => {
      if (a.status !== 'pending') return;
      a.status = status;
      if (status === 'approved') approvedCommit(a.command, JSON.parse(a.payload) as CommandPayload);
    });
  return {
    approvals,
    approveAll: () => decide('approved'),
    rejectAll: () => decide('rejected'),
    failNextExecute: () => {
      failNext = true;
    },
    loseNextAnswer: () => {
      loseNext = true;
    },
    failNextSimulate: () => {
      failNextSimulation = true;
    },
    /** The command id of each execute, in order. */
    executedIds: () => client.execute.mock.calls.map(([, payload]) => String(payload.commandId)),
    /** The payload of each execute without its command id, in order. */
    executedBodies: () =>
      client.execute.mock.calls.map(([, payload]) => {
        const { commandId: _id, ...rest } = payload as Record<string, unknown>;
        return JSON.stringify(rest);
      }),
    /** What each answered execute was answered with: the approval id, the refusal code or the status. */
    answers: async () =>
      Promise.all(
        client.execute.mock.results.map(async (r) => {
          if (r.type !== 'return') return 'no answer';
          try {
            const answer = (await r.value) as CommandResult;
            return answer.approvalId ?? answer.errors[0]?.code ?? answer.status;
          } catch {
            return 'no answer';
          }
        }),
      ),
  };
}

/** A plan approval the stand-in plan server keeps, by plan id. */
interface HeldPlan {
  id: string;
  /** The plan's steps without their provenance: what the approval is bound to. */
  steps: string;
  status: 'pending' | 'approved' | 'rejected';
}

/**
 * A stand-in for the server's plan routes around approvals (#812; PlanPolicy, policy-engine decision 10): every executed
 * plan is held for approval; a retry of a waiting plan (the same plan id and commands) is answered with the same
 * approval, by simulate as a plan that passes; a rejected plan is refused (`approval.rejected`); the plan id with other
 * commands is a reused id (`kernel.command-id-reused`); an approved plan sent again with the same commands is answered
 * as committed. `failNextExecute` makes the next execute get no answer.
 */
export function planServer() {
  const approvals = new Map<string, HeldPlan>();
  let failNext = false;
  const bare = (plan: PlanBody) => JSON.stringify(plan.steps.map((s) => ({ command: s.command, input: { ...s.input, provenance: undefined } })));
  const outcome = (plan: PlanBody, fields: Partial<PlanOutcome>): PlanOutcome => ({
    succeeded: true,
    committed: false,
    steps: plan.steps.map((s) => ({ command: s.command, commandId: String(s.input.commandId), succeeded: true, journalLines: [], errors: [], warnings: [] })),
    errors: [],
    warnings: [],
    ...fields,
  });
  const refused = (plan: PlanBody, code: string) => outcome(plan, { succeeded: false, errors: [{ code, message: `Refused: ${code}` }] });
  const decide = (mode: 'simulate' | 'execute', plan: PlanBody): PlanOutcome => {
    const existing = approvals.get(plan.planId);
    if (existing) {
      if (existing.steps !== bare(plan)) return refused(plan, 'kernel.command-id-reused');
      if (existing.status === 'rejected') return refused(plan, 'approval.rejected');
      if (existing.status === 'approved') return outcome(plan, { committed: mode === 'execute' });
      return outcome(plan, mode === 'execute' ? { approvalId: existing.id } : {});
    }
    if (mode === 'simulate') return outcome(plan, {});
    const approval: HeldPlan = { id: `approval-${approvals.size + 1}`, steps: bare(plan), status: 'pending' };
    approvals.set(plan.planId, approval);
    return outcome(plan, { approvalId: approval.id });
  };
  const plans = {
    simulatePlan: vi.fn(async (plan: PlanBody, _companyId: string) => decide('simulate', plan)),
    executePlan: vi.fn(async (plan: PlanBody, _companyId: string) => {
      if (failNext) {
        failNext = false;
        throw new TypeError('Failed to fetch');
      }
      return decide('execute', plan);
    }),
  } satisfies PlanClient;
  const decideAll = (status: 'approved' | 'rejected') => approvals.forEach((a) => a.status === 'pending' && (a.status = status));
  return {
    plans,
    approvals,
    approveAll: () => decideAll('approved'),
    rejectAll: () => decideAll('rejected'),
    failNextExecute: () => {
      failNext = true;
    },
    /** What each execute was answered with (null: no answer). */
    answers: async () =>
      Promise.all(
        plans.executePlan.mock.results.map(async (r) => {
          try {
            return r.type === 'return' ? ((await r.value) as PlanOutcome) : null;
          } catch {
            return null;
          }
        }),
      ),
  };
}
