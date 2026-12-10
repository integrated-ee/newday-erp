import { formatDate, parseDateInput } from './date';

// Dates are calendar dates (DateOnly on the server). Estonian users type day-first ("5.11.2026")
// and often only the day; the parser completes it from `today` so posting today's invoices is
// quick. An impossible date must be refused here rather than silently rolled over to the next
// month, which is what a naive `new Date(2026, 1, 31)` would do.

const TODAY = '2026-11-05';

describe('parseDateInput', () => {
  it.each([
    ['2026-11-05', TODAY, '2026-11-05'],
    ['5.11.2026', TODAY, '2026-11-05'],
    ['05.11.2026', TODAY, '2026-11-05'],
    ['05.11.26', TODAY, '2026-11-05'],
    ['5/11/2026', TODAY, '2026-11-05'],
    ['5-11-2026', TODAY, '2026-11-05'],
    ['5.11', '2026-03-01', '2026-11-05'],
    ['5.11.', '2026-03-01', '2026-11-05'],
    ['5', '2026-11-20', '2026-11-05'],
    ['31', '2026-12-02', '2026-12-31'],
    ['29.02.2024', TODAY, '2024-02-29'],
    ['1.1.2027', TODAY, '2027-01-01'],
    ['31.12.2026', TODAY, '2026-12-31'],
  ])('%j (today %s) -> %s', (text, today, expected) => {
    expect(parseDateInput(text, today)).toBe(expected);
  });

  it.each([
    ['31.02.2026', TODAY],
    ['29.02.2025', TODAY],
    ['2026-02-30', TODAY],
    ['32.01.2026', TODAY],
    ['0.01.2026', TODAY],
    ['1.13.2026', TODAY],
    ['31', '2026-11-20'], // November has 30 days
    ['30.2', '2026-01-10'],
    ['abc', TODAY],
    ['5.11.2026.1', TODAY],
  ])('%j (today %s) is not a date', (text, today) => {
    expect(parseDateInput(text, today)).toBeNull();
  });

  it('empty input returns ""', () => {
    expect(parseDateInput('', TODAY)).toBe('');
  });
});

describe('formatDate', () => {
  it('Estonian shows dd.mm.yyyy', () => {
    expect(formatDate('2026-11-05', 'et')).toBe('05.11.2026');
    expect(formatDate('2024-02-29', 'et')).toBe('29.02.2024');
  });

  it('English shows ISO (unambiguous across US/UK readers)', () => {
    expect(formatDate('2026-11-05', 'en')).toBe('2026-11-05');
  });

  it('"" formats as ""', () => {
    expect(formatDate('', 'et')).toBe('');
    expect(formatDate('', 'en')).toBe('');
  });

  it('round-trips with the parser', () => {
    expect(parseDateInput(formatDate('2026-11-05', 'et'), TODAY)).toBe('2026-11-05');
    expect(parseDateInput(formatDate('2026-11-05', 'en'), TODAY)).toBe('2026-11-05');
  });
});
