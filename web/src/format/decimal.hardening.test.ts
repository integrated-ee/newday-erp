import type { Locale } from '../contracts/types';
import { formatDecimal, parseDecimalInput } from './decimal';

// docs/specs/slice-1-hardening.md §1 (#234): a decimal the person typed is never read 1000 times too
// large. In both UI languages a single "," or "." followed by digits is the decimal separator; with both,
// the last one is; an input that could be either 1.5 or 1500 in English is refused (null), never guessed.

const NBSP = ' ';
const LOCALES: Locale[] = ['en', 'et'];

describe('H1: the decimal comma in the English UI', () => {
  it.each([
    ['0,125', '0.125'],
    ['0,5', '0.5'],
    ['0,500', '0.500'], // a first group of "0" is never a thousands group
    ['-0,125', '-0.125'],
  ])('en: %j is %j', (text, expected) => {
    expect(parseDecimalInput(text, 'en')).toBe(expected);
  });
});

describe('H2: a single separator followed by digits is the decimal separator in both languages', () => {
  const cases: [string, string][] = [
    ['2,5', '2.5'],
    ['1,5', '1.5'],
    ['1,50', '1.50'],
    ['0.125', '0.125'],
    ['1.5', '1.5'],
    ['1 500,5', '1500.5'],
    [`1${NBSP}500,5`, '1500.5'],
    ['-0,04', '-0.04'],
    ['12,3456', '12.3456'], // 4 digits: not a thousands group
    ['1,234567', '1.234567'], // a 6-decimal unit cost
    ['1234,567', '1234.567'], // more than 3 digits before the comma: not a group
  ];
  for (const locale of LOCALES) {
    it.each(cases)(`${locale}: %j is %j`, (text, expected) => {
      expect(parseDecimalInput(text, locale)).toBe(expected);
    });
  }

  // A single dot followed by exactly three digits is a decimal point in en; in et it is ambiguous and the
  // parser refuses it (decision 3 on H4, mirroring "1,500" in en; see H4 below).
  it('en: "1.500" is 1.500', () => {
    expect(parseDecimalInput('1.500', 'en')).toBe('1.500');
  });

  it('et: "1.500" is refused by the parser exactly like "1,500" in en, never read as 1.5 or 1500', () => {
    const refusedInEn = parseDecimalInput('1,500', 'en');
    expect(refusedInEn).toBeNull();
    expect(parseDecimalInput('1.500', 'et')).toBe(refusedInEn);
  });
});

describe('H3: with both "." and ",", the last one is the decimal separator', () => {
  const cases: [string, string][] = [
    ['1,500.25', '1500.25'],
    ['1.500,25', '1500.25'],
    ['1,234,567.25', '1234567.25'],
    ['1.234.567,25', '1234567.25'],
    ['-1.500,25', '-1500.25'],
    ['12.345,678901', '12345.678901'],
  ];
  for (const locale of LOCALES) {
    it.each(cases)(`${locale}: %j is %j`, (text, expected) => {
      expect(parseDecimalInput(text, locale)).toBe(expected);
    });

    it.each(['1,50.25', '1.50,25', '1,2345.6', '1.2,3.4', '1.500,25.5'])(`${locale}: malformed groups %j are not a number`, (text) => {
      expect(parseDecimalInput(text, locale)).toBeNull();
    });
  }
});

