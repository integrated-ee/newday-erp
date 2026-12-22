/*
 * What the reporting routes answer for the examples of docs/specs/slice-4/reporting.md, as JSON text in the server's
 * serialization (ContractJson: camelCase, enums kebab-case, amounts as JSON numbers with the currency's decimals,
 * dates yyyy-MM-dd, nulls written). Used by the report page tests of docs/specs/reports-and-navigation-ui.md (#365).
 *
 * Amounts are written as their exact text (2500.00, not 2500): the web app must read them with parseJsonExact.
 */

/** A decimal written as its exact text in the JSON. */
class Dec {
  constructor(readonly text: string) {}
}

const d = (text: string) => new Dec(text);

/** A decimal for `toWire`, for fixtures kept in other files. */
export const wireDecimal = d;

/** JSON text where `Dec` values are written raw (as the server writes decimals). */
export function toWire(value: unknown): string {
  if (value instanceof Dec) return value.text;
  if (value === null) return 'null';
  if (Array.isArray(value)) return `[${value.map(toWire).join(',')}]`;
  if (typeof value === 'object') {
    return `{${Object.entries(value as Record<string, unknown>)
      .map(([k, v]) => `${JSON.stringify(k)}:${toWire(v)}`)
      .join(',')}}`;
  }
  return JSON.stringify(value);
}

const et = (text: string) => [{ language: 'et', text }];

/** The read instant of the runs below (a run without knownAt states the server's instant, R45). */
export const READ_INSTANT = '2026-05-01T10:00:00+00:00';

const ALL_ACCOUNTS = ['1000', '1200', '2100', '2410', '2900', '3000', '3100', '4000', '4100'];

interface QueryOptions {
  measure?: 'net' | 'debit' | 'credit' | 'formula';
  accounts?: string[];
  from?: string | null;
  to: string;
  flipSign?: boolean;
  operands?: { row: string; column: string }[];
  knownAt?: string | null;
}

function query(row: string, column: string, o: QueryOptions) {
  return {
    cell: { row, column },
    measure: o.measure ?? 'net',
    accounts: o.measure === 'formula' ? [] : (o.accounts ?? []),
    from: o.from ?? null,
    to: o.to,
    knownAt: o.knownAt === undefined ? READ_INSTANT : o.knownAt,
    dimensions: [],
    flipSign: o.flipSign ?? false,
    operands: o.operands ?? [],
  };
}

// ---- TB March (R20) ----------------------------------------------------------------------------------------------

const TB_COLUMNS = [
  { code: 'OPENING', label: 'Opening balance', type: 'opening-balance', from: null, to: '2026-02-28', translations: et('Algsaldo') },
  { code: 'DEBIT', label: 'Debit', type: 'debit', from: '2026-03-01', to: '2026-03-31', translations: et('Deebet') },
  { code: 'CREDIT', label: 'Credit', type: 'credit', from: '2026-03-01', to: '2026-03-31', translations: et('Kreedit') },
  { code: 'NET', label: 'Net change', type: 'net-change', from: '2026-03-01', to: '2026-03-31', translations: et('Muutus') },
  { code: 'CLOSING', label: 'Closing balance', type: 'balance', from: null, to: '2026-03-31', translations: et('Lõppsaldo') },
];

function tbCells(row: string, accounts: string[], amounts: [string, string, string, string, string]) {
  const [opening, debit, credit, net, closing] = amounts;
  return [
    { column: 'OPENING', amount: d(opening), query: query(row, 'OPENING', { accounts, to: '2026-02-28' }) },
    { column: 'DEBIT', amount: d(debit), query: query(row, 'DEBIT', { measure: 'debit', accounts, from: '2026-03-01', to: '2026-03-31' }) },
    { column: 'CREDIT', amount: d(credit), query: query(row, 'CREDIT', { measure: 'credit', accounts, from: '2026-03-01', to: '2026-03-31' }) },
    { column: 'NET', amount: d(net), query: query(row, 'NET', { accounts, from: '2026-03-01', to: '2026-03-31' }) },
    { column: 'CLOSING', amount: d(closing), query: query(row, 'CLOSING', { accounts, to: '2026-03-31' }) },
  ];
}

