import { createHash } from 'node:crypto';
import { toWire, wireDecimal } from './reportFixtures.ts';

/*
 * The generic annual report T-AR of docs/specs/annual-report.md (Givens, #89) as the server answers it, as JSON text: the
 * list, the report (AR1, AR30, AR41, AR42) and the mapping. The amounts are the spec's own; this small calculator only
 * lets the fake client and the mock server answer a changed mapping, entered comparatives, a posting and a filing. It is
 * written apart from the page's `computeTotals`, with the totals spelled out, so the tests compare two calculations.
 */

export const AR_DEFINITION = 'T-AR';
export const AR_START = '2026-01-01';
export const AR_END = '2026-12-31';
export const AR_ON = '2027-03-15';
export const AR_FILE_NAME = 't-TEST-0001-2026.xbrl';
export const AR_READ_AT = '2027-03-15T10:00:00+00:00';

type Category = 'asset' | 'liability' | 'equity' | 'income' | 'expense';

/** An account with its 2026 net in cents (debit positive) and T-AR's default line. */
export interface ArAccount {
  no: string;
  name: string;
  category: Category;
  net: number;
  defaultLine: string | null;
  /** The prior fiscal year's net in the books, in cents; left out when the books have none. */
  priorNet?: number;
}

export interface ArFiling {
  filingNo: number;
  on: string;
  fileName: string;
  mediaType: string;
  content: string;
  sha256: string;
}

/** What the answers are computed from. */
export interface ArWorld {
  accounts: ArAccount[];
  /** The company's rows, by account. */
  mapping: Record<string, string>;
  /** The hashes of the filings of another definition of the same year, oldest first; T-AR's filings are `filings`. */
  otherFilings?: { definition: string; sha256: string }[];
  /** Entered comparatives in cents, by line; null for none. */
  comparatives: { priorStart: string; amounts: Record<string, number> } | null;
  filings: ArFiling[];
}

/** The spec's Givens: E1–E5 and E7 on the reporting chart. */
export function arGivens(): ArWorld {
  return {
    accounts: [
      { no: '1000', name: 'Bank', category: 'asset', net: 294000, defaultLine: 'CASH' },
      { no: '1200', name: 'Receivables', category: 'asset', net: 62000, defaultLine: 'RECEIVABLES' },
      { no: '2100', name: 'Payables', category: 'liability', net: -30000, defaultLine: 'PAYABLES' },
      { no: '2410', name: 'VAT', category: 'liability', net: -36000, defaultLine: 'PAYABLES' },
      { no: '2900', name: 'Capital', category: 'equity', net: -250000, defaultLine: 'CAPITAL' },
      { no: '2950', name: 'Retained earnings', category: 'equity', net: 0, defaultLine: 'RETAINED' },
      { no: '3000', name: 'Revenue', category: 'income', net: -150000, defaultLine: 'REVENUE' },
      { no: '3100', name: 'Other income', category: 'income', net: 0, defaultLine: 'OTHER_INCOME' },
      { no: '4000', name: 'Purchases', category: 'expense', net: 30000, defaultLine: 'MATERIALS' },
      { no: '4100', name: 'Salaries', category: 'expense', net: 80000, defaultLine: 'STAFF' },
    ],
    mapping: {},
    comparatives: null,
    filings: [],
  };
}

/** AR30: account 1700 Equipment +100.00 against the bank, and no line for it. */
export function arUnmapped(): ArWorld {
  const world = arGivens();
  world.accounts.splice(2, 0, { no: '1700', name: 'Equipment', category: 'asset', net: 10000, defaultLine: null });
  arPost(world, '1000', -10000);
  return world;
}

/** AR40's amounts, in cents. */
export const AR40: Record<string, number> = { CASH: 90000, PAYABLES: 20000, CAPITAL: 250000, RETAINED: -190000, RESULT: 10000, REVENUE: 100000, MATERIALS: -90000 };

export function arPost(world: ArWorld, no: string, cents: number): void {
  const account = world.accounts.find((a) => a.no === no);
  if (!account) throw new Error(`No account ${no} in the fixture.`);
  account.net += cents;
}

