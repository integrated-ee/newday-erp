import { ambiguousDecimal, parseDecimalInput } from './decimal';

// docs/specs/slice-1-hardening.md, decision 3 on H4: a comma is always decimal in et; in en a single comma
// followed by exactly three digits after a non-zero part ("1,500") is ambiguous. Mirrored in et: a single
// dot followed by exactly three digits after a non-zero part ("1.500") is ambiguous. "0,125" and "0.125"
// never are.

describe('ambiguousDecimal', () => {
  it.each([
    ['1,500', '1.5', '1500'],
    ['12,345', '12.345', '12345'],
    ['-1,500', '-1.5', '-1500'],
    ['999,999', '999.999', '999999'],
    [' 1,000 ', '1', '1000'],
  ])('en: %j could be %s or %s', (text, small, large) => {
    expect(ambiguousDecimal(text, 'en')).toEqual({ small, large });
  });

  it.each([
    ['1.500', '1.5', '1500'],
    ['12.345', '12.345', '12345'],
    ['-1.500', '-1.5', '-1500'],
  ])('et: %j could be %s or %s (mirrors en)', (text, small, large) => {
    expect(ambiguousDecimal(text, 'et')).toEqual({ small, large });
  });

  it.each([
    ['0,125', 'en'],
    ['0.125', 'en'],
    ['0,125', 'et'],
    ['0.125', 'et'],
    ['00,500', 'en'],
    ['1,500', 'et'], // a comma is always decimal in et
    ['1.500', 'en'], // a dot is always decimal in en
    ['1,5', 'en'],
    ['1,5000', 'en'],
    ['1234,567', 'en'],
    ['1,234,567', 'en'],
    ['1.234.567', 'et'],
    ['1,500.25', 'en'],
    ['1.500,25', 'et'],
    ['abc', 'en'],
    ['', 'et'],
  ] as const)('%j (%s) is not ambiguous', (text, locale) => {
    expect(ambiguousDecimal(text, locale)).toBeNull();
  });

  it('en: every ambiguous input is refused by the parser, never guessed', () => {
    for (const text of ['1,500', '12,345', '-1,500', '999,999']) {
      expect(ambiguousDecimal(text, 'en')).not.toBeNull();
      expect(parseDecimalInput(text, 'en')).toBeNull();
    }
  });

  it('et: every ambiguous input is refused by the parser too, with the same result as en, never guessed', () => {
    const refusedInEn = parseDecimalInput('1,500', 'en');
    for (const text of ['1.500', '12.345', '-1.500', '999.999', ' 1.000 ']) {
      expect(ambiguousDecimal(text, 'et')).not.toBeNull();
      expect(parseDecimalInput(text, 'et'), text).toBe(refusedInEn);
    }
  });
});
