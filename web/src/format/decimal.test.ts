import {
  addDecimals,
  compareDecimals,
  formatDecimal,
  isCanonicalDecimal,
  multiplyDecimals,
  parseDecimalInput,
  roundDecimal,
} from './decimal';

// Money is exact decimal, never a binary float (CLAUDE.md code standards). Every amount a person
// types, sees, or sends goes through these helpers, so a float slipping in here would put cent
// errors into invoices and make journal entries fail the sum-to-zero invariant.

const NBSP = ' ';

describe('parseDecimalInput', () => {
  it.each([
    ['1 234,50', 'et', '1234.50'],
    [`1${NBSP}234,50`, 'et', '1234.50'],
    ['1234.5', 'et', '1234.5'],
    ['1234.5', 'en', '1234.5'],
    ['1,234.5', 'en', '1234.5'],
    ['1,234,567.25', 'en', '1234567.25'],
    ['1,5', 'en', '1.5'],
    ['1,50', 'et', '1.50'],
    ['-0,04', 'et', '-0.04'],
    ['-0.04', 'en', '-0.04'],
    ['  12 ', 'en', '12'],
    [`${NBSP}1${NBSP}000`, 'et', '1000'],
    ["1'234.50", 'en', '1234.50'],
    ['007', 'en', '7'],
    ['0.50', 'en', '0.50'],
    ['0', 'et', '0'],
  ] as const)('%j (%s) -> %j', (text, locale, expected) => {
    expect(parseDecimalInput(text, locale)).toBe(expected);
  });

  it.each([
    ['abc', 'en'],
    ['1.2.3', 'en'],
    ['1,2,3,4', 'et'],
    ['--1', 'en'],
    ['1e5', 'en'],
    ['+5', 'en'],
    ['12abc', 'et'],
    ['Infinity', 'en'],
    ['NaN', 'en'],
    ['0x10', 'en'],
  ] as const)('%j (%s) is not a number', (text, locale) => {
    expect(parseDecimalInput(text, locale)).toBeNull();
  });

  it.each(['', '   '])('empty input %j returns ""', (text) => {
    expect(parseDecimalInput(text, 'et')).toBe('');
    expect(parseDecimalInput(text, 'en')).toBe('');
  });

  it('keeps many decimals exactly (no float rounding)', () => {
    expect(parseDecimalInput('0,1234567890123456789', 'et')).toBe('0.1234567890123456789');
    expect(parseDecimalInput('12345678901234567,89', 'et')).toBe('12345678901234567.89');
  });

  it('every non-null, non-empty result is canonical', () => {
    for (const text of ['1 234,50', '007', '-0,04', '1,234.5', '0.50']) {
      const parsed = parseDecimalInput(text, 'en');
      if (parsed) expect(isCanonicalDecimal(parsed)).toBe(true);
    }
  });
});

describe('formatDecimal', () => {
  it.each([
    ['1234.5', 'et', 2, `1${NBSP}234,50`],
    ['1234.5', 'en', 2, '1,234.50'],
    ['1234.5', 'et', undefined, `1${NBSP}234,5`],
    ['-0.045', 'en', 2, '-0.05'],
    ['0.045', 'en', 2, '0.05'],
    ['0.044', 'en', 2, '0.04'],
    ['1234567.891', 'en', undefined, '1,234,567.891'],
    ['1234567.891', 'et', undefined, `1${NBSP}234${NBSP}567,891`],
    ['999.995', 'en', 2, '1,000.00'],
    ['123', 'en', undefined, '123'],
    ['-1234', 'en', undefined, '-1,234'],
    ['0', 'et', 2, '0,00'],
    ['12345678901234567.89', 'en', 2, '12,345,678,901,234,567.89'],
  ] as const)('%s (%s, scale %s) -> %j', (value, locale, scale, expected) => {
    expect(formatDecimal(value, locale, scale)).toBe(expected);
  });

  it('"" formats as ""', () => {
    expect(formatDecimal('', 'et')).toBe('');
    expect(formatDecimal('', 'en', 2)).toBe('');
  });
});

