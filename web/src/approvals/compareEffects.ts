/*
 * When the effect differs (spec docs/specs/approval-review-card.md, "When the effect differs", RV48, RV49; #116): the
 * comparison of what the card showed with what a new simulation answers. Pure: two answers in, what changed out.
 *
 * What the person saw is what is approved, so a doubt always goes one way: unless a text differs only in a number that was
 * drawn again, or is made from that number, the effects differ, and the person looks once more.
 */
import { isNumber, numberText, type Kept } from '../api/exactJson';
import type { components } from '../api/generated/results';

type Step = Kept<components['schemas']['CommandResult']['steps'][number]>;
type Entry = Step['journalEntries'][number];
type Event = Step['events'][number];

/**
 * One step of a simulation's answer, as the server writes it (`steps[]` of the CommandResult), typed from the generated
 * contract. A line is read with the members it has; the warnings and errors are read by `adaptError`, as every other answer's.
 */
export interface EffectStep extends Omit<Step, 'journalEntries' | 'warnings' | 'errors'> {
  journalEntries: (Omit<Entry, 'lines'> & { lines: Partial<Entry['lines'][number]>[] })[];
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

/** A place in an answer as steps to walk: `['steps', 1, 'events', 0, 'data', 'dueDate']`. */
export type Place = readonly (string | number)[];

/** An {@link EffectChange} with its place in each of the two answers; null in the one where it is missing. */
export type EffectDifference = { before: unknown; after: unknown } & ({ was: Place; is: Place } | { was: Place; is: null } | { was: null; is: Place });

/** What changed between the effect that was shown and a new one, in the answer's order; empty exactly when they are the same. */
export function effectChanges(shown: readonly EffectStep[], now: readonly EffectStep[]): EffectChange[] {
  return compareEffects(shown, now).map(({ was, is, before, after }) => ({ path: pathOf(is ?? was), before, after }));
}

/** True when the two effects are the same but for the numbers they drew. */
export function sameEffect(shown: readonly EffectStep[], now: readonly EffectStep[]): boolean {
  return compareEffects(shown, now).length === 0;
}

const pathOf = (at: Place): string => at.reduce<string>((path, part) => (typeof part === 'number' ? `${path}[${part}]` : path ? `${path}.${part}` : part), '');

/** As {@link effectChanges}, with the places by which the card looks up the labels. */
export function compareEffects(shown: readonly EffectStep[], now: readonly EffectStep[]): EffectDifference[] {
  // A command has the same id in both answers (decision 15); where it has not, the same command in the same place.
  const steps = align(shown.length, now.length, (i, j) => (shown[i]!.commandId === now[j]!.commandId ? 0 : shown[i]!.command === now[j]!.command ? CHANGED : null));

  // A drawn number is known by where it was drawn: the n-th of the same step. Its value alone says nothing: the SI-1 that
  // was drawn before may be somebody else's invoice now.
  const [drawnBefore, drawnNow] = [new DrawnNumbers(shown, 'before'), new DrawnNumbers(now, 'now')];
  steps.forEach(([i, j], step) => {
    if (i === null || j === null) return;
    const [before, after] = [shown[i]!.numbers, now[j]!.numbers];
    align(before.length, after.length, (k, l) => (before[k]!.series === after[l]!.series ? 0 : CHANGED)).forEach(([k, l], place) => {
      if (k === null || l === null) return;
      const moved = before[k]!.value !== after[l]!.value;
      drawnBefore.name(i, k, `${step}.${place}`, moved);
      drawnNow.name(j, l, `${step}.${place}`, moved);
    });
  });

  const found: EffectDifference[] = [];
  for (const [i, j] of steps) {
    const before = i === null ? undefined : read(shown[i], STEP, drawnBefore, i);
    const after = j === null ? undefined : read(now[j], STEP, drawnNow, j);
    compare(before, after, ['steps', i ?? 0], ['steps', j ?? 0], found);
  }
  return found;
}

/**
 * The number of the document that the payment reference in this event is made from (RVA45): that of an open item, by the
 * scheme of references that the company has set. Null for every other event, and when there is no reference.
 */
function referenceMadeFrom({ type, data }: Event): string | null {
  if (type !== 'payments.item-opened' || typeof data !== 'object' || data === null) return null;
  const { documentNo, paymentReference } = data as Record<string, unknown>;
  return typeof documentNo === 'string' && typeof paymentReference === 'string' ? documentNo : null;
}

/** True when the effect has a payment reference made from a number that it draws, so that both may be other ones (T60). */
export function drawsReference(steps: readonly EffectStep[]): boolean {
  const drawn = new Set<string | null>(steps.flatMap((step) => step.numbers.map((number) => number.value)));
  return steps.some((step) => step.events.some((event) => drawn.has(referenceMadeFrom(event))));
}

/* ---------- Where a drawn number is replaced ---------- */

/**
 * A part of the key of a stream or a record as the text it stands for. A key has no slash, so the document 2026/7 is
 * `2026%2F7` there.
 */
export function inKey(part: string): string {
  try {
    return decodeURIComponent(part);
  } catch {
    return part;
  }
}

/** How a value is read: whether its text may hold a drawn number, and how the members below it are read. A list is read as its items are. */
interface Shape {
  numbered?: boolean;
  /** The text is the key of a stream or a record: parts with a colon between them. */
  key?: boolean;
  /** The document number that the text is made from (RVA45): another text is no change when that is a drawn number and another one now. */
  madeFrom?: string;
  member?: (name: string) => Shape;
  /** How each item of a list is read, by what it says of itself. */
  item?: (raw: unknown) => Shape;
  /** The only members that are compared. */
  only?: readonly string[];
}

const AS_WRITTEN: Shape = {};

/** A field that holds a document number, by its name; `accountNo` holds an account (RVA21). */
const holdsNumber = (name: string) => /^(no|number)$|No$/.test(name) && !/account/i.test(name);

/** An argument of a warning or an error that holds an account, an amount, a quantity, a date or a count, by its name (RVA26). */
const HOLDS_VALUE = /account|amount|quantity|balance|price|cost|rate|date|version|count|total|line/i;

const DATA: Shape = { member: (name) => (holdsNumber(name) ? NUMBERED : DATA) };
const NUMBERED: Shape = { ...DATA, numbered: true };
const KEY: Shape = { key: true };

/** The members named here as given, every other one as {@link DATA}. */
const withMembers = (members: Readonly<Record<string, Shape>>): Shape => ({ member: (name) => (Object.hasOwn(members, name) ? members[name]! : DATA.member!(name)) });

const PROBLEM = withMembers({
  message: NUMBERED,
  suggestion: withMembers({ reason: NUMBERED }),
  args: { member: (name) => (HOLDS_VALUE.test(name) ? AS_WRITTEN : NUMBERED) },
});

const EVENT = { stream: KEY };

const STEP = withMembers({
  events: {
    item: (event) => {
      const madeFrom = referenceMadeFrom(event as Event);
      return withMembers(madeFrom === null ? EVENT : { ...EVENT, data: withMembers({ paymentReference: { madeFrom } }) });
    },
  },
  records: withMembers({ record: KEY }),
  journalEntries: withMembers({ description: NUMBERED, lines: withMembers({ description: NUMBERED }) }),
  numbers: { only: ['series'], member: () => AS_WRITTEN },
  warnings: PROBLEM,
  errors: PROBLEM,
});

const LETTER_OR_DIGIT = '[\\p{L}\\p{N}\\p{M}]';

/** What stays as written though it holds a drawn number: a UUID, a date, a time, an amount with decimals or in groups of thousands. */
const KEPT = [
  '[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}',
  '(?<!\\d)\\d{4}-\\d{2}-\\d{2}(?!\\d)',
  '(?<!\\d)\\d{2}:\\d{2}:\\d{2}(?!\\d)',
  `(?<!${LETTER_OR_DIGIT})\\d{1,3}(?:[ \\u00a0\\u202f]\\d{3})+(?!\\d)`,
  `(?<!${LETTER_OR_DIGIT})\\d+(?:[.,]\\d+)+`,
].join('|');

/** A text in parts: a string as it is written, a list for a drawn number. */
type Parts = (string | [string])[];

/** The numbers one answer drew, each with a name in place of its value. */
class DrawnNumbers {
  private readonly names: string[][];
  /** The names of the numbers that are other ones in the other answer. */
  private readonly moved = new Set<string>();
  private readonly find: RegExp | null;