describe('H4: an ambiguous value is refused in English, never read as thousands', () => {
  it.each(['1,500', '12,345', '-1,500', '999,999', '1,000', ' 1,500 '])('en: %j is refused (null), never "1500"-like', (text) => {
    expect(parseDecimalInput(text, 'en')).toBeNull();
  });

  it.each([
    ['1,500', '1.500'],
    ['12,345', '12.345'],
    ['-1,500', '-1.500'],
  ])('et: %j is the decimal %j (Estonian groups with spaces)', (text, expected) => {
    expect(parseDecimalInput(text, 'et')).toBe(expected);
  });

  // Decision 3 on H4, mirrored in et: a single dot, 1-3 digits before it (not "0"), exactly 3 after.
  it.each(['1.500', '12.345', '-1.500', '999.999', '1.000', ' 1.500 '])('et: %j is refused (null) by the parser, never "1500"-like', (text) => {
    expect(parseDecimalInput(text, 'et')).toBeNull();
  });

  it.each([
    ['1.500', '1.500'],
    ['12.345', '12.345'],
    ['-1.500', '-1.500'],
  ])('en: %j is the decimal %j (a dot is always decimal in en)', (text, expected) => {
    expect(parseDecimalInput(text, 'en')).toBe(expected);
  });

  it.each([
    ['0.125', '0.125'],
    ['1.5000', '1.5000'],
    ['1234.567', '1234.567'],
    ['1.234.567', '1234567'],
    ['1.500,25', '1500.25'],
  ])('et: %j is not ambiguous and is %j', (text, expected) => {
    expect(parseDecimalInput(text, 'et')).toBe(expected);
  });
});

describe('H5: a separator repeated with groups of three is grouping', () => {
  for (const locale of LOCALES) {
    it.each([
      ['1,234,567', '1234567'],
      ['1.234.567', '1234567'],
      ['-12,345,678', '-12345678'],
    ])(`${locale}: %j is %j`, (text, expected) => {
      expect(parseDecimalInput(text, locale)).toBe(expected);
    });

    it.each(['1,2,3,4', '1.2.3', '1,23,456', '1.2345.678'])(`${locale}: %j is not a number`, (text) => {
      expect(parseDecimalInput(text, locale)).toBeNull();
    });
  }
});

describe('H6: format → parse round-trips exactly (property)', () => {
  /** mulberry32: a small seeded generator, so a failure reproduces. */
  function rng(seed: number) {
    let a = seed >>> 0;
    return () => {
      a = (a + 0x6d2b79f5) >>> 0;
      let t = a;
      t = Math.imul(t ^ (t >>> 15), t | 1);
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  /** A canonical decimal with exactly `scale` decimals; whole parts from 0 to 15 digits, either sign. */
  function randomDecimal(next: () => number, scale: number): string {
    const wholeDigits = Math.floor(next() * 16); // 0..15
    let whole = '0';
    if (wholeDigits > 0) {
      whole = String(1 + Math.floor(next() * 9));
      for (let i = 1; i < wholeDigits; i++) whole += String(Math.floor(next() * 10));
    }
    let fraction = '';
    for (let i = 0; i < scale; i++) fraction += String(Math.floor(next() * 10));
    const negative = next() < 0.3 && !(whole === '0' && /^0*$/.test(fraction));
    return `${negative ? '-' : ''}${whole}.${fraction}`;
  }

  /** Values on the edges of grouping: 999.99, 1000.00, 1500.000000, 0.125000, ... */
  const edges = (scale: number) =>
    ['0', '0.125', '0.5', '1', '1.5', '12.345', '999', '1000', '1500', '12345', '999999', '1000000', '1234567.891', '-1500', '-0.01'].map((v) => {
      const [w, f = ''] = v.split('.');
      return `${w}.${(f + '0'.repeat(scale)).slice(0, scale)}`;
    });

  for (const scale of [2, 6]) {
    for (const shownIn of LOCALES) {
      for (const readIn of LOCALES) {
        it(`scale ${scale}: shown in ${shownIn}, typed back in ${readIn}`, () => {
          const next = rng(0x234 + scale * 7 + (shownIn === 'en' ? 1 : 2) * 13 + (readIn === 'en' ? 1 : 2) * 31);
          const values = [...edges(scale), ...Array.from({ length: 1000 }, () => randomDecimal(next, scale))];
          for (const value of values) {
            const shown = formatDecimal(value, shownIn, scale);
            expect(parseDecimalInput(shown, readIn), `${value} shown as ${JSON.stringify(shown)}`).toBe(value);
          }
        });
      }
    }
  }
});
