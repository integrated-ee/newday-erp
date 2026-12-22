import type { EffectStep } from '../approvals/compareEffects';
import type { CommandResult } from '../contracts/types';
import type { components } from './generated/reads';

/**
 * A request that a policy holds for a person (`GET /approvals/{approvalId}`, spec docs/specs/approval-review-card.md, A1),
 * typed from the generated contract. Its `input`s are read with {@link parseJsonKept}: numbers are numbers, with their digits.
 */
export type Approval = components['schemas']['ApprovalResponse'];

/** One stored command of a request, or one that runs along with them. */
export type StoredCommand = Approval['steps'][number] | NonNullable<Approval['followUps']>[number];

/** What a simulation of `approval.approve` answers: the result as every command has it, and its steps as the server wrote them. */
export interface SimulatedApproval {
  result: CommandResult;
  /** Empty when the answer is a refusal. */
  steps: EffectStep[];
}

/** The reads the approval card needs beside the client's `execute`; a client without them has no card. */
export interface ApprovalsClient {
  /** Null when there is no such request in this company (404), whatever the id looks like. */
  getApproval(approvalId: string, companyId: string, signal?: AbortSignal): Promise<Approval | null>;
  /** Simulates `approval.approve` under `commandId`, the id the approval itself is then sent with (decision 15). */
  simulateApproval(approval: { approvalId: string; commandId: string }, companyId: string, signal?: AbortSignal): Promise<SimulatedApproval>;
}

export const isApprovalsClient = (client: unknown): client is ApprovalsClient =>
  typeof client === 'object' && client !== null && 'getApproval' in client && 'simulateApproval' in client;