/** A 31 Dec posting that changes the file: 4100 +50.00 / 1000 −50.00 (AR68, AR72). */
export function arLatePosting(world: ArWorld): void {
  arPost(world, '4100', 5000);
  arPost(world, '1000', -5000);
}

interface LineDef {
  code: string;
  en: string;
  et: string;
  kind: 'mapped' | 'total' | 'year-result';
  sign?: 'debit' | 'credit';
  formula?: string;
  operands?: string[];
  required?: boolean;
}

const BS: LineDef[] = [
  { code: 'CASH', en: 'Cash', et: 'Raha', kind: 'mapped', sign: 'debit' },
  { code: 'RECEIVABLES', en: 'Receivables', et: 'Nõuded', kind: 'mapped', sign: 'debit' },
  { code: 'ASSETS', en: 'Total assets', et: 'Varad kokku', kind: 'total', formula: 'CASH + RECEIVABLES', operands: ['CASH', 'RECEIVABLES'], required: true },
  { code: 'PAYABLES', en: 'Payables', et: 'Võlad', kind: 'mapped', sign: 'credit' },
  { code: 'CAPITAL', en: 'Share capital', et: 'Osakapital', kind: 'mapped', sign: 'credit' },
  { code: 'RETAINED', en: 'Retained earnings', et: 'Eelmiste perioodide kasum', kind: 'mapped', sign: 'credit' },
  { code: 'RESULT', en: 'Result for the year', et: 'Aruandeaasta tulemus', kind: 'year-result', sign: 'credit' },
  { code: 'EQUITY', en: 'Total equity', et: 'Omakapital kokku', kind: 'total', formula: 'CAPITAL + RETAINED + RESULT', operands: ['CAPITAL', 'RETAINED', 'RESULT'] },
  { code: 'LIAB_EQ', en: 'Total liabilities and equity', et: 'Kohustised ja omakapital kokku', kind: 'total', formula: 'PAYABLES + EQUITY', operands: ['PAYABLES', 'EQUITY'], required: true },
];

const IS: LineDef[] = [
  { code: 'REVENUE', en: 'Revenue', et: 'Müügitulu', kind: 'mapped', sign: 'credit' },
  { code: 'OTHER_INCOME', en: 'Other income', et: 'Muud tulud', kind: 'mapped', sign: 'credit' },
  { code: 'MATERIALS', en: 'Materials', et: 'Kaubad ja materjalid', kind: 'mapped', sign: 'credit' },
  { code: 'STAFF', en: 'Staff costs', et: 'Tööjõukulud', kind: 'mapped', sign: 'credit' },
  { code: 'PROFIT', en: 'Profit for the year', et: 'Aruandeaasta kasum', kind: 'total', formula: 'REVENUE + OTHER_INCOME + MATERIALS + STAFF', operands: ['REVENUE', 'OTHER_INCOME', 'MATERIALS', 'STAFF'], required: true },
];

/** The lines the Comparatives tab asks for: Mapped and YearResult, in order, with their English and Estonian labels. */
export const AR_ENTRY_LINES = [...BS, ...IS].filter((l) => l.kind !== 'total').map(({ code, en, et }) => ({ code, en, et }));

type Amounts = Record<string, number>;

/** The totals, written out. */
function withTotals(a: Amounts): Amounts {
  const v = (code: string) => a[code] ?? 0;
  const equity = v('CAPITAL') + v('RETAINED') + v('RESULT');
  return {
    ...a,
    ASSETS: v('CASH') + v('RECEIVABLES'),
    EQUITY: equity,
    LIAB_EQ: v('PAYABLES') + equity,
    PROFIT: v('REVENUE') + v('OTHER_INCOME') + v('MATERIALS') + v('STAFF'),
  };
}

const lineOf = (world: ArWorld, account: ArAccount) => world.mapping[account.no] ?? account.defaultLine;

const text = (cents: number) => `${cents < 0 ? '-' : ''}${Math.floor(Math.abs(cents) / 100)}.${String(Math.abs(cents) % 100).padStart(2, '0')}`;

