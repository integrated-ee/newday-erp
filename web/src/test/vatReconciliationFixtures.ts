/*
 * What `GET /vat/reconciliation/{returnCode}` answers for the examples of docs/specs/standard-reports.md section 5 (#95),
 * as JSON text in the server's serialization (ContractJson: camelCase, enums kebab-case, amounts as JSON numbers with
 * their scale, nulls written). The figures are the spec's: SR60 (VAT-data), SR63, SR64 and SRE9.
 */
import { toWire, wireDecimal as d } from './reportFixtures.ts';
import { KMD_LABELS, VD_LABELS } from './vatReturnFixtures.ts';

const OUTPUT = { code: 'output-vat', labels: { en: 'Output VAT (box 4)', et: 'Käibemaks (lahter 4)' } };
const INPUT = { code: 'input-vat', labels: { en: 'Input VAT (box 5)', et: 'Sisendkäibemaks (lahter 5)' } };

const amount = (text: string | null) => (text === null ? null : d(text));

/** Declared, filed, booked, ledger, box difference, ledger difference, allowance. */
type Figures = [string, string | null, string, string | null, string, string | null, string];

const check = (of: typeof OUTPUT, [declared, filed, booked, ledger, boxDifference, ledgerDifference, allowance]: Figures, reconciles: boolean) => ({
  ...of,
  declared: amount(declared),
  filed: amount(filed),
  booked: amount(booked),
  ledger: amount(ledger),
  boxDifference: amount(boxDifference),
  ledgerDifference: amount(ledgerDifference),
  allowance: amount(allowance),
  reconciles,
});

const period = (start: string, end: string, status: string, next: string, checks: unknown[]) => ({ start, end, status, next, checks });

const total = (code: string, declared: string, filed: string, booked: string, ledger: string | null) => ({
  code,
  declared: amount(declared),
  filed: amount(filed),
  booked: amount(booked),
  ledger: amount(ledger),
});

/** Opening, movement, settlements, closing, ledger, tax date difference. */
type Movement = [string, string | null, string | null, string, string | null, string | null];

const accounts = (code: string, list: string[], sign: string, [opening, movement, settlements, closing, ledger, taxDateDifference]: Movement) => ({
  code,
  accounts: list,
  sign: d(sign),
  opening: amount(opening),
  movement: amount(movement),
  settlements: amount(settlements),
  closing: amount(closing),
  ledger: amount(ledger),
  taxDateDifference: amount(taxDateDifference),
});

const warning = (code: string, message: string, field: string, rule: string, args: Record<string, string> | null = null, suggestion: unknown = null) => ({ code, message, field, rule, suggestion, args });

const report = (over: Record<string, unknown>) => ({
  returnCode: 'KMD',
  returnLabels: KMD_LABELS,
  from: '2026-11-01',
  to: '2026-12-31',
  periods: [],
  totals: [],
  accounts: [],
  reconciles: false,
  warnings: [],
  ...over,
});

const DECEMBER = period('2026-12-01', '2026-12-31', 'open', 'file', [
  check(OUTPUT, ['480.00', null, '480.00', '480.00', '0.00', '0.00', '0.01'], true),
  check(INPUT, ['0.00', null, '0.00', '0.00', '0.00', '0.00', '0.00'], true),
]);

const NOVEMBER_INPUT = check(INPUT, ['120.00', '120.00', '120.00', '120.00', '0.00', '0.00', '0.01'], true);

const SR60 = report({
  periods: [
    period('2026-11-01', '2026-11-30', 'filed', 'none', [check(OUTPUT, ['240.00', '240.00', '240.00', '250.00', '0.00', '10.00', '0.01'], false), NOVEMBER_INPUT]),
    DECEMBER,
  ],
  totals: [total('output-vat', '720.00', '240.00', '720.00', '730.00'), total('input-vat', '120.00', '120.00', '120.00', '120.00')],
  accounts: [
    accounts('output-vat', ['2410', '2411'], '-1', ['0.00', '730.00', '-240.00', '490.00', '730.00', '0.00']),
    accounts('input-vat', ['1310'], '1', ['0.00', '120.00', '-120.00', '0.00', '120.00', '0.00']),
  ],
});