function tbAccountRow(account: string, name: string, amounts: [string, string, string, string, string]) {
  const code = `ACCOUNTS:${account}`;
  return { code, label: name, type: 'accounts', account, parent: 'ACCOUNTS', cells: tbCells(code, [account], amounts), translations: [] };
}

export const TB_MARCH = {
  code: 'TB',
  name: 'Trial balance',
  definitionVersion: 0,
  from: '2026-03-01',
  to: '2026-03-31',
  knownAt: READ_INSTANT,
  dimensions: [],
  currency: 'EUR',
  columns: TB_COLUMNS,
  rows: [
    tbAccountRow('1000', 'Bank', ['2500.00', '0.00', '0.00', '0.00', '2500.00']),
    tbAccountRow('1200', 'Receivables', ['0.00', '1240.00', '0.00', '1240.00', '1240.00']),
    tbAccountRow('2100', 'Payables', ['0.00', '0.00', '300.00', '-300.00', '-300.00']),
    tbAccountRow('2410', 'VAT payable', ['0.00', '0.00', '240.00', '-240.00', '-240.00']),
    tbAccountRow('2900', 'Share capital', ['-2500.00', '0.00', '0.00', '0.00', '-2500.00']),
    tbAccountRow('3000', 'Revenue', ['0.00', '0.00', '1000.00', '-1000.00', '-1000.00']),
    tbAccountRow('4000', 'Purchases', ['0.00', '300.00', '0.00', '300.00', '300.00']),
    { code: 'ACCOUNTS', label: 'Total', type: 'accounts', account: null, parent: null, cells: tbCells('ACCOUNTS', ALL_ACCOUNTS, ['0.00', '1540.00', '1540.00', '0.00', '0.00']), translations: et('Kokku') },
  ],
  journalPosition: 5,
  checks: { unmappedAccounts: [], accountsMappedTwice: [], unbalancedColumns: [] },
  translations: et('Proovibilanss'),
};

/** TB March as the server's JSON text. */
export const TB_MARCH_JSON = toWire(TB_MARCH);

/** The wire query of a TB March cell, as the result carries it. */
export function tbQuery(row: string, column: string): Record<string, unknown> {
  const found = TB_MARCH.rows.find((r) => r.code === row)!.cells.find((c) => c.column === column)!;
  return JSON.parse(toWire(found.query)) as Record<string, unknown>;
}

// ---- Explain (R50, R55) ------------------------------------------------------------------------------------------

/** Explain (ACCOUNTS:1200, CLOSING) of TB March (R50): one line, E2's line 0. */
export const EXPLAIN_1200_CLOSING_JSON = toWire({
  query: TB_MARCH.rows[1]!.cells[4]!.query,
  amount: d('1240.00'),
  accounts: [{ account: '1200', name: 'Receivables', amount: d('1240.00') }],
  lines: [{ sequence: 2, index: 0, postingDate: '2026-03-10', documentNo: 'INV-1', description: 'INV-1', account: '1200', amount: d('1240.00'), party: { kind: 'customer', id: 'C' } }],
  truncated: false,
});

/** Explain (ACCOUNTS, DEBIT) with at most 1 line (R55): truncated. */
export const EXPLAIN_TOTAL_DEBIT_TRUNCATED_JSON = toWire({
  query: TB_MARCH.rows[7]!.cells[1]!.query,
  amount: d('1540.00'),
  accounts: [
    { account: '1200', name: 'Receivables', amount: d('1240.00') },
    { account: '4000', name: 'Purchases', amount: d('300.00') },
  ],
  lines: [{ sequence: 2, index: 0, postingDate: '2026-03-10', documentNo: 'INV-1', description: 'INV-1', account: '1200', amount: d('1240.00'), party: { kind: 'customer', id: 'C' } }],
  truncated: true,
});

// ---- IS April (R21) ----------------------------------------------------------------------------------------------

function isCells(row: string, accounts: string[], period: string, ytd: string, flipSign: boolean) {
  return [
    { column: 'PERIOD', amount: d(period), query: query(row, 'PERIOD', { accounts, from: '2026-04-01', to: '2026-04-30', flipSign }) },
    { column: 'YTD', amount: d(ytd), query: query(row, 'YTD', { accounts, from: '2026-01-01', to: '2026-04-30', flipSign }) },
  ];
}