function currentAmounts(world: ArWorld): Amounts {
  const amounts: Amounts = {};
  for (const account of world.accounts) {
    const line = lineOf(world, account);
    if (line === null) continue;
    const debit = [...BS, ...IS].find((l) => l.code === line)?.sign === 'debit';
    amounts[line] = (amounts[line] ?? 0) + (debit ? account.net : -account.net);
  }
  amounts.RESULT = (amounts.RESULT ?? 0) - world.accounts.filter((a) => a.category === 'income' || a.category === 'expense').reduce((sum, a) => sum + a.net, 0);
  return withTotals(amounts);
}

const ERROR = (code: string, message: string, field: string, rule: string, args: Record<string, string>, suggestion: unknown = null) => ({ code, message, field, rule, args, suggestion });

/** An entered column that does not balance (AR42). */
function checkErrors(amounts: Amounts, column: string) {
  return (
    [
      ['balance-sheet-balances', 'ASSETS', 'LIAB_EQ'],
      ['result-matches', 'RESULT', 'PROFIT'],
    ] as const
  ).flatMap(([check, l, r]) => {
    const left = amounts[l] ?? 0;
    const right = amounts[r] ?? 0;
    if (left === right) return [];
    return [ERROR('annual-report.check-failed', `Check ${check} fails.`, 'statements', check, { check, column, left: text(left), right: text(right), difference: text(left - right) })];
  });
}

const leg = (row: string, accounts: string[], from: string | null, to: string, flipSign: boolean, closingEntries: 'include' | 'exclude') => ({
  cell: { row, column: 'current' },
  measure: 'net',
  accounts,
  from,
  to,
  knownAt: AR_READ_AT,
  dimensions: [],
  flipSign,
  operands: [],
  closingEntries,
});

function legs(world: ArWorld, line: LineDef, balanceSheet: boolean) {
  if (line.kind === 'total') return [];
  const flip = line.sign === 'credit';
  const accounts = world.accounts.filter((a) => lineOf(world, a) === line.code).map((a) => a.no);
  if (line.kind === 'year-result') return [leg(line.code, world.accounts.filter((a) => a.category === 'income' || a.category === 'expense').map((a) => a.no), AR_START, AR_END, true, 'exclude')];
  return balanceSheet
    ? [leg(line.code, accounts, null, '2025-12-31', flip, 'include'), leg(line.code, accounts, AR_START, AR_END, flip, 'exclude')]
    : [leg(line.code, accounts, AR_START, AR_END, flip, 'exclude')];
}

/** The file of the world's report, or null when it has errors. The same world gives the same bytes. */
export function arFile(world: ArWorld): Omit<ArFiling, 'filingNo' | 'on'> | null {
  const report = compute(world);
  if (report.errors.length > 0) return null;
  const facts = [...BS, ...IS].flatMap((l) => [`  <t:${l.code} contextRef="CY">${text(report.current[l.code] ?? 0)}</t:${l.code}>`, ...(report.prior ? [`  <t:${l.code} contextRef="PY">${text(report.prior[l.code] ?? 0)}</t:${l.code}>`] : [])]);
  const content = `<?xml version="1.0" encoding="UTF-8"?>\n<xbrli:xbrl>\n${facts.join('\n')}\n</xbrli:xbrl>\n`;
  return { fileName: AR_FILE_NAME, mediaType: 'application/xml', content, sha256: `sha256:${createHash('sha256').update(content, 'utf8').digest('hex')}` };
}

function compute(world: ArWorld) {
  const current = currentAmounts(world);
  const prior = world.comparatives ? withTotals(world.comparatives.amounts) : null;
  const unmapped = world.accounts.filter((a) => a.net !== 0 && lineOf(world, a) === null);
  const errors = [
    ...unmapped.map((a) =>
      ERROR(
        'annual-report.account-unmapped',
        `Account ${a.no} ${a.name} feeds no line.`,
        'mapping',
        'account-mapped',
        { account: a.no, name: a.name, amount: text(a.net), column: 'current' },
        { command: 'annual-report.set-mapping', reason: 'Map the account to a line.', values: { definition: AR_DEFINITION, account: a.no } },
      ),
    ),
    ...(unmapped.length > 0 ? [] : checkErrors(current, 'current')),
    ...(prior ? checkErrors(prior, 'prior') : []),
  ];
  return { current, prior, errors };
}

