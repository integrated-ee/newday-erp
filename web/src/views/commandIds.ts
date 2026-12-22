import { useState } from 'react';
import type { PlanOutcome } from '../api/plans';
import type { CommandResult, TypedError } from '../contracts/types';
import { newId } from './formValues';

/*
 * Command ids bound to the payload they were sent with (#812, review of #871). The server keeps a command id with the
 * payload it was executed with: a retry of the same payload under the same id is answered as the first was (a commit,
 * or the same approval, policy-engine PE30), while the same id with another payload is refused
 * (`kernel.command-id-reused`), and the same payload under a new id is a second command (a second approval, and once
 * both are approved, a second posting). So every screen that executes:
 *
 * - binds the ids to the payload (without its ids, with its reason) when an execute goes out;
 * - simulates and executes exactly that payload with those ids, and any other payload with new ids;
 * - after an ordinary refusal of a first send, unbinds them: nothing was kept under them, so a corrected retry keeps them
 *   (as before);
 * - after a refusal of a retry (sent again after no answer, or while it waits for approval), keeps them bound: the gateway
 *   refuses a lost right before the kernel looks at the id, so the refusal says nothing of what the first send left on
 *   the server (review 2 of #871);
 * - after `approval.rejected` or `kernel.command-id-reused` (or a plan step `approval.command-already-pending`),
 *   unbinds them for good: they are spent, and the next send takes new ids;
 * - after a commit, unbinds them: the next identical entry is a new one, with new ids;
 * - after a hold for approval, or no answer at all, keeps them bound.
 *
 * Other content after no answer is a second command, so a screen that posts documents first looks every unanswered one
 * up (`lookUpUnanswered`): one that committed is told, and nothing else is sent (reviews 2 and 3 of #871).
 *
 * `key` is any text that is equal exactly when the payloads are: usually `JSON.stringify` of the payload without its
 * ids (and with the reason, when the screen asks for one: a corrected reason alone is a new payload).
 */

/** The refusals after which a command's ids are never sent again. */
export const SPENDING_CODES: ReadonlySet<string> = new Set(['approval.rejected', 'kernel.command-id-reused', 'approval.command-already-pending']);

/** True when the answer spends the ids it was sent with (see SPENDING_CODES). */
export const spendsIds = (errors: readonly TypedError[]) => errors.some((e) => SPENDING_CODES.has(e.code));

/** What became of an execute, for the ids it went out with. */
export type SendOutcome = 'committed' | 'held' | 'refused' | 'spent';

/** The outcome of a command's execute answer. */
export function outcomeOf(result: CommandResult): SendOutcome {
  if (result.status === 'committed') return 'committed';
  if (result.status === 'pending-approval') return 'held';
  return spendsIds(result.errors) ? 'spent' : 'refused';
}

/**
 * The outcome of a plan's execute answer: accepted but not committed is a plan waiting for approval (spec operations-web
 * m3, policy-engine decision 5).
 */
export function planOutcomeOf(outcome: PlanOutcome): SendOutcome {
  if (outcome.succeeded && outcome.committed) return 'committed';
  if (outcome.succeeded) return 'held';
  return spendsIds(outcome.errors) || outcome.steps.some((s) => spendsIds(s.errors)) ? 'spent' : 'refused';
}

interface Binding<T> {
  ids: T;
  /** Held for approval (the approval id, when the answer named one); a held binding waits until a later answer. */
  held: boolean;
  approvalId: string | undefined;
  /** Sent again while bound (a retry after no answer, or while it waits): a refusal of it keeps the binding. */
  again: boolean;
  /** What the first execute sent under the ids, when the screen gave it: what `lookUpUnanswered` simulates. */
  sent: unknown;
  /** Looked up after no answer and not found committed, and other content was accepted since: not looked up again. */
  checked: boolean;
}

/** The ids of one screen's command (or plan): the ones bound to sent payloads, and the working ids for any other. */
export class BoundIds<T> {
  readonly #bound = new Map<string, Binding<T>>();
  readonly #fresh: () => T;
  #working: T;

  constructor(fresh: () => T) {
    this.#fresh = fresh;
    this.#working = fresh();
  }

  /** The ids for a payload: the ones an execute of exactly this payload went out with, else the working ids. */
  for(key: string): T {
    return this.#bound.get(key)?.ids ?? this.#working;
  }

