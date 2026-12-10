/*
 * The server's JSON for docs/specs/home-key-figures.md (#403): `GET /home/key-figures` as KeyFiguresService answers
 * HK10–HK18 (HK-data as of 3 Dec 2026), HK40 (the same without reporting.read) and HK21 (a company with only its
 * chart), serialized as ContractJson writes the C# records (camelCase, enums kebab-case, dates yyyy-MM-dd, amounts as
 * JSON numbers at currency precision). The web tests read the JSON text with parseJsonExact; the mock server answers
 * the same text. The objects hold amounts as n('…') markers: use the *_JSON texts.
 */

/** An amount as the server writes it: a JSON number at currency precision (8390.50, not 8390.5). */
const n = (value: string) => `§${value}`;

/** JSON text with every n(...) amount as a bare number, exactly as written. */
const json = (value: unknown) => JSON.stringify(value).replace(/"§(-?\d+(?:\.\d+)?)"/g, '$1');

const link = (kind: string, target: string, parameters: Record<string, string> = {}) => ({
  kind,
  target,
  parameters: Object.entries(parameters).map(([name, value]) => ({ name, value })),
});

const WORK = [
  { code: 'approvals', labels: { en: 'Waiting for approval', et: 'Ootab kinnitamist' }, count: 0, more: false, link: link('queue', 'home') },
  { code: 'bank-entries', labels: { en: 'Bank entries to match', et: 'Sobitamata pangakanded' }, count: 2, more: false, link: link('list', 'bank-entry.list', { status: 'unmatched' }) },
  { code: 'bank-proposals', labels: { en: 'Bank proposals to confirm', et: 'Kinnitamata pangaettepanekud' }, count: 1, more: false, link: link('list', 'bank-proposal.list') },
];

const CASH = {
  total: n('8390.50'),
  unclearedEntries: 3,
  bankAccounts: [
    {
      code: 'LHV-EUR',
      name: 'LHV EUR arveldus',
      currency: 'EUR',
      glAccount: '10121',
      balance: n('4800.00'),
      statementDate: '2026-11-30',
      statementBalance: n('4797.50'),
      difference: n('-2.50'),
      unclearedEntries: 3,
      link: link('record', 'company-bank-account', { id: 'LHV-EUR' }),
    },
    {
      code: 'LHV-USD',
      name: 'LHV USD arveldus',
      currency: 'USD',
      glAccount: '10122',
      balance: n('920.00'),
      statementDate: '2026-11-30',
      statementBalance: n('1000.00'),
      difference: null,
      unclearedEntries: 0,
      link: link('record', 'company-bank-account', { id: 'LHV-USD' }),
    },
  ],
  accounts: [
    { account: '10111', name: 'Kassa', balance: n('170.50'), link: link('record', 'account', { id: '10111' }) },
    { account: '10124', name: 'Maakleri raha', balance: n('2500.00'), link: link('record', 'account', { id: '10124' }) },
  ],
  link: link('list', 'bank-account.list'),
};

const period = (from: string, to: string, revenue: string, expenses: string, profit: string) => ({
  from,
  to,
  revenue,
  expenses,
  profit,
  link: link('report', 'IS', { from, to }),
});

/** HK10–HK18: every section, as of 3 Dec 2026. */
export const KEY_FIGURES_FULL = {
  asOf: '2026-12-03',
  currency: 'EUR',
  cash: CASH,
  receivables: {
    open: n('670.08'),
    overdue: n('184.00'),
    overdueCount: 1,
    oldestOverdueDueDate: '2026-11-15',
    oldestOverdueDays: 18,
    dueSoon: n('238.08'),
    dueSoonCount: 2,
    dueSoonTo: '2026-12-09',
    ledger: n('670.08'),
    difference: n('0.00'),
    link: link('aged-report', 'receivables', { asOf: '2026-12-03' }),
  },
  payables: {
    open: n('1400.00'),
    overdue: n('600.00'),
    overdueCount: 1,
    oldestOverdueDueDate: '2026-11-15',
    oldestOverdueDays: 18,
    dueSoon: n('300.00'),
    dueSoonCount: 1,
    dueSoonTo: '2026-12-09',
    ledger: n('1400.00'),
    difference: n('0.00'),
    link: link('aged-report', 'payables', { asOf: '2026-12-03' }),
  },
  balanceSheet: {
    assets: n('24510.58'),
    liabilities: n('1578.08'),
    equity: n('18540.50'),
    result: n('4392.00'),
    liabilitiesAndEquity: n('24510.58'),
    link: link('report', 'BS', { to: '2026-12-03' }),
  },
  profitAndLoss: {
    month: period('2026-12-01', '2026-12-03', n('200.00'), n('500.00'), n('-300.00')),
    monthLastYear: period('2025-12-01', '2025-12-03', n('1000.00'), n('0.00'), n('1000.00')),
    yearToDate: period('2026-01-01', '2026-12-03', n('742.00'), n('2050.00'), n('-1308.00')),
    yearToDateLastYear: period('2025-01-01', '2025-12-03', n('6000.00'), n('0.00'), n('6000.00')),
  },
  vat: {
    returnCode: 'KMD',
    returnLabels: { en: 'VAT return (KMD)', et: 'Käibedeklaratsioon (KMD)' },
    periodStart: '2026-11-01',
    periodEnd: '2026-11-30',
    to: '2026-11-30',
    dueDate: '2026-12-20',
    overdue: false,
    ended: true,
    payable: n('130.08'),
    link: link('vat-period', 'KMD', { periodStart: '2026-11-01' }),
  },
  work: WORK,
};