const IS_APRIL = {
  code: 'IS',
  name: 'Income statement',
  definitionVersion: 0,
  from: '2026-04-01',
  to: '2026-04-30',
  knownAt: READ_INSTANT,
  dimensions: [],
  currency: 'EUR',
  columns: [
    { code: 'PERIOD', label: 'Period', type: 'net-change', from: '2026-04-01', to: '2026-04-30', translations: et('Periood') },
    { code: 'YTD', label: 'Year to date', type: 'net-change', from: '2026-01-01', to: '2026-04-30', translations: et('Aasta algusest') },
  ],
  rows: [
    { code: 'INCOME:3000', label: 'Revenue', type: 'accounts', account: '3000', parent: 'INCOME', cells: isCells('INCOME:3000', ['3000'], '0.00', '1000.00', true), translations: [] },
    { code: 'INCOME', label: 'Income', type: 'accounts', account: null, parent: null, cells: isCells('INCOME', ['3000', '3100'], '0.00', '1000.00', true), translations: et('Tulud') },
    { code: 'EXPENSES:4000', label: 'Purchases', type: 'accounts', account: '4000', parent: 'EXPENSES', cells: isCells('EXPENSES:4000', ['4000'], '0.00', '300.00', false), translations: [] },
    { code: 'EXPENSES:4100', label: 'Salaries', type: 'accounts', account: '4100', parent: 'EXPENSES', cells: isCells('EXPENSES:4100', ['4100'], '800.00', '800.00', false), translations: [] },
    { code: 'EXPENSES', label: 'Expenses', type: 'accounts', account: null, parent: null, cells: isCells('EXPENSES', ['4000', '4100'], '800.00', '1100.00', false), translations: et('Kulud') },
    {
      code: 'RESULT',
      label: 'Result for the period',
      type: 'total',
      account: null,
      parent: null,
      cells: [
        { column: 'PERIOD', amount: d('-800.00'), query: query('RESULT', 'PERIOD', { measure: 'formula', from: '2026-04-01', to: '2026-04-30', operands: [{ row: 'INCOME', column: 'PERIOD' }, { row: 'EXPENSES', column: 'PERIOD' }] }) },
        { column: 'YTD', amount: d('-100.00'), query: query('RESULT', 'YTD', { measure: 'formula', from: '2026-01-01', to: '2026-04-30', operands: [{ row: 'INCOME', column: 'YTD' }, { row: 'EXPENSES', column: 'YTD' }] }) },
      ],
      translations: et('Perioodi tulem'),
    },
  ],
  journalPosition: 5,
  checks: { unmappedAccounts: [], accountsMappedTwice: [], unbalancedColumns: [] },
  translations: et('Kasumiaruanne'),
};

export const IS_APRIL_JSON = toWire(IS_APRIL);

/** The wire query of an IS April cell. */
export function isQuery(row: string, column: string): Record<string, unknown> {
  const found = IS_APRIL.rows.find((r) => r.code === row)!.cells.find((c) => c.column === column)!;
  return JSON.parse(toWire(found.query)) as Record<string, unknown>;
}

// ---- BS to 30 Apr (R22) ------------------------------------------------------------------------------------------

function bsCells(row: string, accounts: string[], balance: string, flipSign: boolean, formula?: string[]) {
  const operands = (column: string) => (formula ?? []).map((r) => ({ row: r, column }));
  return [
    { column: 'BALANCE', amount: d(balance), query: query(row, 'BALANCE', formula ? { measure: 'formula', to: '2026-04-30', operands: operands('BALANCE') } : { accounts, to: '2026-04-30', flipSign }) },
    { column: 'PRIOR', amount: d('0.00'), query: query(row, 'PRIOR', formula ? { measure: 'formula', to: '2025-04-30', operands: operands('PRIOR') } : { accounts, to: '2025-04-30', flipSign }) },
  ];
}