/** `GET /annual-reports/T-AR/2026-01-01?on=…`. */
export function arPreviewJson(world: ArWorld, on: string = AR_ON): string {
  const { current, prior, errors } = compute(world);
  const warnings = [
    world.comparatives
      ? ERROR('annual-report.comparatives-entered', 'The prior year is shown as entered.', 'fiscalYearStart', 'comparatives', { priorStart: world.comparatives.priorStart })
      : ERROR('annual-report.no-comparatives', 'The report has no comparatives for the prior year.', 'fiscalYearStart', 'comparatives', {}),
    ERROR('annual-report.year-not-closed', 'The fiscal year is not closed yet.', 'fiscalYearStart', 'year-closed', { start: AR_START }),
  ];
  const statement = (code: string, en: string, et: string, kind: string, lines: LineDef[]) => ({
    code,
    labels: { en, et },
    kind,
    lines: lines.map((l) => ({
      code: l.code,
      labels: { en: l.en, et: l.et },
      element: `t:${l.code}`,
      kind: l.kind,
      sign: l.sign ?? 'debit',
      required: l.required ?? false,
      current: { value: wireDecimal(text(current[l.code] ?? 0)), legs: legs(world, l, code === 'BS') },
      prior: prior ? { value: wireDecimal(text(prior[l.code] ?? 0)), legs: [] } : null,
      operands: l.operands ?? [],
      members: [],
      formula: l.formula ?? null,
    })),
  });
  return toWire({
    definition: AR_DEFINITION,
    version: '2020-01-01',
    taxonomy: 'test-2020',
    on,
    fiscalYear: { start: AR_START, end: AR_END },
    priorYear: world.comparatives ? { start: world.comparatives.priorStart, end: '2025-12-31', source: 'entered' } : { start: null, end: null, source: 'none' },
    statements: [statement('BS', 'Balance sheet', 'Bilanss', 'balance-at-end', BS), statement('IS', 'Income statement', 'Kasumiaruanne', 'change-over-year', IS)],
    errors,
    warnings,
    file: arFile(world),
    journalPosition: 7,
    readAt: AR_READ_AT,
    checks: [
      { code: 'balance-sheet-balances', left: 'ASSETS', right: 'LIAB_EQ' },
      { code: 'result-matches', left: 'RESULT', right: 'PROFIT' },
    ],
  });
}

/** `GET /annual-reports`: T-AR (and more definitions when a test needs a choice), the years newest first. */
export function arListJson(world: ArWorld, moreDefinitions: { code: string; en: string; et: string }[] = []): string {
  const definition = (code: string, en: string, et: string) => ({ code, labels: { en, et }, versions: [{ validFrom: '2020-01-01', taxonomy: 'test-2020' }] });
  const year = (start: string, end: string, ended: boolean, filings: ArFiling[], others: { definition: string; sha256: string }[] = []) => ({
    start,
    end,
    ended,
    ledgerStatus: 'open',
    filings: [
      ...filings.map((f) => ({ definition: AR_DEFINITION, filingNo: f.filingNo, on: f.on, sha256: f.sha256 })),
      ...others.map((f, i) => ({ definition: f.definition, filingNo: i + 1, on: AR_ON, sha256: f.sha256 })),
    ],
    latestHash: others.at(-1)?.sha256 ?? filings.at(-1)?.sha256 ?? null,
  });
  return toWire({
    definitions: [definition(AR_DEFINITION, 'Test annual report', 'Test majandusaasta aruanne'), ...moreDefinitions.map((d) => definition(d.code, d.en, d.et))],
    fiscalYears: [year('2027-01-01', '2027-12-31', false, []), year(AR_START, AR_END, true, world.filings, world.otherFilings), year('2025-01-01', '2025-12-31', true, [])],
  });
}

/** `GET /annual-reports/T-AR/mapping?fiscalYearStart=2026-01-01`. */
export function arMappingJson(world: ArWorld): string {
  return toWire({
    definition: AR_DEFINITION,
    version: '2020-01-01',
    fiscalYearStart: AR_START,
    accounts: world.accounts.map((a) => ({
      account: a.no,
      name: a.name,
      category: a.category,
      line: lineOf(world, a),
      source: world.mapping[a.no] !== undefined ? 'company' : a.defaultLine !== null ? 'default' : 'none',
      companyLine: world.mapping[a.no] ?? null,
      current: wireDecimal(text(a.net)),
      prior: a.priorNet === undefined ? null : wireDecimal(text(a.priorNet)),
      unmappedWithAmount: a.net !== 0 && lineOf(world, a) === null,
    })),
  });
}

