/**
 * Characters that cannot be seen, or that turn the direction of a text: every one that Unicode lets a program ignore when it
 * has nothing to draw (zero-width spaces and joiners, the soft hyphen, fillers, variation selectors, tags) and every mark of
 * direction.
 */
const UNSEEN = /[\p{Default_Ignorable_Code_Point}\p{Bidi_Control}]/gu;

/**
 * A text from outside with a code, such as `[U+202E]`, in place of each character that would hide or turn what is written
 * (docs/specs/approval-review-card.md, decision 8 and RVA41).
 */
export const visible = (text: string): string => text.replace(UNSEEN, (c) => `[U+${c.codePointAt(0)!.toString(16).toUpperCase().padStart(4, '0')}]`);