function balanceSheet(checks: { unmappedAccounts: string[]; accountsMappedTwice: string[]; unbalancedColumns: string[] }) {
  return {
    code: 'BS',
    name: 'Balance sheet',
    definitionVersion: 0,
    from: '2026-01-01',
    to: '2026-04-30',
    knownAt: READ_INSTANT,
    dimensions: [],
    currency: 'EUR',
    columns: [
      { code: 'BALANCE', label: 'Balance', type: 'balance', from: null, to: '2026-04-30', translations: et('Saldo') },
      { code: 'PRIOR', label: 'Prior year', type: 'balance', from: null, to: '2025-04-30', translations: et('Eelmine aasta') },
    ],
    rows: [
      { code: 'ASSETS:1000', label: 'Bank', type: 'accounts', account: '1000', parent: 'ASSETS', cells: bsCells('ASSETS:1000', ['1000'], '2940.00', false), translations: [] },
      { code: 'ASSETS', label: 'Assets', type: 'accounts', account: null, parent: null, cells: bsCells('ASSETS', ['1000', '1200'], '2940.00', false), translations: et('Varad') },
      { code: 'LIABILITIES:2100', label: 'Payables', type: 'accounts', account: '2100', parent: 'LIABILITIES', cells: bsCells('LIABILITIES:2100', ['2100'], '300.00', true), translations: [] },
      { code: 'LIABILITIES:2410', label: 'VAT payable', type: 'accounts', account: '2410', parent: 'LIABILITIES', cells: bsCells('LIABILITIES:2410', ['2410'], '240.00', true), translations: [] },
      { code: 'LIABILITIES', label: 'Liabilities', type: 'accounts', account: null, parent: null, cells: bsCells('LIABILITIES', ['2100', '2410'], '540.00', true), translations: et('Kohustused') },
      { code: 'EQUITY:2900', label: 'Share capital', type: 'accounts', account: '2900', parent: 'EQUITY', cells: bsCells('EQUITY:2900', ['2900'], '2500.00', true), translations: [] },
      { code: 'EQUITY', label: 'Equity', type: 'accounts', account: null, parent: null, cells: bsCells('EQUITY', ['2900'], '2500.00', true), translations: et('Omakapital') },
      { code: 'RESULT', label: 'Result', type: 'accounts', account: null, parent: null, cells: bsCells('RESULT', ['3000', '3100', '4000', '4100'], '-100.00', true), translations: et('Tulem') },
      { code: 'LIAB_EQUITY', label: 'Liabilities and equity', type: 'total', account: null, parent: null, cells: bsCells('LIAB_EQUITY', [], '2940.00', false, ['LIABILITIES', 'EQUITY', 'RESULT']), translations: et('Kohustused ja omakapital') },
    ],
    journalPosition: 5,
    checks,
    translations: et('Bilanss'),
  };
}

export const BS_APRIL_JSON = toWire(balanceSheet({ unmappedAccounts: [], accountsMappedTwice: [], unbalancedColumns: [] }));

/** BS to 30 Apr with every check failing (RN15). */
export const BS_APRIL_CHECKS_JSON = toWire(balanceSheet({ unmappedAccounts: ['5000'], accountsMappedTwice: ['1200'], unbalancedColumns: ['PRIOR'] }));

// ---- A saved definition with a heading, an expanded row, formulas and an empty cell (RN13, RN14) -------------------