describe('addDecimals', () => {
  it.each([
    [['0.1', '0.2'], '0.3'],
    [['0.15', '0.15', '0.15'], '0.45'],
    [['100.00', '-100.00'], '0.00'],
    [['1', '0.25'], '1.25'],
    [['19.99', '0.01'], '20.00'],
    [['-5', '2.5'], '-2.5'],
    [['350.00', '84.00'], '434.00'],
    [['0.10', '0.10', '0.10'], '0.30'],
    [['33.33', '33.33', '33.34'], '100.00'],
    [['9007199254740993', '0.01'], '9007199254740993.01'],
  ])('%j -> %s', (values, expected) => {
    expect(addDecimals(...values)).toBe(expected);
  });

  it('the result has the largest scale of the inputs', () => {
    expect(addDecimals('1.5', '2.250', '3')).toBe('6.750');
  });

  // Property: for random cent amounts, the sum equals the exact BigInt sum. Seeded so a failure
  // reproduces. Amounts go well past 2^53 cents, where a float sum cannot be exact.
  it('equals the BigInt sum for many random cent amounts', () => {
    const next = mulberry32(20261105);
    for (let i = 0; i < 1000; i++) {
      const a = randomCents(next);
      const b = randomCents(next);
      expect(addDecimals(centsToDecimal(a), centsToDecimal(b)), `${a} + ${b}`).toBe(centsToDecimal(a + b));
    }
  });

  it('compareDecimals agrees with BigInt comparison for random cent amounts', () => {
    const next = mulberry32(42);
    for (let i = 0; i < 500; i++) {
      const a = randomCents(next);
      const b = i % 10 === 0 ? a : randomCents(next);
      const expected = a < b ? -1 : a > b ? 1 : 0;
      expect(compareDecimals(centsToDecimal(a), centsToDecimal(b)), `${a} vs ${b}`).toBe(expected);
    }
  });
});

describe('compareDecimals', () => {
  it.each([
    ['1.50', '1.5', 0],
    ['-1', '0.5', -1],
    ['10', '9.99', 1],
    ['10', '9', 1], // string comparison would say -1
    ['-2', '-10', 1],
    ['0.10', '0.09', 1],
    ['0', '0.00', 0],
    ['-0.01', '0', -1],
  ])('compare(%s, %s) = %i', (a, b, expected) => {
    expect(compareDecimals(a, b)).toBe(expected);
  });
});

describe('roundDecimal', () => {
  it.each([
    ['0.125', 2, '0.13'],
    ['-0.125', 2, '-0.13'],
    ['2', 2, '2.00'],
    ['1.005', 2, '1.01'], // 1.005 as a float is 1.00499999..., which would round down
    ['0.124', 2, '0.12'],
    ['9.995', 2, '10.00'],
    ['1.5', 0, '2'],
    ['-2.5', 0, '-3'],
    ['1.2', 3, '1.200'],
  ] as const)('round(%s, %i) = %s', (value, scale, expected) => {
    expect(roundDecimal(value, scale)).toBe(expected);
  });
});

describe('multiplyDecimals', () => {
  it.each([
    ['3', '100.00', '300.00'],
    ['0.15', '0.24', '0.0360'],
    ['-2.5', '4', '-10.0'],
    ['1.1', '1.1', '1.21'],
    ['2.500', '100.10', '250.25000'],
  ])('%s x %s = %s', (a, b, expected) => {
    expect(multiplyDecimals(a, b)).toBe(expected);
  });

  it('a 22 % VAT on a net amount, rounded to cents, is exact', () => {
    expect(roundDecimal(multiplyDecimals('350.00', '0.22'), 2)).toBe('77.00');
    expect(roundDecimal(multiplyDecimals('19.99', '0.22'), 2)).toBe('4.40'); // 4.3978
  });
});

// --- helpers -------------------------------------------------------------------------------

/** Small seeded PRNG (mulberry32); deterministic, no dependency. */
function mulberry32(seed: number): () => number {
  let s = seed >>> 0;
  return () => {
    s = (s + 0x6d2b79f5) >>> 0;
    let t = s;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return (t ^ (t >>> 14)) >>> 0;
  };
}

/** Cents up to ~2^62, either sign; small amounts are common too. */
function randomCents(next: () => number): bigint {
  const magnitude = next() % 3;
  let abs: bigint;
  if (magnitude === 0) abs = BigInt(next() % 1000); // up to 9.99
  else if (magnitude === 1) abs = BigInt(next()); // up to ~42 million
  else abs = (BigInt(next()) << 30n) | BigInt(next());
  return next() % 2 === 0 ? abs : -abs;
}

function centsToDecimal(cents: bigint): string {
  const negative = cents < 0n;
  const digits = (negative ? -cents : cents).toString().padStart(3, '0');
  return `${negative ? '-' : ''}${digits.slice(0, -2)}.${digits.slice(-2)}`;
}
