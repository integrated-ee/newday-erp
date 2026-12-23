import { visible } from './visible';

// Spec docs/specs/approval-review-card.md, decision 8 and RVA41 (#116), written with the implementation.

it.each([
  ['a mark that turns the direction', 'a\u202Eb', 'a[U+202E]b'],
  ['an isolate and its end', '\u2066a\u2069', '[U+2066]a[U+2069]'],
  ['the Arabic letter mark', '\u061C1', '[U+061C]1'],
  ['zero-width spaces and joiners', 'a\u200B\u200C\u200D\u2060\uFEFFb', 'a[U+200B][U+200C][U+200D][U+2060][U+FEFF]b'],
  ['a soft hyphen', 'Invoice\u00AD 7', 'Invoice[U+00AD] 7'],
  ['fillers that look like a blank', '\u3164\u115F\uFFA0', '[U+3164][U+115F][U+FFA0]'],
  ['a variation selector', '1\uFE0F', '1[U+FE0F]'],
  ['a tag outside the first plane, whole', 'a\u{E0041}b', 'a[U+E0041]b'],
])('%s is shown as its code', (_, text, shown) => {
  expect(visible(text)).toBe(shown);
});

it.each(['Põhja Kohvik OÜ', 'שלום', 'a\u00A0b\tc\nd', '😀', '日本語'])('what can be seen stays as it is: %s', (text) => {
  expect(visible(text)).toBe(text);
});
