import { parseDateInput, todayInTimeZone } from './date';

// #222: date shortcuts in the shared date widget, resolved in the browser on blur or Enter into an ISO
// DateOnly (nothing changes server-side). `today` is always injected (the company's local date); the parser
// never reads the clock. Existing full formats keep working; anything else stays invalid (null).

const TODAY = '2026-11-10'; // a Tuesday in November 2026

describe('parseDateInput shortcuts (#222)', () => {
  describe('t: today', () => {
    it.each([
      ['t', TODAY],
      [' t ', TODAY],
    ])('%j → %s', (input, expected) => {
      expect(parseDateInput(input, TODAY)).toBe(expected);
    });

    it('t is the injected today on any day, including 29 Feb of a leap year', () => {
      expect(parseDateInput('t', '2028-02-29')).toBe('2028-02-29');
      expect(parseDateInput('t', '2027-01-01')).toBe('2027-01-01');
    });

    it('never reads the clock: with the system clock in 2030, t and +1 resolve against the injected today', () => {
      vi.useFakeTimers();
      try {
        vi.setSystemTime(new Date('2030-06-15T12:00:00Z'));
        expect(parseDateInput('t', TODAY)).toBe(TODAY);
        expect(parseDateInput('+1', TODAY)).toBe('2026-11-11');
        expect(parseDateInput('15', TODAY)).toBe('2026-11-15');
        expect(parseDateInput('1511', TODAY)).toBe('2026-11-15');
      } finally {
        vi.useRealTimers();
      }
    });
  });

  describe('+n / -n: today ± days', () => {
    it.each([
      ['+3', TODAY, '2026-11-13'],
      ['-1', TODAY, '2026-11-09'],
      ['+1', TODAY, '2026-11-11'],
      ['+30', TODAY, '2026-12-10'],
      ['-10', TODAY, '2026-10-31'],
      ['+0', TODAY, TODAY],
      ['+1', '2026-12-31', '2027-01-01'], // year end
      ['-1', '2027-01-01', '2026-12-31'],
      ['+1', '2026-11-30', '2026-12-01'], // month end
      ['-1', '2028-03-01', '2028-02-29'], // leap year
      ['-1', '2027-03-01', '2027-02-28'], // not a leap year
      ['+1', '2028-02-28', '2028-02-29'],
      ['+1', '2100-02-28', '2100-03-01'], // 2100 is not a leap year
      ['+1', '2000-02-28', '2000-02-29'], // 2000 is
      ['+365', '2028-01-01', '2028-12-31'],
      [' +3 ', TODAY, '2026-11-13'],
    ])('%s from %s → %s', (input, today, expected) => {
      expect(parseDateInput(input, today)).toBe(expected);
    });
  });

  describe('+nw: weeks', () => {
    it.each([
      ['+1w', TODAY, '2026-11-17'],
      ['+2w', TODAY, '2026-11-24'],
      ['+1w', '2026-12-28', '2027-01-04'],
      ['+1w', '2028-02-25', '2028-03-03'], // across 29 Feb
      ['+1w', '2027-02-25', '2027-03-04'],
    ])('%s from %s → %s', (input, today, expected) => {
      expect(parseDateInput(input, today)).toBe(expected);
    });
  });

  describe('+nm: months (a day past the month end becomes its last day)', () => {
    it.each([
      ['+1m', TODAY, '2026-12-10'],
      ['+2m', TODAY, '2027-01-10'], // across the year
      ['+12m', TODAY, '2027-11-10'],
      ['+1m', '2026-01-31', '2026-02-28'], // 31 Jan + 1 month, not 3 March
      ['+1m', '2028-01-31', '2028-02-29'], // leap year
      ['+1m', '2026-03-31', '2026-04-30'],
      ['+1m', '2026-08-31', '2026-09-30'],
      ['+1m', '2026-01-30', '2026-02-28'],
      ['+1m', '2026-02-28', '2026-03-28'], // not snapped to 31 March
      ['+12m', '2028-02-29', '2029-02-28'],
      ['+1m', '2026-12-31', '2027-01-31'],
    ])('%s from %s → %s', (input, today, expected) => {
      expect(parseDateInput(input, today)).toBe(expected);
    });
  });

  describe('15: a day of the current month', () => {
    it.each([
      ['15', TODAY, '2026-11-15'],
      ['1', TODAY, '2026-11-01'],
      ['01', TODAY, '2026-11-01'],
      ['30', TODAY, '2026-11-30'],
      ['31', '2026-12-05', '2026-12-31'],
      ['29', '2028-02-10', '2028-02-29'],
    ])('%s with today %s → %s', (input, today, expected) => {
      expect(parseDateInput(input, today)).toBe(expected);
    });

    it.each([
      ['31', TODAY], // November has 30 days: not rolled into 1 December
      ['29', '2027-02-10'],
      ['0', TODAY],
      ['32', TODAY],
    ])('%s with today %s is not a date', (input, today) => {
      expect(parseDateInput(input, today)).toBeNull();
    });
  });

  describe('1511 / 15.11: day and month of the current year', () => {
    it.each([
      ['1511', '2026-11-15'],
      ['0105', '2026-05-01'],
      ['3112', '2026-12-31'],
      ['15.11', '2026-11-15'],
      ['15.11.', '2026-11-15'],
      ['15/11', '2026-11-15'],
      ['15-11', '2026-11-15'],
      ['1.5', '2026-05-01'],
    ])('%s → %s', (input, expected) => {
      expect(parseDateInput(input, TODAY)).toBe(expected);
    });

    it('2902 is 29 Feb only in a leap year', () => {
      expect(parseDateInput('2902', '2028-06-01')).toBe('2028-02-29');
      expect(parseDateInput('2902', '2026-06-01')).toBeNull();
      expect(parseDateInput('29.02', '2028-06-01')).toBe('2028-02-29');
      expect(parseDateInput('29.02', '2026-06-01')).toBeNull();
    });

    it.each(['3111', '1513', '0011', '1500', '3102', '3104'])('%s is not a date', (input) => {
      expect(parseDateInput(input, TODAY)).toBeNull();
    });
  });

  describe('151126 / 15.11.26: day, month and two-digit year (20yy)', () => {
    it.each([
      ['151126', '2026-11-15'],
      ['311226', '2026-12-31'],
      ['010127', '2027-01-01'],
      ['290228', '2028-02-29'],
      ['15.11.26', '2026-11-15'],
      ['15/11/26', '2026-11-15'],
      ['15-11-26', '2026-11-15'],
      ['1.1.27', '2027-01-01'],
    ])('%s → %s', (input, expected) => {
      expect(parseDateInput(input, TODAY)).toBe(expected);
    });

    it.each(['290227', '311126', '151326', '000126', '29.02.27'])('%s is not a date', (input) => {
      expect(parseDateInput(input, TODAY)).toBeNull();
    });
  });

  describe('existing full formats keep working', () => {
    it.each([
      ['5.11.2026', '2026-11-05'],
      ['05.11.2026', '2026-11-05'],
      ['15.11.2026', '2026-11-15'],
      ['15/11/2026', '2026-11-15'],
      ['15-11-2026', '2026-11-15'],
      ['2026-11-15', '2026-11-15'],
      ['29.02.2028', '2028-02-29'],
      ['', ''],
    ])('%j → %j', (input, expected) => {
      expect(parseDateInput(input, TODAY)).toBe(expected);
    });

    it.each(['31.02.2026', '29.02.2027', '2026-13-01'])('%s is still not a date', (input) => {
      expect(parseDateInput(input, TODAY)).toBeNull();
    });
  });

  describe('unknown input stays invalid', () => {
    it.each(['x', 'tt', 'today', 'tomorrow', '+', '-', '+w', '+m', '+1x', '+1.5', '++1', '1w', '12345', '1234567', '15..11', '15.11.2026.1', 't1'])(
      '%j → null',
      (input) => {
        expect(parseDateInput(input, TODAY)).toBeNull();
      },
    );
  });
});