export const OPT_MARCH_JSON = toWire({
  code: 'OPT',
  name: 'Options',
  definitionVersion: 1,
  from: '2026-03-01',
  to: '2026-03-31',
  knownAt: READ_INSTANT,
  dimensions: [],
  currency: 'EUR',
  columns: [{ code: 'P', label: 'Period', type: 'net-change', from: '2026-03-01', to: '2026-03-31', translations: [] }],
  rows: [
    { code: 'H1', label: 'Operations', type: 'heading', account: null, parent: null, cells: [], translations: [] },
    { code: 'SAL:3000', label: 'Revenue', type: 'accounts', account: '3000', parent: 'SAL', cells: [{ column: 'P', amount: d('1000.00'), query: query('SAL:3000', 'P', { accounts: ['3000'], from: '2026-03-01', to: '2026-03-31', flipSign: true }) }], translations: [] },
    { code: 'SAL', label: 'Sales', type: 'accounts', account: null, parent: null, cells: [{ column: 'P', amount: d('1000.00'), query: query('SAL', 'P', { accounts: ['3000', '3100'], from: '2026-03-01', to: '2026-03-31', flipSign: true }) }], translations: [] },
    { code: 'EXP', label: 'Expenses', type: 'accounts', account: null, parent: null, cells: [{ column: 'P', amount: d('300.00'), query: query('EXP', 'P', { accounts: ['4000', '4100'], from: '2026-03-01', to: '2026-03-31' }) }], translations: [] },
    { code: 'NET', label: 'Net', type: 'formula', account: null, parent: null, cells: [{ column: 'P', amount: d('700.00'), query: query('NET', 'P', { measure: 'formula', from: '2026-03-01', to: '2026-03-31', operands: [{ row: 'SAL', column: 'P' }, { row: 'EXP', column: 'P' }] }) }], translations: [] },
    { code: 'RAW', label: 'Ratio', type: 'formula', account: null, parent: null, cells: [{ column: 'P', amount: null, query: query('RAW', 'P', { measure: 'formula', from: '2026-03-01', to: '2026-03-31', operands: [{ row: 'NET', column: 'P' }] }) }], translations: [] },
  ],
  journalPosition: 5,
  checks: { unmappedAccounts: [], accountsMappedTwice: [], unbalancedColumns: [] },
  translations: [],
});

// ---- The catalogue (RN1) -----------------------------------------------------------------------------------------

export const CATALOG_JSON = toWire([
  { kind: 'statement', code: 'TB', name: 'Trial balance', translations: et('Proovibilanss'), parameters: 'period' },
  { kind: 'statement', code: 'BS', name: 'Balance sheet', translations: et('Bilanss'), parameters: 'as-of' },
  { kind: 'statement', code: 'IS', name: 'Income statement', translations: et('Kasumiaruanne'), parameters: 'period' },
  { kind: 'gl-detail', code: null, name: 'G/L detail', translations: et('Pearaamatu kanded'), parameters: 'period' },
  { kind: 'aged-receivables', code: null, name: 'Aged receivables', translations: et('Nõuete vanuseline analüüs'), parameters: 'as-of' },
  { kind: 'aged-payables', code: null, name: 'Aged payables', translations: et('Võlgade vanuseline analüüs'), parameters: 'as-of' },
  { kind: 'vat-reconciliation', code: null, name: 'VAT reconciliation', translations: et('Käibemaksu võrdlus'), parameters: 'period' },
  { kind: 'statement', code: 'PL', name: 'Profit and loss', translations: [], parameters: 'period' },
]);

// ---- G/L detail (R60, R61, R62) ----------------------------------------------------------------------------------

const PAY1_BANK = { sequence: 4, index: 0, postingDate: '2026-04-02', documentNo: 'PAY-1', description: 'PAY-1', amount: d('1240.00'), balance: d('3740.00'), party: null };
const SAL1_BANK = { sequence: 5, index: 1, postingDate: '2026-04-15', documentNo: 'SAL-1', description: 'SAL-1', amount: d('-800.00'), balance: d('2940.00'), party: null };
const INV1_RECEIVABLES = { sequence: 2, index: 0, postingDate: '2026-03-10', documentNo: 'INV-1', description: 'INV-1', amount: d('1240.00'), balance: d('1240.00'), party: { kind: 'customer', id: 'C' } };
const PAY1_RECEIVABLES = { sequence: 4, index: 1, postingDate: '2026-04-02', documentNo: 'PAY-1', description: 'PAY-1', amount: d('-1240.00'), balance: d('0.00'), party: { kind: 'customer', id: 'C' } };

const bank = (lines: unknown[]) => ({ account: '1000', name: 'Bank', opening: d('2500.00'), debit: d('1240.00'), credit: d('800.00'), closing: d('2940.00'), lines });
const receivables = (lines: unknown[]) => ({ account: '1200', name: 'Receivables', opening: d('0.00'), debit: d('1240.00'), credit: d('1240.00'), closing: d('0.00'), lines });

