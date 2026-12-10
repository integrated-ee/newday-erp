import { parseDateInput, todayInTimeZone, todayIso } from './date';

// #222 decisions on the shortcut variants (orchestrator, 10 Nov): letters are case-insensitive, weeks and
// months go backwards too, the same letters work in both languages (no Estonian-only letters), and eight
// digits are a full day-month-year.

const TODAY = '2026-11-10';

describe('parseDateInput shortcut variants (#222)', () => {
  it.each([
    ['T', TODAY],
    ['+1W', '2026-11-17'],
    ['+1M', '2026-12-10'],
    ['-1w', '2026-11-03'],
    ['-2w', '2026-10-27'],
    ['-1m', '2026-10-10'],
    ['-12m', '2025-11-10'],
    ['15112026', '2026-11-15'],
    ['29022028', '2028-02-29'],
  ])('%s → %s', (input, expected) => {
    expect(parseDateInput(input, TODAY)).toBe(expected);
  });

  it('-1m from 31 March is the last day of February', () => {
    expect(parseDateInput('-1m', '2026-03-31')).toBe('2026-02-28');
    expect(parseDateInput('-1m', '2028-03-31')).toBe('2028-02-29');
  });

  it.each(['täna', 'n', 'k', '29022027', '31112026', '+9999999'])('%s is not a date', (input) => {
    expect(parseDateInput(input, TODAY)).toBeNull();
  });
});

describe('eight digits are day, month, year only for years 1900-2099 (#222 review)', () => {
  it.each([
    ['01011900', '1900-01-01'],
    ['31122099', '2099-12-31'],
  ])('%s → %s', (input, expected) => {
    expect(parseDateInput(input, TODAY)).toBe(expected);
  });

  it.each(['20121105', '31121899', '01012100'])('%s is not a date (not read as a year outside 1900-2099)', (input) => {
    expect(parseDateInput(input, TODAY)).toBeNull();
  });
});

describe('todayInTimeZone with an unknown zone (#222 review)', () => {
  it("falls back to the browser's today instead of throwing", () => {
    const now = new Date('2026-11-10T12:00:00Z');
    expect(todayInTimeZone('Not/AZone', now)).toBe(todayIso(now));
  });
});
