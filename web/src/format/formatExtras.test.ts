import { formatDateTime } from './date';
import { trimDecimal } from './decimal';

// #120 rough edges 3 and 4. A quantity reads as typed ("3", not "3.000"), and a timestamp reads in
// the person's language and time zone with a 24-hour clock. Both are display only: trimDecimal must
// keep the value exact, and formatDateTime must never guess a date out of text that is not a timestamp.

describe('trimDecimal', () => {
  it.each([
    ['3.000', '3'],
    ['2.50', '2.5'],
    ['-0.00', '0'],
    ['0.10', '0.1'],
    ['-1.50', '-1.5'],
    ['100.0', '100'],
    ['1000.000', '1000'],
  ])('%j -> %j', (value, expected) => {
    expect(trimDecimal(value)).toBe(expected);
  });

  it.each(['10', '100', '0', '7', '-40', '2.5', '0.001'])('leaves %j unchanged (zeros of the whole part are digits, not padding)', (value) => {
    // Dropping the zeros of "100" would turn a hundred into one: only fraction zeros are padding.
    expect(trimDecimal(value)).toBe(value);
  });

  it('is exact beyond float precision', () => {
    // A binary float would print 12345678901234568 here.
    expect(trimDecimal('12345678901234567.890')).toBe('12345678901234567.89');
  });
});

describe('formatDateTime', () => {
  const ts = '2026-11-05T14:40:00Z';

  it('Estonian: dd.mm.yyyy and 24-hour time in the given zone (Tallinn is UTC+2 in November)', () => {
    expect(formatDateTime(ts, 'et', 'Europe/Tallinn')).toBe('05.11.2026 16:40');
  });

  it('English: ISO date and 24-hour time', () => {
    expect(formatDateTime(ts, 'en', 'Europe/Tallinn')).toBe('2026-11-05 16:40');
  });

  it('UTC shows the timestamp as written', () => {
    expect(formatDateTime(ts, 'et', 'UTC')).toBe('05.11.2026 14:40');
    expect(formatDateTime(ts, 'en', 'UTC')).toBe('2026-11-05 14:40');
  });

  it('summer time: Tallinn is UTC+3 in July', () => {
    expect(formatDateTime('2026-07-01T09:00:00Z', 'en', 'Europe/Tallinn')).toBe('2026-07-01 12:00');
  });

  it('the date follows the zone: late UTC evening is the next day in Tallinn', () => {
    // An entry committed at 23:30 UTC happened on the 6th for an Estonian accountant.
    expect(formatDateTime('2026-11-05T23:30:00Z', 'et', 'Europe/Tallinn')).toBe('06.11.2026 01:30');
    expect(formatDateTime('2026-11-05T23:30:00Z', 'et', 'UTC')).toBe('05.11.2026 23:30');
  });

  it('just after midnight is 00:05, not 24:05 or 12:05 AM', () => {
    expect(formatDateTime('2026-11-04T22:05:00Z', 'en', 'Europe/Tallinn')).toBe('2026-11-05 00:05');
    expect(formatDateTime('2026-11-04T22:05:00Z', 'et', 'Europe/Tallinn')).toBe('05.11.2026 00:05');
  });

  it('afternoon is 13:00, not 1:00 PM, in both languages', () => {
    expect(formatDateTime('2026-11-05T13:00:00Z', 'en', 'UTC')).toBe('2026-11-05 13:00');
    expect(formatDateTime('2026-11-05T13:00:00Z', 'et', 'UTC')).toBe('05.11.2026 13:00');
  });

  it('shows minutes, not seconds or milliseconds', () => {
    expect(formatDateTime('2026-11-05T09:01:59.999Z', 'en', 'UTC')).toBe('2026-11-05 09:01');
  });

  it('without a zone uses the browser zone', () => {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    expect(formatDateTime(ts, 'en')).toBe(formatDateTime(ts, 'en', zone));
    expect(formatDateTime(ts, 'et')).toBe(formatDateTime(ts, 'et', zone));
  });

  it.each(['', 'yesterday', 'not a timestamp', 'n/a'])('returns %j unchanged: it is not a timestamp', (text) => {
    expect(formatDateTime(text, 'et', 'Europe/Tallinn')).toBe(text);
    expect(formatDateTime(text, 'en', 'UTC')).toBe(text);
  });
});