/** G/L detail 1 Mar–30 Apr, accounts 1000..1999, one page (R60). */
export const GL_MARCH_APRIL_JSON = toWire({
  from: '2026-03-01',
  to: '2026-04-30',
  accounts: [bank([PAY1_BANK, SAL1_BANK]), receivables([INV1_RECEIVABLES, PAY1_RECEIVABLES])],
  next: null,
  journalPosition: 5,
});

/** The same in two pages (R62): page 1 ends inside 1000; every page carries the same totals. */
export const GL_PAGE_1_JSON = toWire({ from: '2026-03-01', to: '2026-04-30', accounts: [bank([PAY1_BANK])], next: 'cursor-1', journalPosition: 5 });
export const GL_PAGE_2_JSON = toWire({
  from: '2026-03-01',
  to: '2026-04-30',
  accounts: [bank([SAL1_BANK]), receivables([INV1_RECEIVABLES, PAY1_RECEIVABLES])],
  next: null,
  journalPosition: 5,
});

/** G/L detail March (R61): 1000 has a balance and no lines in the period. */
export const GL_MARCH_JSON = toWire({
  from: '2026-03-01',
  to: '2026-03-31',
  accounts: [
    { account: '1000', name: 'Bank', opening: d('2500.00'), debit: d('0.00'), credit: d('0.00'), closing: d('2500.00'), lines: [] },
    { account: '1200', name: 'Receivables', opening: d('0.00'), debit: d('1240.00'), credit: d('0.00'), closing: d('1240.00'), lines: [INV1_RECEIVABLES] },
  ],
  next: null,
  journalPosition: 5,
});

export const GL_EMPTY_JSON = toWire({ from: '2026-03-01', to: '2026-03-31', accounts: [], next: null, journalPosition: 0 });

// ---- Aged (R70, R74, R75, R76, R77) ------------------------------------------------------------------------------

const BUCKETS_30_60_90 = [
  { code: 'not-due', label: 'Not due', fromDays: null, toDays: null },
  { code: '1-30', label: '1–30', fromDays: 1, toDays: 30 },
  { code: '31-60', label: '31–60', fromDays: 31, toDays: 60 },
  { code: '61-90', label: '61–90', fromDays: 61, toDays: 90 },
  { code: 'over-90', label: 'Over 90', fromDays: 91, toDays: null },
];

const SI1 = { documentNo: 'SI-1', kind: 'sales-invoice', account: '1200', postingDate: '2026-11-05', dueDate: '2026-11-19', daysOverdue: 11, bucket: 1, currency: 'EUR', remaining: d('234.00'), remainingAccounting: d('234.00') };
const SI3 = { documentNo: 'SI-3', kind: 'sales-invoice', account: '1200', postingDate: '2026-11-25', dueDate: '2026-12-09', daysOverdue: 0, bucket: 0, currency: 'EUR', remaining: d('124.00'), remainingAccounting: d('124.00') };
const SI2 = { documentNo: 'SI-2', kind: 'sales-invoice', account: '1200', postingDate: '2026-09-01', dueDate: '2026-09-15', daysOverdue: 76, bucket: 3, currency: 'EUR', remaining: d('124.00'), remainingAccounting: d('124.00') };

function receivablesReport(control: { ledger: string; aged: string; difference: string }) {
  return {
    kind: 'receivables',
    asOf: '2026-11-30',
    currency: 'EUR',
    buckets: BUCKETS_30_60_90,
    parties: [
      { party: { kind: 'customer', id: 'C' }, name: 'Acme OÜ', amounts: [d('124.00'), d('234.00'), d('0.00'), d('0.00'), d('0.00')], total: d('358.00'), items: [SI1, SI3] },
      { party: { kind: 'customer', id: 'D' }, name: 'Beta AS', amounts: [d('0.00'), d('0.00'), d('0.00'), d('124.00'), d('0.00')], total: d('124.00'), items: [SI2] },
    ],
    totals: [d('124.00'), d('234.00'), d('0.00'), d('124.00'), d('0.00')],
    total: d('482.00'),
    controlAccounts: [{ account: '1200', ledger: d(control.ledger), aged: d(control.aged), difference: d(control.difference) }],
  };
}

