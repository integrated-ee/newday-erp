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
 * - after an ordinary refusal, unbinds them: nothing was kept under them, so a corrected retry keeps them (as before);
 * - after `approval.rejected` or `kernel.command-id-reused` (or a plan step `approval.command-already-pending`),
 *   unbinds them for good: they are spent, and the next send takes new ids;
 * - after a commit, unbinds them: the next identical entry is a new one, with new ids;
 * - after a hold for approval, or no answer at all, keeps them bound.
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

  /** An execute of this payload goes out now: its ids are bound to it, and any other payload gets new ones. */
  send(key: string): T {
    const bound = this.#bound.get(key);
    if (bound) return bound.ids;
    const ids = this.#working;
    this.#bound.set(key, { ids, held: false, approvalId: undefined });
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
    this.#bound.delete(key);
    // An ordinary refusal keeps nothing under the ids: a corrected retry sends them again, as before (never ids a hold
    // tied to an approval).
    if (outcome === 'refused' && !bound.held) this.#working = bound.ids;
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
