import { foldText } from '../shell/paletteSearch';

/** A text as pickers compare it: trimmed, lower case, without accents, and with one kind of apostrophe. */
export const foldTyped = (text: string) => foldText(text.trim()).replaceAll('\u2019', "'");

/** What a picked code with a name shows, e.g. `Estonia (EE)`. */
export const nameWithCode = (name: string, code: string) => `${name} (${code})`;
