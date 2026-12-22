import type { JournalLine, TypedError } from '../contracts/types';

// Plans from the web (spec operations-web "Each (one plan from a list)", OW55, OW56): one body, simulated at
// POST /simulate and, unchanged, executed at POST /plans. The server's PlanRequest: `{ planId, steps: [{ command, input }] }`,
// each step's `input` exactly as the command's own schema, its `commandId` included.

/** A plan as the web sends it. */
export interface PlanBody {
  planId: string;
  steps: { command: string; input: Record<string, unknown> }[];
}

/** One step of a plan's result: the command id it ran under, whether it was accepted, its journal lines and errors. */
export interface PlanStepOutcome {
  /** The step's contract name (a follow-up's own command), so its warnings can be named by the command's label. */
  command: string;
  commandId: string;
  succeeded: boolean;
  journalLines: JournalLine[];
  errors: TypedError[];
  /** The step's warnings, in order; empty when none (spec command-warnings section 9). */
  warnings: TypedError[];
}

/** What simulating or executing a plan produced (the server's CommandResult, or a refusal of the whole plan). */
export interface PlanOutcome {
  /** Every step was accepted (and nothing refused the plan as a whole). */
  succeeded: boolean;
  committed: boolean;
  /** One per step that ran, follow-up commands of reactors included. */
  steps: PlanStepOutcome[];
  /** Every error, in order (a refusal of the whole plan has no steps, only errors). */
  errors: TypedError[];
  /** Every warning: the body's top-level list, else every step's in step order. */
  warnings: TypedError[];
  /** The approval a plan held for a person's approval waits for (#812): accepted, not committed. */
  approvalId?: string;
}

/** What the record view asks the server about plans. `HttpApiClient` implements it next to `ApiClient`. */
export interface PlanClient {
  /** POST /simulate with the company header: the plan as a dry run; writes nothing. */
  simulatePlan(plan: PlanBody, companyId: string): Promise<PlanOutcome>;
  /** POST /plans with the company header: the same body, committed together or not at all. */
  executePlan(plan: PlanBody, companyId: string): Promise<PlanOutcome>;
}

/** True when the client also runs plans (`HttpApiClient` does; a test double may not). */
export function isPlanClient(client: unknown): client is PlanClient {
  const c = client as Partial<PlanClient> | null;
  return typeof c?.simulatePlan === 'function' && typeof c.executePlan === 'function';
}