/** Aged receivables as of 30 Nov (R70). */
export const AGED_RECEIVABLES_JSON = toWire(receivablesReport({ ledger: '482.00', aged: '482.00', difference: '0.00' }));

/** R77: a posting on 1200 without an open item: the ledger and the aged items differ by 50.00. */
export const AGED_RECEIVABLES_DIFFERENCE_JSON = toWire(receivablesReport({ ledger: '532.00', aged: '482.00', difference: '50.00' }));

/** R75: Beta AS also owes SI-4 in USD: 62.00 USD, 57.04 EUR, 11 days. */
export const AGED_RECEIVABLES_USD_JSON = toWire({
  ...receivablesReport({ ledger: '539.04', aged: '539.04', difference: '0.00' }),
  parties: [
    { party: { kind: 'customer', id: 'C' }, name: 'Acme OÜ', amounts: [d('124.00'), d('234.00'), d('0.00'), d('0.00'), d('0.00')], total: d('358.00'), items: [SI1, SI3] },
    {
      party: { kind: 'customer', id: 'D' },
      name: 'Beta AS',
      amounts: [d('0.00'), d('57.04'), d('0.00'), d('124.00'), d('0.00')],
      total: d('181.04'),
      items: [SI2, { documentNo: 'SI-4', kind: 'sales-invoice', account: '1200', postingDate: '2026-11-05', dueDate: '2026-11-19', daysOverdue: 11, bucket: 1, currency: 'USD', remaining: d('62.00'), remainingAccounting: d('57.04') }],
    },
  ],
  totals: [d('124.00'), d('291.04'), d('0.00'), d('124.00'), d('0.00')],
  total: d('539.04'),
});

/** R76: buckets [15, 45]. */
export const AGED_RECEIVABLES_15_45_JSON = toWire({
  kind: 'receivables',
  asOf: '2026-11-30',
  currency: 'EUR',
  buckets: [
    { code: 'not-due', label: 'Not due', fromDays: null, toDays: null },
    { code: '1-15', label: '1–15', fromDays: 1, toDays: 15 },
    { code: '16-45', label: '16–45', fromDays: 16, toDays: 45 },
    { code: 'over-45', label: 'Over 45', fromDays: 46, toDays: null },
  ],
  parties: [
    { party: { kind: 'customer', id: 'C' }, name: 'Acme OÜ', amounts: [d('124.00'), d('234.00'), d('0.00'), d('0.00')], total: d('358.00'), items: [{ ...SI1, bucket: 1 }, SI3] },
    { party: { kind: 'customer', id: 'D' }, name: 'Beta AS', amounts: [d('0.00'), d('0.00'), d('0.00'), d('124.00')], total: d('124.00'), items: [{ ...SI2, bucket: 3 }] },
  ],
  totals: [d('124.00'), d('234.00'), d('0.00'), d('124.00')],
  total: d('482.00'),
  controlAccounts: [{ account: '1200', ledger: d('482.00'), aged: d('482.00'), difference: d('0.00') }],
});

/** Aged payables as of 30 Nov (R74). */
export const AGED_PAYABLES_JSON = toWire({
  kind: 'payables',
  asOf: '2026-11-30',
  currency: 'EUR',
  buckets: BUCKETS_30_60_90,
  parties: [
    {
      party: { kind: 'vendor', id: 'V' },
      name: 'Tarnija AS',
      amounts: [d('0.00'), d('600.00'), d('0.00'), d('0.00'), d('0.00')],
      total: d('600.00'),
      items: [{ documentNo: 'PI-1', kind: 'purchase-invoice', account: '2100', postingDate: '2026-11-05', dueDate: '2026-11-19', daysOverdue: 11, bucket: 1, currency: 'EUR', remaining: d('600.00'), remainingAccounting: d('600.00') }],
    },
  ],
  totals: [d('0.00'), d('600.00'), d('0.00'), d('0.00'), d('0.00')],
  total: d('600.00'),
  controlAccounts: [{ account: '2100', ledger: d('600.00'), aged: d('600.00'), difference: d('0.00') }],
});
