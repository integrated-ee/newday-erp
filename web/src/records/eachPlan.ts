import type { Locale, RecordActionEach } from '../contracts/types';
import { interpolate } from '../i18n';
import { MESSAGES } from '../i18n/messages';
import type { PlanBody } from '../api/plans';

// A record action with `each` (spec operations-web "Each (one plan from a list)", OW55-OW58): one plan of one command per
// row of a list, in the list's order. Pure: the rows, the asked values, the plan limit and the id source come in.

/** What `buildEachPlan` decided: nothing to do, more rows than one plan may have, or the plan. */
export type EachOutcome = { kind: 'nothing' } | { kind: 'too-many'; count: number; max: number } | { kind: 'plan'; plan: PlanBody };

export interface EachPlanArgs {
  /** The command every step runs, e.g. `standard-cost.activate`. */
  command: string;
  each: RecordActionEach;
  /** The record the action is on: `$self` is its id; a field name is its value. */
  record: { id: string; values: Record<string, unknown> };
  /** Every row of `each.query`, in the list's order. */
  rows: readonly Record<string, unknown>[];
  /** The values of `each.asked`, from the small form (e.g. postingDate). */
  asked: Record<string, unknown>;
  /** `limits.planMaxSteps` of the UI metadata: the running kernel's plan limit, never a number of the web's own. */
  maxSteps: number;
  /** A new UUID per call: the plan id and every step's command id. */
  newId: () => string;
  /** ISO date for a `$today` source. */
  today?: string;
}

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);
const isEmpty = (v: unknown) => v === null || v === undefined || v === '';
/** A reference `{ id, label }` goes out as its id, as the command's schema takes it. */
const plain = (v: unknown) => (isObject(v) && typeof v.id === 'string' ? v.id : v);

/**
 * The value of one prefill source for a row: `$row.<member>` the row's member, `$self` the record id, `$today` today,
 * `=text` the literal text, any other name the record's value of that field (as `prefillFor`).
 */
function sourceValue(source: string, row: Record<string, unknown>, record: EachPlanArgs['record'], today: string | undefined): unknown {
  if (source.startsWith('$row.')) return plain(row[source.slice('$row.'.length)]);
  if (source === '$self') return record.id;
  if (source === '$today') return today;
  if (source.startsWith('=')) return source.slice(1);
  return plain(record.values[source]);
}

/**
 * One plan of one `command` step per row (OW55): a new plan id, a new command id in each step's input, the step's input
 * from `each.rowPrefill` and the asked values (an asked value wins over a prefill of the same field). No row: nothing
 * (OW57). More rows than `maxSteps`: too many, and nothing is built (OW58).
 */
export function buildEachPlan(args: EachPlanArgs): EachOutcome {
  const { command, each, record, rows, asked, maxSteps, newId, today } = args;
  if (rows.length === 0) return { kind: 'nothing' };
  if (rows.length > maxSteps) return { kind: 'too-many', count: rows.length, max: maxSteps };
  const planId = newId();
  const steps = rows.map((row) => {
    const input: Record<string, unknown> = { commandId: newId() };
    for (const [field, source] of Object.entries(each.rowPrefill)) {
      const value = sourceValue(source, row, record, today);
      if (!isEmpty(value)) input[field] = value;
    }
    for (const name of each.asked) {
      const value = plain(asked[name]);
      if (!isEmpty(value)) input[name] = value;
    }
    return { command, input };
  });
  return { kind: 'plan', plan: { planId, steps } };
}

/** The en/et text of an outcome that sends nothing: "Nothing to activate." (OW57) or the cap message (OW58). */
export function eachMessage(outcome: Exclude<EachOutcome, { kind: 'plan' }>, locale: Locale): string {
  const messages = MESSAGES[locale];
  return outcome.kind === 'nothing' ? messages['each.nothing'] : interpolate(messages['each.tooMany'], { max: outcome.max, count: outcome.count });
}

/**
 * The key a person reads for a row (its item, OW55, OW56): the member the first `$row.` source names, else the row id.
 */
export function eachRowKey(each: RecordActionEach, row: Record<string, unknown>): string {
  const source = Object.values(each.rowPrefill).find((s) => s.startsWith('$row.'));
  const value = source ? plain(row[source.slice('$row.'.length)]) : row.id;
  return isEmpty(value) ? '' : String(value);
}
