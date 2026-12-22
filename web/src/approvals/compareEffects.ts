/*
 * When the effect differs (spec docs/specs/approval-review-card.md, "When the effect differs", RV48, RV49; #116): the
 * comparison of what the card showed with what a new simulation answers. Pure: two answers in, what changed out.
 */

/** One step of a simulation's answer, as the server writes it (`steps[]` of the CommandResult). */
export interface EffectStep {
  command: string;
  commandId: string;
  succeeded: boolean;
  events: { stream: string; type: string; data: unknown }[];
  records: { record: string; version: number; data: unknown }[];
  journalEntries: { postingDate: string; documentNo: string | null; description: string | null; currency: string; lines: Record<string, unknown>[] }[];
  numbers: { series: string; sequence: number; value: string }[];
  warnings: Record<string, unknown>[];
  errors: Record<string, unknown>[];
}

/**
 * One row of the table under T26: a value that changed, or a step, event, record, journal line or warning that was added or
 * is gone. `path` names it as in the answer, e.g. `steps[1].events[0].data.dueDate`: the place in the new answer, or in the
 * old one for what is gone. `before` and `after` are the values as the server wrote them; undefined on the side where it is
 * missing.
 */
export interface EffectChange {
  path: string;
  before: unknown;
  after: unknown;
}

/** What changed between the effect that was shown and a new one, in the answer's order; empty exactly when they are the same. */
export function effectChanges(_shown: readonly EffectStep[], _now: readonly EffectStep[]): EffectChange[] {
  throw new Error('Stub (#116, A2).');
}

/** True when the two effects are the same but for the numbers they drew. */
export function sameEffect(_shown: readonly EffectStep[], _now: readonly EffectStep[]): boolean {
  throw new Error('Stub (#116, A2).');
}