  /**
   * An execute of this payload goes out now: its ids are bound to it, and any other payload gets new ones. `sent` is what
   * goes out (the payload with its ids), for the lookup after no answer; sent again, the binding is marked a retry.
   */
  send(key: string, sent?: unknown): T {
    const bound = this.#bound.get(key);
    if (bound) {
      this.#bound.set(key, { ...bound, again: true });
      return bound.ids;
    }
    const ids = this.#working;
    this.#bound.set(key, { ids, held: false, approvalId: undefined, again: false, sent, checked: false });
    this.#working = this.#fresh();
    return ids;
  }

  /** The server answered the execute of `key`. No answer at all (a network failure) is not an answer: nothing changes. */
  settle(key: string, outcome: SendOutcome, approvalId?: string): void {
    const bound = this.#bound.get(key);
    if (outcome === 'held') {
      if (bound) this.#bound.set(key, { ...bound, held: true, approvalId: approvalId ?? bound.approvalId });
      return;
    }
    if (outcome === 'spent') {
      this.spend(key);
      return;
    }
    if (!bound) return;
    // A refusal of what waits for approval, or of a retry, says nothing of what an earlier send left on the server (the
    // gateway refuses a lost right before the kernel looks at the id): the ids stay bound to the payload.
    if (outcome === 'refused' && (bound.held || bound.again)) return;
    this.#bound.delete(key);
    // An ordinary refusal of a first send keeps nothing under the ids: a corrected retry sends them again, as before.
    if (outcome === 'refused') this.#working = bound.ids;
  }