describe('todayInTimeZone: today is the company\'s date, not UTC\'s or the browser\'s (#222)', () => {
  it.each([
    // Around midnight UTC on 9/10 November (Tallinn is UTC+2 in winter).
    ['2026-11-09T23:30:00Z', 'Europe/Tallinn', '2026-11-10'],
    ['2026-11-09T23:30:00Z', 'UTC', '2026-11-09'],
    ['2026-11-09T23:30:00Z', 'America/New_York', '2026-11-09'],
    ['2026-11-10T00:00:00Z', 'Europe/Tallinn', '2026-11-10'],
    ['2026-11-10T00:00:00Z', 'UTC', '2026-11-10'],
    ['2026-11-10T00:00:00Z', 'America/Los_Angeles', '2026-11-09'],
    ['2026-11-10T00:30:00Z', 'Asia/Tokyo', '2026-11-10'],
    // The Tallinn day boundary itself.
    ['2026-11-09T21:59:59Z', 'Europe/Tallinn', '2026-11-09'],
    ['2026-11-09T22:00:00Z', 'Europe/Tallinn', '2026-11-10'],
    // Summer time: Tallinn is UTC+3.
    ['2026-07-01T21:30:00Z', 'Europe/Tallinn', '2026-07-02'],
    ['2026-07-01T20:59:59Z', 'Europe/Tallinn', '2026-07-01'],
    // New year and a leap day.
    ['2026-12-31T22:30:00Z', 'Europe/Tallinn', '2027-01-01'],
    ['2028-02-28T22:30:00Z', 'Europe/Tallinn', '2028-02-29'],
  ])('%s in %s is %s', (instant, zone, expected) => {
    expect(todayInTimeZone(zone, new Date(instant))).toBe(expected);
  });

  it('t resolved against the company\'s today at 23:30 UTC is the next day in Tallinn', () => {
    const today = todayInTimeZone('Europe/Tallinn', new Date('2026-11-09T23:30:00Z'));
    expect(parseDateInput('t', today)).toBe('2026-11-10');
    expect(parseDateInput('+1', today)).toBe('2026-11-11');
  });
});
