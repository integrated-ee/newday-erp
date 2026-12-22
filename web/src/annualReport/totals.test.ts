import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { parseJsonExact } from '../api/adapt';
import type { AnnualReportCheck, AnnualReportStatement } from '../api/annualReports';
import { computeTotals } from './totals';

// docs/specs/annual-report.md AR64 (#89): the browser's totals are "computed from the same formulas". The cases are shared
// with the server's computation (tests/NewDay.Modules.Reporting.Tests/AnnualReports/ArFormulaParityTests.cs), so the two
// evaluators cannot drift apart: both must give the amounts written in the file.

interface Case {
  name: string;
  lines: { code: string; formula: string | null }[];
  entered: Record<string, string>;
  totals: Record<string, string>;
}

const CASES = parseJsonExact(readFileSync(resolve(process.cwd(), '../tests/NewDay.Modules.Reporting.Tests/AnnualReports/Golden/formula-cases.json'), 'utf-8')) as Case[];

function statements(lines: Case['lines']): AnnualReportStatement[] {
  return [
    {
      code: 'BS',
      labels: { en: 'Balance sheet', et: 'Bilanss' },
      kind: 'balance-at-end',
      lines: lines.map((l) => ({
        code: l.code,
        labels: { en: l.code, et: l.code },
        element: `t:${l.code}`,
        kind: l.formula === null ? 'mapped' : 'total',
        sign: 'debit',
        required: false,
        current: { value: '7777.00', legs: [] },
        prior: null,
        operands: [],
        formula: l.formula,
      })),
    },
  ] as unknown as AnnualReportStatement[];
}

describe('computeTotals (AR64)', () => {
  it('has shared cases', () => expect(CASES.length).toBeGreaterThanOrEqual(8));

  it.each(CASES)('$name', ({ lines, entered, totals }) => {
    const computed = computeTotals(statements(lines), [], entered);

    expect(Object.fromEntries(Object.keys(totals).map((code) => [code, computed.amounts[code]]))).toEqual(totals);
  });

  it('evaluates each check over the computed amounts, with the signed difference', () => {
    const lines = [
      { code: 'A', formula: null },
      { code: 'B', formula: null },
      { code: 'T', formula: 'A + B' },
    ];
    const checks: AnnualReportCheck[] = [
      { code: 'balances', left: 'T', right: 'A' },
      { code: 'same', left: 'T', right: 'T' },
    ];

    const { checks: results } = computeTotals(statements(lines), checks, { A: '0.10', B: '0.20' });

    expect(results).toEqual([
      { code: 'balances', left: 'T', right: 'A', leftAmount: '0.30', rightAmount: '0.10', difference: '0.20', holds: false },
      { code: 'same', left: 'T', right: 'T', leftAmount: '0.30', rightAmount: '0.30', difference: '0.00', holds: true },
    ]);
  });

  it('a line left out is zero, not the amount the statement shows', () => {
    const { amounts } = computeTotals(statements([{ code: 'A', formula: null }, { code: 'B', formula: null }, { code: 'T', formula: 'A + B' }]), [], { A: '5.00' });

    expect(amounts).toEqual({ A: '5.00', B: '0.00', T: '5.00' });
  });
});