/** HK40: the same caller without reporting.read: work only (every financial section, cash included, is null). */
export const KEY_FIGURES_NARROW = {
  ...KEY_FIGURES_FULL,
  cash: null,
  receivables: null,
  payables: null,
  balanceSheet: null,
  profitAndLoss: null,
  vat: null,
};

const zeroItems = (kind: string) => ({
  open: n('0.00'),
  overdue: n('0.00'),
  overdueCount: 0,
  oldestOverdueDueDate: null,
  oldestOverdueDays: null,
  dueSoon: n('0.00'),
  dueSoonCount: 0,
  dueSoonTo: '2026-12-09',
  ledger: n('0.00'),
  difference: n('0.00'),
  link: link('aged-report', kind, { asOf: '2026-12-03' }),
});

/** HK21: a company with only its chart, as of 3 Dec 2026. */
export const KEY_FIGURES_EMPTY = {
  asOf: '2026-12-03',
  currency: 'EUR',
  cash: { total: n('0.00'), unclearedEntries: 0, bankAccounts: [], accounts: [], link: link('list', 'bank-account.list') },
  receivables: zeroItems('receivables'),
  payables: zeroItems('payables'),
  balanceSheet: { assets: n('0.00'), liabilities: n('0.00'), equity: n('0.00'), result: n('0.00'), liabilitiesAndEquity: n('0.00'), link: link('report', 'BS', { to: '2026-12-03' }) },
  profitAndLoss: {
    month: period('2026-12-01', '2026-12-03', n('0.00'), n('0.00'), n('0.00')),
    monthLastYear: null,
    yearToDate: period('2026-01-01', '2026-12-03', n('0.00'), n('0.00'), n('0.00')),
    yearToDateLastYear: null,
  },
  vat: {
    returnCode: 'KMD',
    returnLabels: { en: 'VAT return (KMD)', et: 'Käibedeklaratsioon (KMD)' },
    periodStart: '2026-12-01',
    periodEnd: '2026-12-31',
    to: '2026-12-03',
    dueDate: '2027-01-20',
    overdue: false,
    ended: false,
    payable: n('0.00'),
    link: link('vat-period', 'KMD', { periodStart: '2026-12-01' }),
  },
  work: WORK.map((w) => ({ ...w, count: 0, more: false })),
};

/** HK82, HK84, HK85 variants: a receivables difference, a VAT refund that is overdue, approvals waiting and a count over 100. */
export const KEY_FIGURES_ATTENTION = {
  ...KEY_FIGURES_FULL,
  receivables: { ...KEY_FIGURES_FULL.receivables, ledger: n('720.08'), difference: n('50.00') },
  vat: { ...KEY_FIGURES_FULL.vat, payable: n('-216.00'), overdue: true },
  work: [
    { ...WORK[0]!, count: 2 },
    { ...WORK[1]!, count: 100, more: true },
    { ...WORK[2]!, count: 0 },
  ],
};

export const KEY_FIGURES_FULL_JSON = json(KEY_FIGURES_FULL);
export const KEY_FIGURES_NARROW_JSON = json(KEY_FIGURES_NARROW);
export const KEY_FIGURES_EMPTY_JSON = json(KEY_FIGURES_EMPTY);
export const KEY_FIGURES_ATTENTION_JSON = json(KEY_FIGURES_ATTENTION);

/** #505 (auto-pack-updates §7, AP67): the admin's answer with one country pack update waiting, after e-invoices. */
export const KEY_FIGURES_PACK_UPDATES = {
  ...KEY_FIGURES_FULL,
  work: [...WORK, { code: 'pack-updates', labels: { en: 'Country pack updates', et: 'Riigipaketi uuendused' }, count: 1, more: false, link: link('page', 'system-modules') }],
};

export const KEY_FIGURES_PACK_UPDATES_JSON = json(KEY_FIGURES_PACK_UPDATES);