  constructor(
    private readonly steps: readonly EffectStep[],
    answer: string,
  ) {
    // Until it gets the name of the number in the same place of the other answer, a number is like none there.
    this.names = steps.map((step, i) => step.numbers.map((_, k) => `${answer} ${i}.${k}`));
    const values = [...new Set(steps.flatMap((step) => step.numbers.map((number) => number.value)))].filter((value) => value !== '');
    const longestFirst = values.sort((a, b) => b.length - a.length).map((value) => value.replace(/[\\^$.*+?()[\]{}|/]/g, '\\$&'));
    this.find = values.length > 0 ? new RegExp(`(?:${KEPT})|(?<!${LETTER_OR_DIGIT})(${longestFirst.join('|')})(?!${LETTER_OR_DIGIT})`, 'gu') : null;
  }

  name(step: number, place: number, name: string, moved: boolean): void {
    this.names[step]![place] = name;
    if (moved) this.moved.add(name);
  }

  /** The text with the name of each drawn number that is a whole token of it, as read in `step`: that step's own numbers go first. */
  partsOf(text: string, step: number): Parts {
    const parts: Parts = [];
    let from = 0;
    for (const match of this.find ? text.matchAll(this.find) : []) {
      if (match[1] === undefined) continue;
      parts.push(text.slice(from, match.index), [this.nameOf(match[1], step)!]);
      from = match.index + match[1].length;
    }
    return [...parts, text.slice(from)];
  }