  /** A simulation or execute of `key` was answered with a refusal that spends its ids: the next send takes new ones. */
  spend(key: string): void {
    if (this.#bound.delete(key)) return;
    this.#working = this.#fresh();
  }

  /** The approvals that, as far as this screen knows, still wait for payloads other than `key` (all, without a key). */
  waitingBesides(key?: string): (string | undefined)[] {
    return [...this.#bound].filter(([k, b]) => b.held && k !== key).map(([, b]) => b.approvalId);
  }

  /** True when the execute of exactly this payload is held for approval. */
  isHeld(key: string): boolean {
    return this.#bound.get(key)?.held === true;
  }

  /** True when an execute of exactly this payload went out and is held or was never answered: sending it is a retry. */
  isBound(key: string): boolean {
    return this.#bound.has(key);
  }

  /**
   * The payloads other than `key` (all, without one) whose execute went out with `sent` and was never answered (no
   * answer, or only refusals of retries), not known to wait for approval and not looked up yet: what `lookUpUnanswered`
   * looks up.
   */
  unanswered(key?: string): { key: string; sent: unknown }[] {
    return [...this.#bound].filter(([k, b]) => k !== key && !b.held && !b.checked && b.sent !== undefined).map(([k, b]) => ({ key: k, sent: b.sent }));
  }

  /** An unanswered payload was looked up and not found committed, and other content was accepted since: not looked up again. */
  check(key: string): void {
    const bound = this.#bound.get(key);
    if (bound) this.#bound.set(key, { ...bound, checked: true });
  }

  /**
   * The screen starts a new entry over this payload (the shop floor after a hold, once an input is touched, review 2 of
   * #871): what was sent stays as it is on the server, and the same payload sent again is a new command with new ids.
   */
  release(key: string): void {
    this.#bound.delete(key);
  }
}

/** A simulation answered as a duplicate carries what the commit under its ids stored: that commit, as its execute answers it. */
export function storedCommit(result: CommandResult): CommandResult {
  return { ...result, status: 'committed', numbers: result.numbers.map((n) => ({ ...n, preview: false })) };
}

/** An earlier send the lookup found committed: its payload's key, and that commit as its execute would have answered it. */
export interface FoundSend {
  key: string;
  result: CommandResult;
}

/** What the lookup of payloads sent without an answer found (`lookUpUnanswered`). */
export type UnansweredLookup =
  /**
   * The server refused a lookup before it reached the kernel, for access, a feature or a check that could not run now
   * (`gatewayStatus`, a 503 `tenant.check-unavailable` among them): what became of that send is unknown, so nothing else
   * is to be sent. The refusal says why.
   */
  | { refused: CommandResult }
  /**
   * `found`: the sends that committed; `mayWait`: the keys of the others, which may still wait for a person's approval, or
   * may have been saved (a 400 that tells nothing).
   */
  | { found: FoundSend[]; mayWait: string[] };

/**
 * Before other content goes out after no answer (reviews 2 and 3 of #871): an unanswered payload may have been committed,
 * and the other content would then be a second document. Every one is simulated under its own ids (`simulate(sent)`),
 * which the server answers from what it keeps under them: a duplicate is a commit (`found`), a rejected approval (or
 * ids used otherwise) spends its ids, and any other answer of the kernel, a refusal by a rule included, means that
 * nothing committed under them, although it may wait for approval (a retry of what waits is simulated as any payload
 * is): `mayWait`. A payload the contract does not take now (a 400 before the kernel, which checks the contract before
 * the id is looked up) may have been taken when it was sent, by the server before an upgrade: it tells nothing either way,
 * so that send may have been saved, or may wait (`mayWait`), and the screen says so with what it sends next. Any other
 * refusal before the kernel (`gatewayStatus`) tells nothing: the lookup stops with it (`refused`), and a lookup that
 * fails throws; either way nothing is to be sent. The found ones are settled once every lookup has answered, so a lookup
 * stopped part way finds them again. The screen tells what it found and what may wait (or may have been saved), and
 * once that is told, or accepted with what it sends next, calls `check` for each that may wait.
 */
export async function lookUpUnanswered<T>(ids: BoundIds<T>, key: string | undefined, simulate: (sent: unknown) => Promise<CommandResult>): Promise<UnansweredLookup> {
  const found: FoundSend[] = [];
  const mayWait: string[] = [];
  for (const earlier of ids.unanswered(key)) {
    const answer = await simulate(earlier.sent);
    if (answer.status === 'refused' && answer.gatewayStatus === 400) mayWait.push(earlier.key);
    else if (answer.status === 'refused' && answer.gatewayStatus !== undefined) return { refused: answer };
    else if (answer.duplicate === true && answer.status !== 'refused') found.push({ key: earlier.key, result: storedCommit(answer) });
    else if (answer.status === 'refused' && spendsIds(answer.errors)) ids.spend(earlier.key);
    else mayWait.push(earlier.key);
  }
  for (const send of found) ids.settle(send.key, 'committed');
  return { found, mayWait };
}

/** A screen's bound ids, kept for as long as the screen is open. */
export function useBoundIds<T>(fresh: () => T): BoundIds<T> {
  const [ids] = useState(() => new BoundIds(fresh));
  return ids;
}

const SESSION = new WeakMap<object, Map<string, BoundIds<unknown>>>();

/**
 * Bound ids kept for as long as `owner` (the session's client) lives, by `scope` (a company and a command): a page left
 * and opened again still sends a held filing's id, so filing the same report again asks about the same approval.
 */
export function sessionBoundIds<T>(owner: object, scope: string, fresh: () => T): BoundIds<T> {
  let scopes = SESSION.get(owner);
  if (!scopes) {
    scopes = new Map();
    SESSION.set(owner, scopes);
  }
  let ids = scopes.get(scope) as BoundIds<T> | undefined;
  if (!ids) {
    ids = new BoundIds(fresh);
    scopes.set(scope, ids as BoundIds<unknown>);
  }
  return ids;
}

/** A command's one id: `commandId`. */
export const oneId = (): string => newId();

/**
 * Ids drawn by name (a plan's id, each step's command id, an id a step creates), each made on first use and the same
 * every time after: a plan built twice from the same input with the same `NamedIds` is the same plan.
 */
export type NamedIds = (name: string) => string;

/** A new set of named ids. */
export function namedIds(): NamedIds {
  const drawn = new Map<string, string>();
  return (name) => {
    let id = drawn.get(name);
    if (id === undefined) {
      id = newId();
      drawn.set(name, id);
    }
    return id;
  };
}

/** Placeholder ids by name, for building the key of a payload without its ids. */
export const placeholderIds: NamedIds = (name) => `#${name}`;

/** An id drawer (`() => string`) over named ids: the n-th call draws the id named n, so the same order gives the same ids. */
export function inOrder(ids: NamedIds): () => string {
  let n = 0;
  return () => ids(String(n++));
}