/** SR60: KMD over November and December; November's output VAT has 10.00 in the ledger that no document carries. */
export const KMD_NOV_DEC_JSON = toWire(SR60);

/** SR60 without GJ-1: everything reconciles. */
export const KMD_RECONCILES_JSON = toWire({
  ...SR60,
  periods: [
    period('2026-11-01', '2026-11-30', 'filed', 'none', [check(OUTPUT, ['240.00', '240.00', '240.00', '240.00', '0.00', '0.00', '0.01'], true), NOVEMBER_INPUT]),
    DECEMBER,
  ],
  totals: [total('output-vat', '720.00', '240.00', '720.00', '720.00'), total('input-vat', '120.00', '120.00', '120.00', '120.00')],
  accounts: [
    accounts('output-vat', ['2410', '2411'], '-1', ['0.00', '720.00', '-240.00', '480.00', '720.00', '0.00']),
    accounts('input-vat', ['1310'], '1', ['0.00', '120.00', '-120.00', '0.00', '120.00', '0.00']),
  ],
  reconciles: true,
});

/** SR63: asked from 15 November, so December only; the accounts open with GJ-1's 10.00. */
export const KMD_FROM_MID_NOVEMBER_JSON = toWire(
  report({
    from: '2026-11-15',
    periods: [DECEMBER],
    totals: [total('output-vat', '480.00', '0.00', '480.00', '480.00'), total('input-vat', '0.00', '0.00', '0.00', '0.00')],
    accounts: [
      accounts('output-vat', ['2410', '2411'], '-1', ['10.00', '480.00', '0.00', '490.00', '480.00', '0.00']),
      accounts('input-vat', ['1310'], '1', ['0.00', '0.00', '0.00', '0.00', '0.00', '0.00']),
    ],
    reconciles: true,
  }),
);

/** SR64: the scan is over its cap, so the ledger figures are unknown; each check compares declared and booked only. */
export const KMD_OVER_THE_CAP_JSON = toWire(
  report({
    periods: [
      period('2026-11-01', '2026-11-30', 'filed', 'none', [
        check(OUTPUT, ['240.00', '240.00', '240.00', null, '0.00', null, '0.01'], true),
        check(INPUT, ['120.00', '120.00', '120.00', null, '0.00', null, '0.01'], true),
      ]),
      period('2026-12-01', '2026-12-31', 'open', 'file', [
        check(OUTPUT, ['480.00', null, '480.00', null, '0.00', null, '0.01'], true),
        check(INPUT, ['0.00', null, '0.00', null, '0.00', null, '0.00'], true),
      ]),
    ],
    totals: [total('output-vat', '720.00', '240.00', '720.00', null), total('input-vat', '120.00', '120.00', '120.00', null)],
    accounts: [
      accounts('output-vat', ['2410', '2411'], '-1', ['0.00', null, null, '490.00', null, null]),
      accounts('input-vat', ['1310'], '1', ['0.00', null, null, '0.00', null, null]),
    ],
    warnings: [
      warning('vat.reconciliation-unavailable', 'The ledger was not compared with the return: the tax accounts have too many journal lines to read here.', 'reconciliation', 'ledger-readable'),
    ],
  }),
);

const AMEND = { command: 'vat.amend-return', reason: 'Amend the return for this period.', payload: null };

