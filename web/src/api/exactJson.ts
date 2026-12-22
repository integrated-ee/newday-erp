/*
 * A server answer read without losing the type of a value or a digit of a number (spec docs/specs/approval-review-card.md,
 * "When the effect differs"; #116). `parseJsonExact` keeps every number as text, so `1200` and `"1200"` look alike; here a
 * number stays a number, and one that JavaScript would write differently keeps the text the server wrote.
 */

/** A number as the server wrote it, where JavaScript would lose something of it: `124.00`, `0.0000001`, a very long one. */
export class ExactNumber {
  constructor(readonly text: string) {}

  toString(): string {
    return this.text;
  }
}

export const isNumber = (value: unknown): value is number | ExactNumber => typeof value === 'number' || value instanceof ExactNumber;

/** The digits of a number as written, `124.00` or `0`. */
export const numberText = (value: number | ExactNumber): string => String(value);

/** `JSON.parse`, with each number that would not be written back the same as an {@link ExactNumber}; an empty text is null. */
export function parseJsonKept(text: string): unknown {
  if (text.trim() === '') return null;
  const reviver = (_key: string, value: unknown, context?: { source?: string }) =>
    typeof value === 'number' && context?.source !== undefined && context.source !== String(value) ? new ExactNumber(context.source) : value;
  return JSON.parse(text, reviver as (key: string, value: unknown) => unknown);
}