  /** The name of the number that `text` is, as read in `step`; null when it is no drawn number, or the same one in the other answer. */
  movedNumber(text: string, step: number): string | null {
    const name = this.nameOf(text, step);
    return name !== null && this.moved.has(name) ? name : null;
  }

  private nameOf(value: string, step: number): string | null {
    for (const i of [step, ...this.steps.keys()]) {
      const place = this.steps[i]!.numbers.findIndex((number) => number.value === value);
      if (place >= 0) return this.names[i]![place]!;
    }
    return null;
  }
}

/* ---------- Reading and comparing ---------- */

/** A value of an answer, ready to compare. */
interface Node {
  raw: unknown;
  /** Equal for two values exactly when they are the same but for the numbers that were drawn. */
  key: string;
  members?: ReadonlyMap<string, Node>;
  items?: readonly Node[];
}

/** A value of `step` in the answer that drew these numbers. */
function read(raw: unknown, shape: Shape, drawn: DrawnNumbers, step: number): Node {
  if (isNumber(raw)) return { raw, key: numberKey(numberText(raw)) };
  if (Array.isArray(raw)) {
    const items = raw.map((item) => read(item, shape.item?.(item) ?? shape, drawn, step));
    return { raw, key: `[${items.map((item) => item.key).join(',')}]`, items };
  }
  if (typeof raw === 'object' && raw !== null) {
    const members = new Map<string, Node>();
    for (const [name, value] of Object.entries(raw)) {
      if (value !== undefined && (!shape.only || shape.only.includes(name))) members.set(name, read(value, shape.member?.(name) ?? AS_WRITTEN, drawn, step));
    }
    const keys = [...members].map(([name, node]) => `${JSON.stringify(name)}:${node.key}`).sort();
    return { raw, key: `{${keys.join(',')}}`, members };
  }
  if (typeof raw !== 'string') return { raw, key: JSON.stringify(raw) };
  const madeFrom = shape.madeFrom === undefined ? null : drawn.movedNumber(shape.madeFrom, step);
  if (madeFrom !== null) return { raw, key: `made from ${madeFrom}` };
  if (shape.key) {
    // A part is read as the text it stands for only to find a number in it; without one it is compared as it is written.
    const parts = raw.split(':').map((part) => {
      const found = drawn.partsOf(inKey(part), step);
      return found.length > 1 ? found : part;
    });
    return { raw, key: JSON.stringify(parts) };
  }
  return { raw, key: JSON.stringify(shape.numbered ? drawn.partsOf(raw, step) : raw) };
}

/** The value of a number whatever way it is written: `1200`, `1200.00` and `1.2e3` are one. */
function numberKey(text: string): string {
  const [, sign = '', whole = '', fraction = '', exponent = '0'] = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(text) ?? [];
  const digits = (whole + fraction).replace(/^0+/, '');
  const short = digits.replace(/0+$/, '');
  return short === '' ? '0' : `${sign}${short}e${Number(exponent) - fraction.length + digits.length - short.length}`;
}

/** Adds what differs between the two, each at its own place: a member or an item that only one side has, or a value. */
function compare(before: Node | undefined, now: Node | undefined, was: Place, is: Place, found: EffectDifference[]): void {
  if (before?.key === now?.key) return;
  if (!now) found.push({ was, is: null, before: before!.raw, after: undefined });
  else if (!before) found.push({ was: null, is, before: undefined, after: now.raw });
  else if (before.members && now.members) {
    for (const name of new Set([...now.members.keys(), ...before.members.keys()])) {
      compare(before.members.get(name), now.members.get(name), [...was, name], [...is, name], found);
    }
  } else if (before.items && now.items) {
    const [old, current] = [before.items, now.items];
    for (const [i, j] of align(old.length, current.length, (k, l) => costOfChange(old[k]!, current[l]!))) {
      compare(i === null ? undefined : old[i], j === null ? undefined : current[j], [...was, i ?? 0], [...is, j ?? 0], found);
    }
  } else found.push({ was, is, before: before.raw, after: now.raw });
}

/* ---------- Which items of two lists belong together ---------- */

/** What it costs to leave an item without a partner; to leave out two is dearer than any change. */
const LEFT_OUT = 0.5;
const CHANGED = 0.9;

/** With more pairs than this to weigh, two lists are compared place by place. */
const MOST_PAIRS = 250_000;

/** 0 for the same, more for a greater change; null for two objects with less than half in common: one is gone, the other was added. */
function costOfChange(before: Node, now: Node): number | null {
  const differs = difference(before, now);
  if (differs === 0) return 0;
  return before.members && now.members && differs > 0.5 ? null : LEFT_OUT + (CHANGED - LEFT_OUT) * differs;
}

/** What does not make two objects alike when both have it. */
const TELLS_NOTHING = new Set(['null', 'true', 'false', '""', '[""]', '[]', '{}']);

/** The part of two values that differs, from 0 to 1; of two objects, the average of their members. */
function difference(before: Node | undefined, now: Node | undefined): number {
  if (before?.key === now?.key) return 0;
  if (!before?.members || !now?.members) return 1;
  let [members, differs] = [0, 0];
  for (const name of new Set([...before.members.keys(), ...now.members.keys()])) {
    const [old, current] = [before.members.get(name), now.members.get(name)];
    if (old?.key === current?.key && TELLS_NOTHING.has(old!.key)) continue;
    members++;
    differs += difference(old, current);
  }
  return differs / members;
}

/**
 * Pairs the items of two lists in their order at the least cost (an edit distance): `[i, j]` for a pair, null on the side
 * where one is missing. `cost` is 0 for the same item, below 1 for one that changed, null for two that are never one.
 */
function align(before: number, now: number, cost: (i: number, j: number) => number | null): [number | null, number | null][] {
  let start = 0;
  while (start < before && start < now && cost(start, start) === 0) start++;
  let end = 0;
  while (end < before - start && end < now - start && cost(before - 1 - end, now - 1 - end) === 0) end++;

  const pairs: [number | null, number | null][] = Array.from({ length: start }, (_, k) => [k, k]);
  const [rows, columns] = [before - start - end, now - start - end];
  if (rows * columns > MOST_PAIRS) {
    for (let k = 0; k < Math.max(rows, columns); k++) pairs.push([k < rows ? start + k : null, k < columns ? start + k : null]);
  } else {
    // least[i][j]: the least cost of the items from i and from j on.
    const least = Array.from({ length: rows + 1 }, () => new Float64Array(columns + 1));
    const paired = (i: number, j: number) => {
      const own = i < rows && j < columns ? cost(start + i, start + j) : null;
      return own === null ? Infinity : own + least[i + 1]![j + 1]!;
    };
    const gone = (i: number, j: number) => (i < rows ? LEFT_OUT + least[i + 1]![j]! : Infinity);
    const added = (i: number, j: number) => (j < columns ? LEFT_OUT + least[i]![j + 1]! : Infinity);
    for (let i = rows; i >= 0; i--) {
      for (let j = columns; j >= 0; j--) {
        if (i < rows || j < columns) least[i]![j] = Math.min(paired(i, j), gone(i, j), added(i, j));
      }
    }
    for (let [i, j] = [0, 0]; i < rows || j < columns; ) {
      if (paired(i, j) === least[i]![j]) pairs.push([start + i++, start + j++]);
      else if (gone(i, j) === least[i]![j]) pairs.push([start + i++, null]);
      else pairs.push([null, start + j++]);
    }
  }
  for (let k = end; k > 0; k--) pairs.push([before - k, now - k]);
  return pairs;
}