/** Cents as the wire's text, e.g. `-1900.00`. */
export const arText = text;

/** Exact decimal text as cents (for the mock's commands). */
export function arCents(value: unknown): number {
  const m = /^(-?)(\d+)(?:\.(\d{1,2})0*)?$/.exec(String(value).trim());
  if (!m) throw new Error(`Not an amount: ${String(value)}`);
  const cents = Number(m[2]) * 100 + Number((m[3] ?? '').padEnd(2, '0') || '0');
  return m[1] ? -cents : cents;
}

/** What `annual-report.record-filing` would store for the world's file; null when the report has errors. */
export function arNextFiling(world: ArWorld, on: string): ArFiling | null {
  const file = arFile(world);
  return file && { filingNo: world.filings.length + 1, on, ...file };
}

/** What a command did: its events in the web's flattened form, or its errors (nothing changed). */
export interface ArOutcome {
  events: { type: string; stream: string; data: Record<string, unknown> }[];
  errors: ReturnType<typeof ERROR>[];
  /** Writes it to the world; a simulation leaves it out. */
  apply: () => void;
}

const refusedOutcome = (...errors: ReturnType<typeof ERROR>[]): ArOutcome => ({ events: [], errors, apply: () => {} });

/** The three commands of the annual report as the server answers them; null for another command. */
export function arRun(world: ArWorld, command: string, payload: Record<string, unknown>): ArOutcome | null {
  const list = (value: unknown) => (Array.isArray(value) ? (value as Record<string, unknown>[]) : []);
  if (command === 'annual-report.set-mapping') {
    const mapping = { ...world.mapping };
    for (const row of list(payload.rows)) {
      const account = String(row.account);
      if (typeof row.line === 'string') mapping[account] = row.line;
      else delete mapping[account];
    }
    const rows = Object.entries(mapping)
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([account, line]) => ({ account, line }));
    return {
      events: [{ type: 'record.saved', stream: `annual-report.mapping/demo:${AR_DEFINITION}`, data: { rows } }],
      errors: [],
      apply: () => {
        world.mapping = mapping;
      },
    };
  }
  if (command === 'annual-report.set-comparatives') {
    const amounts = Object.fromEntries(list(payload.amounts).map((a) => [String(a.line), arCents(a.amount)]));
    const priorStart = String(payload.priorStart);
    return {
      events: [
        {
          type: 'record.saved',
          stream: `annual-report.comparatives/demo:${AR_DEFINITION}:${AR_START}`,
          data: { priorStart, priorEnd: '2025-12-31', amounts: Object.entries(amounts).map(([line, cents]) => ({ line, amount: text(cents) })) },
        },
      ],
      errors: [],
      apply: () => {
        world.comparatives = Object.keys(amounts).length > 0 ? { priorStart, amounts } : null;
      },
    };
  }
  if (command === 'annual-report.record-filing') {
    const on = String(payload.on);
    if (on <= AR_END) return refusedOutcome(ERROR('annual-report.year-not-ended', 'The fiscal year has not ended yet.', 'on', 'year-ended', { end: AR_END, on }));
    const { errors } = compute(world);
    const filing = arNextFiling(world, on);
    if (errors.length > 0 || filing === null) return refusedOutcome(...errors);
    if (payload.expectedHash !== filing.sha256) {
      return refusedOutcome(ERROR('annual-report.file-changed', "The report's file has changed.", 'expectedHash', 'file-unchanged', { expected: String(payload.expectedHash), actual: filing.sha256 }));
    }
    return {
      events: [
        {
          type: 'annual-report.filed-by-hand',
          stream: `annual-report.year/demo:${AR_DEFINITION}:${AR_START}`,
          data: { definition: AR_DEFINITION, version: '2020-01-01', fiscalYearStart: AR_START, fiscalYearEnd: AR_END, ...filing },
        },
      ],
      errors: [],
      apply: () => {
        world.filings = [...world.filings, filing];
      },
    };
  }
  return null;
}