const novemberFiledLess = (warnings: unknown[]) =>
  toWire(
    report({
      to: '2026-11-30',
      periods: [
        period('2026-11-01', '2026-11-30', 'filed', 'amend', [
          check(OUTPUT, ['1017.00', '897.00', '1017.00', '1017.00', '0.00', '0.00', '0.10'], true),
          check(INPUT, ['609.60', '609.60', '609.60', '609.60', '0.00', '0.00', '0.06'], true),
        ]),
      ],
      totals: [total('output-vat', '1017.00', '897.00', '1017.00', '1017.00'), total('input-vat', '609.60', '609.60', '609.60', '609.60')],
      accounts: [
        accounts('output-vat', ['2410', '2411'], '-1', ['0.00', '1017.00', '-897.00', '120.00', '1017.00', '0.00']),
        accounts('input-vat', ['1310'], '1', ['0.00', '609.60', '-609.60', '0.00', '609.60', '0.00']),
      ],
      warnings,
    }),
  );

/** SRE9a: every check reconciles, but SI-9 was posted after November was filed. */
export const KMD_AMENDMENT_PENDING_JSON = novemberFiledLess([
  warning(
    'vat.amendment-pending',
    '1 document(s) posted after the KMD return for the period from 2026-11-01 was filed are not in an amendment yet.',
    'periods[0]',
    'tax-return-amended',
    { returnCode: 'KMD', periodStart: '2026-11-01', count: '1' },
    AMEND,
  ),
]);

/** SRE9e: every check reconciles, but the filed return differs from what the books declare now. */
export const KMD_FILED_DIFFERS_JSON = novemberFiledLess([
  warning(
    'vat.reconciliation-filed-differs',
    'The KMD return filed for the period from 2026-11-01 differs from what the books declare now.',
    'periods[0]',
    'filed-equals-declared',
    { returnCode: 'KMD', periodStart: '2026-11-01' },
    AMEND,
  ),
]);

/** SRE9f: a return without checks. */
export const VD_NO_CHECKS_JSON = toWire(
  report({
    returnCode: 'VD',
    returnLabels: VD_LABELS,
    periods: [period('2026-11-01', '2026-11-30', 'open', 'file', []), period('2026-12-01', '2026-12-31', 'open', 'none', [])],
    warnings: [warning('vat.reconciliation-no-checks', 'This return has no checks against the tax accounts, so nothing was compared.', 'reconciliation', 'return-has-checks')],
  }),
);

/** SRE3, SRE9: no period starts in the range. */
export const KMD_NO_PERIOD_JSON = toWire(
  report({
    from: '2026-11-10',
    to: '2026-11-20',
    warnings: [warning('vat.reconciliation-no-period', 'No period of this return starts in the range, so nothing was compared.', 'periods', 'range-has-period')],
  }),
);

/** SRG4b: false for a reason the web app does not know: no check fails and there is no warning. */
export const KMD_FALSE_WITHOUT_REASON_JSON = toWire({ ...(SR60 as Record<string, unknown>), periods: [DECEMBER], reconciles: false });

/**
 * Not a real reconciliation: every figure differs from every other one and no total is the sum of its rows, so a figure in
 * the wrong column, or one the page computed itself, shows. One warning per period.
 */
export const DISTINCT_FIGURES_JSON = toWire(
  report({
    periods: [
      period('2026-11-01', '2026-11-30', 'amended', 'amend', [check(OUTPUT, ['1101.01', '1102.02', '1103.03', '1104.04', '-2.15', '1.16', '0.17'], false)]),
      period('2026-12-01', '2026-12-31', 'filed', 'amend', [check(OUTPUT, ['2201.5', '2202.12', '2203.13', '2204.145', '-1.25', '-3.26', '0.27'], false)]),
    ],
    totals: [total('output-vat', '9301.31', '9302.32', '9303.33', '9304.34')],
    accounts: [accounts('output-vat', ['2410', '2411'], '-1', ['-401.41', '402.42', '-403.43', '404.44', '405.45', '-406.46'])],
    warnings: [
      warning('vat.amendment-pending', '2 document(s)', 'periods[0]', 'tax-return-amended', { returnCode: 'KMD', periodStart: '2026-11-01', count: '2' }, AMEND),
      warning('vat.reconciliation-filed-differs', 'The KMD return', 'periods[1]', 'filed-equals-declared', { returnCode: 'KMD', periodStart: '2026-12-01' }, AMEND),
    ],
  }),
);
