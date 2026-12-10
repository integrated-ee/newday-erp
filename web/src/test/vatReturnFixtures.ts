/*
 * The server's JSON for the VAT returns pages (spec docs/specs/vat-returns-web.md, #373), as `ContractJson` writes it:
 * camelCase, enums kebab-case, dates yyyy-MM-dd, amounts as JSON numbers with their scale (3700.00). The numbers are the
 * spec's: KMD November of tax-returns K46/K47 (VR10, VR11), the late SI-7 (VR13), the authority's answers (VR17), the
 * stray posting (VR32), VD November (VR21) and a VD period with nothing to list (VR62). VR42 pins the member names on
 * the server.
 */

/** A JSON number written exactly as the server writes it: `n('3700.00')` serializes as 3700.00. */
const n = (text: string) => `#${text}`;

/** JSON text with `n(...)` values as raw numbers. */
export function serverJson(value: unknown): string {
  return JSON.stringify(value).replace(/"#(-?\d+(?:\.\d+)?)"/g, '$1');
}

const L = (en: string, et: string) => ({ en, et });

/** The 28 rows of the KMD form: code, en, et (EstonianVatReturn.cs). */
export const KMD_BOXES: [string, string, string][] = [
  ['1', 'Supplies and transactions taxable at 24%', '24% määraga maksustatavad toimingud ja tehingud'],
  ['1^1', 'Supplies and transactions taxable at 20%', '20% määraga maksustatavad toimingud ja tehingud'],
  ['1^2', 'Supplies and transactions taxable at 22%', '22% määraga maksustatavad toimingud ja tehingud'],
  ['2', 'Supplies and transactions taxable at 9%', '9% määraga maksustatavad toimingud ja tehingud'],
  ['2^1', 'Supplies and transactions taxable at 5%', '5% määraga maksustatavad toimingud ja tehingud'],
  ['2^2', 'Supplies and transactions taxable at 13%', '13% määraga maksustatavad toimingud ja tehingud'],
  ['3', 'Supplies and transactions taxable at 0%, including', '0% määraga maksustatavad toimingud ja tehingud, sh'],
  ['3.1', 'Intra-Community supply of goods and services supplied to taxable persons of another member state, including', 'Kauba ühendusesisene käive ja teise liikmesriigi maksukohustuslasele osutatud teenuste käive kokku, sh'],
  ['3.1.1', 'Intra-Community supply of goods', 'Kauba ühendusesisene käive'],
  ['3.2', 'Exportation of goods, including', 'Kauba eksport, sh'],
  ['3.2.1', 'Sale to passengers with return of VAT', 'Käibemaksutagastusega müük reisijale'],
  ['4', 'Value added tax total', 'Käibemaks kokku'],
  ['4^1', 'VAT payable on importation', 'Impordilt tasumisele kuuluv käibemaks'],
  ['5', 'Total amount of input VAT deductible by law, including', 'Kokku sisendkäibemaksusumma, mis on seadusega lubatud maha arvata, sh'],
  ['5.1', 'VAT paid or payable on importation', 'Impordilt tasutud või tasumisele kuuluv käibemaks'],
  ['5.2', 'VAT paid or payable on acquisition of fixed assets', 'Põhivara soetamiselt tasutud või tasumisele kuuluv käibemaks'],
  ['5.3', 'VAT on cars used wholly for business and on goods and services for them', 'Ettevõtluses (100%) kasutatava sõiduauto ja selle tarbeks soetatud kauba ja teenuse käibemaks'],
  ['5.4', 'VAT on cars used partly for business and on goods and services for them', 'Osaliselt ettevõtluses kasutatava sõiduauto ja selle tarbeks soetatud kauba ja teenuse käibemaks'],
  ['6', 'Intra-Community acquisitions of goods and services received from taxable persons of another member state, including', 'Kauba ühendusesisene soetamine ja teise liikmesriigi maksukohustuslaselt saadud teenused kokku, sh'],
  ['6.1', 'Intra-Community acquisition of goods', 'Kauba ühendusesisene soetamine'],
  ['7', 'Acquisition of other goods and services subject to VAT, including', 'Muu kauba soetamine ja teenuse saamine, mida maksustatakse käibemaksuga, sh'],
  ['7.1', 'Acquisition of immovables, metal waste, precious metals and metal products taxed under a special arrangement (§ 41¹)', 'Erikorra alusel maksustatava kinnisasja, metallijäätmete, väärismetalli ja metalltoodete soetamine (KMS § 41¹)'],
  ['8', 'Supply exempt from tax', 'Maksuvaba käive'],
  ['9', 'Supply of immovables, metal waste, precious metals and metal products taxed under a special arrangement (§ 41¹)', 'Erikorra alusel maksustatava kinnisasja, metallijäätmete, väärismetalli ja metalltoodete käive (KMS § 41¹)'],
  ['10', 'Adjustments (+)', 'Täpsustused (+)'],
  ['11', 'Adjustments (−)', 'Täpsustused (−)'],
  ['12', 'VAT payable (4 + 10 − 5 − 11)', 'Tasumisele kuuluv käibemaks (lahter 4 + lahter 10 − lahter 5 − lahter 11)'],
  ['13', 'Overpaid VAT (4 + 10 − 5 − 11)', 'Enammakstud käibemaks (lahter 4 + lahter 10 − lahter 5 − lahter 11)'],
];

export const KMD_LABELS = L('VAT return (KMD) with annex INF', 'Käibedeklaratsioon (KMD) koos lisaga INF');
export const VD_LABELS = L('EU sales list (VD)', 'Ühendusesisese käibe aruanne (VD)');

const KMD_BALANCE = [
  { box: '4', factor: n('1') },
  { box: '10', factor: n('1') },
  { box: '5', factor: n('-1') },
  { box: '11', factor: n('-1') },
];

const KMD_FORMULAS: Record<string, { formula: unknown[]; clamp: string }> = {
  '4': {
    formula: [
      { box: '1', factor: n('0.24') },
      { box: '1^1', factor: n('0.20') },
      { box: '1^2', factor: n('0.22') },
      { box: '2', factor: n('0.09') },
      { box: '2^1', factor: n('0.05') },
      { box: '2^2', factor: n('0.13') },
    ],
    clamp: 'none',
  },
  '12': { formula: KMD_BALANCE, clamp: 'positive-part' },
  '13': { formula: KMD_BALANCE, clamp: 'negative-part' },
};

const KMD_LAYOUT = {
  boxes: KMD_BOXES.map(([code, en, et]) => ({ code, labels: L(en, et), formula: KMD_FORMULAS[code]?.formula ?? null, clamp: KMD_FORMULAS[code]?.clamp ?? 'none' })),
  annexes: [
    { code: 'INF-A', labels: L('KMD INF part A: sales invoices', 'KMD INF A-osa: väljastatud arved'), grouping: 'per-document', columns: [] },
    { code: 'INF-B', labels: L('KMD INF part B: purchase invoices', 'KMD INF B-osa: saadud arved'), grouping: 'per-document', columns: [] },
  ],
};

const src = (documentKind: string, documentNo: string, amount: string) => ({ documentKind, documentNo, amount: n(amount) });
const pi = (no: string, amount: string) => src('purchase-invoice', no, amount);
const si = (no: string, amount: string) => src('sales-invoice', no, amount);
const sc = (no: string, amount: string) => src('sales-credit-memo', no, amount);

/** KMD November (K46) with the documents of every lines box (K2). */
const KMD_NOVEMBER_AMOUNTS: Record<string, [string, unknown[]]> = {
  '1': ['3700.00', [pi('PI-3', '200.00'), pi('PI-4', '1000.00'), pi('PI-5', '100.00'), sc('SC-1', '-350.00'), si('SI-1', '350.00'), si('SI-2', '1500.00'), si('SI-3', '900.00')]],
  '2': ['100.00', [si('SI-2', '100.00')]],
  '3': ['2600.00', [si('SI-4', '1300.00'), si('SI-5', '1300.00')]],
  '3.1': ['1300.00', [si('SI-4', '1300.00')]],
  '3.1.1': ['1000.00', [si('SI-4', '1000.00')]],
  '3.2': ['1000.00', [si('SI-5', '1000.00')]],
  '4': ['897.00', []],
  '5': ['609.60', [pi('PI-1', '81.60'), pi('PI-2', '216.00'), pi('PI-3', '48.00'), pi('PI-4', '240.00'), pi('PI-5', '24.00')]],
  '6': ['1200.00', [pi('PI-3', '200.00'), pi('PI-4', '1000.00')]],
  '6.1': ['1000.00', [pi('PI-4', '1000.00')]],
  '7': ['100.00', [pi('PI-5', '100.00')]],
  '8': ['200.00', [si('SI-6', '200.00')]],
  '12': ['287.40', []],
  '13': ['0.00', []],
};

function kmdBoxes(amounts: Record<string, [string, unknown[]]>) {
  return KMD_BOXES.map(([code]) => ({ code, amount: n(amounts[code]?.[0] ?? '0.00'), sources: amounts[code]?.[1] ?? [] }));
}

const infA = (no: string, date: string, net: string, rate: string, base: string, tax: string, codes: string[] = [], kind = 'sales-invoice') => ({
  documentKind: kind,
  documentNo: no,
  listedNo: no,
  documentDate: date,
  partyRegistrationNumber: '10000001',
  partyName: 'Acme OÜ',
  documentNet: n(net),
  documentTotal: n(net),
  rate: n(rate),
  base: n(base),
  tax: n(tax),
  codes,
});

const INF_A_NOVEMBER = [
  infA('SI-1', '2026-11-05', '350.00', '24', '350.00', '84.00'),
  infA('SI-2', '2026-11-12', '1600.00', '24', '1500.00', '360.00', ['03']),
  infA('SI-2', '2026-11-12', '1600.00', '9', '100.00', '9.00', ['03']),
  infA('SC-1', '2026-11-26', '-350.00', '24', '-350.00', '-84.00', [], 'sales-credit-memo'),
];

const infB = (no: string, listed: string, date: string, net: string, total: string, tax: string) => ({
  documentKind: 'purchase-invoice',
  documentNo: no,
  listedNo: listed,
  documentDate: date,
  partyRegistrationNumber: '10000002',
  partyName: 'Kontoritarbed OÜ',
  documentNet: n(net),
  documentTotal: n(total),
  rate: null,
  base: n(net),
  tax: n(tax),
  codes: [],
});

const INF_B_NOVEMBER = [infB('PI-1', 'A-1001', '2026-11-03', '340.00', '421.60', '81.60'), infB('PI-2', 'A-1002', '2026-11-16', '900.00', '1116.00', '216.00')];

/** The previewed KMD November file (a short stand-in for the golden file: the page shows and saves it as it is). */
export const KMD_NOVEMBER_PREVIEW_CONTENT =
  '<?xml version="1.0" encoding="UTF-8"?>\n<vatDeclaration>\n  <taxPayerRegCode>12345678</taxPayerRegCode>\n  <year>2026</year>\n  <month>11</month>\n</vatDeclaration>\n';
export const KMD_NOVEMBER_PREVIEW_HASH = 'sha256:5f4dcc3b5aa765d61d8327deb882cf995f4dcc3b5aa765d61d8327deb882cf99';

/** The file filed on 2026-12-15 (VR13): different from the amended preview. */
export const KMD_NOVEMBER_FILED_CONTENT =
  '<?xml version="1.0" encoding="UTF-8"?>\n<vatDeclaration>\n  <taxPayerRegCode>12345678</taxPayerRegCode>\n  <year>2026</year>\n  <month>11</month>\n  <filed>1</filed>\n</vatDeclaration>\n';
export const KMD_NOVEMBER_FILED_HASH = 'sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef';

const KMD_FILE = { fileName: 'KMD-12345678-2026-11.xml', mediaType: 'application/xml', content: KMD_NOVEMBER_PREVIEW_CONTENT, hash: KMD_NOVEMBER_PREVIEW_HASH };

const KMD_RETURN = {
  returnCode: 'KMD',
  start: '2026-11-01',
  end: '2026-11-30',
  boxes: kmdBoxes(KMD_NOVEMBER_AMOUNTS),
  annexes: [
    { code: 'INF-A', rows: INF_A_NOVEMBER, partyRows: null },
    { code: 'INF-B', rows: INF_B_NOVEMBER, partyRows: null },
  ],
};

const CHANNELS = [
  { code: 'manual', electronic: false, formats: null },
  { code: 'emta', electronic: true, formats: ['kmd6', 'vd-xml'] },
];

const check = (code: string, en: string, et: string, box: string, accounts: string[], declared: string, booked: string, ledger: string, allowance: string, reconciles: boolean) => ({
  code,
  labels: L(en, et),
  boxes: [{ box, factor: n('1') }],
  accounts,
  declared: n(declared),
  booked: n(booked),
  ledger: n(ledger),
  allowance: n(allowance),
  reconciles,
});

const RECONCILED = [
  check('output-vat', 'Output VAT (box 4)', 'Käibemaks (lahter 4)', '4', ['2410', '2411'], '897.00', '897.00', '897.00', '0.10', true),
  check('input-vat', 'Input VAT (box 5)', 'Sisendkäibemaks (lahter 5)', '5', ['1310'], '609.60', '609.60', '609.60', '0.06', true),
];

const NO_DIFFERENCE = { boxes: [], annexes: [] };

function kmdNovember(over: Record<string, unknown> = {}, preview: Record<string, unknown> = {}) {
  return {
    returnCode: 'KMD',
    returnLabels: KMD_LABELS,
    start: '2026-11-01',
    end: '2026-11-30',
    dueDate: '2026-12-20',
    status: 'open',
    overdue: true,
    filingPending: false,
    required: true,
    ended: true,
    filings: [],
    lateDocuments: [],
    layout: KMD_LAYOUT,
    ...over,
    preview: {
      return: KMD_RETURN,
      file: KMD_FILE,
      errors: [],
      next: 'file',
      difference: null,
      reconciliation: RECONCILED,
      warnings: [],
      warningParties: [],
      channels: CHANNELS,
      ...preview,
    },
  };
}

const filing = (status: string, channel: string, reference: string | null, problems: string[] = [], content = KMD_NOVEMBER_FILED_CONTENT, hash = KMD_NOVEMBER_FILED_HASH) => ({
  filingNo: 1,
  kind: 'original',
  channel,
  status,
  reference,
  problems,
  return: KMD_RETURN,
  file: { fileName: 'KMD-12345678-2026-11.xml', mediaType: 'application/xml', content, hash },
  difference: null,
  coveredLateDocuments: [],
});

/** VR10: KMD November never filed, today 21 Jan 2027. */
export const KMD_NOV_OPEN_JSON = serverJson(kmdNovember());

/** VR16: the company has no registration number: no file, the format's error. */
export const KMD_NOV_NO_REGISTRATION_JSON = serverJson(
  kmdNovember(
    {},
    {
      file: null,
      errors: [{ code: 'localization.ee.kmd-registration-code-required', message: 'The company needs a registry code for the VAT return.', field: null, rule: 'tax-payer-code', suggestion: null, args: null }],
    },
  ),
);

/** VR13: filed by hand; SI-7 (dated 28 Nov, posted 10 Dec) is late; the preview is the amendment. */
export const KMD_NOV_FILED_LATE_JSON = serverJson(
  kmdNovember(
    { status: 'filed', overdue: false, filings: [filing('filed-by-hand', 'manual', null)], lateDocuments: [{ kind: 'sales-invoice', no: 'SI-7' }] },
    {
      next: 'amend',
      difference: {
        boxes: [
          { code: '1', before: n('3700.00'), after: n('4200.00'), change: n('500.00') },
          { code: '4', before: n('897.00'), after: n('1017.00'), change: n('120.00') },
          { code: '12', before: n('287.40'), after: n('407.40'), change: n('120.00') },
        ],
        annexes: [{ code: 'INF-A', added: [infA('SI-7', '2026-11-28', '500.00', '24', '500.00', '120.00')], removed: [], partyAdded: null, partyRemoved: null }],
      },
    },
  ),
);

/** VR17: filed through emta, waiting for the answer. */
export const KMD_NOV_PENDING_JSON = serverJson(
  kmdNovember({ status: 'filed', overdue: false, filingPending: true, filings: [filing('pending', 'emta', null)] }, { next: 'none', difference: NO_DIFFERENCE }),
);

/** VR17: accepted by the local fake. */
export const KMD_NOV_ACCEPTED_JSON = serverJson(
  kmdNovember({ status: 'filed', overdue: false, filings: [filing('accepted', 'emta', 'LOCAL-0123456789ab')] }, { next: 'none', difference: NO_DIFFERENCE }),
);

/** VR17: rejected; the period is open again. */
export const KMD_NOV_REJECTED_JSON = serverJson(kmdNovember({ filings: [filing('rejected', 'emta', null, ['period-closed'])] }));

/** VR32: the stray posting of 50.00 on 2410. */
export const KMD_NOV_STRAY_JSON = serverJson(
  kmdNovember(
    {},
    {
      reconciliation: [
        check('output-vat', 'Output VAT (box 4)', 'Käibemaks (lahter 4)', '4', ['2410', '2411'], '897.00', '897.00', '947.00', '0.10', false),
        RECONCILED[1],
      ],
      warnings: [
        {
          code: 'vat.reconciliation-ledger-differs',
          message: 'The ledger has 947.00 on the output-vat accounts for this period, but the documents booked 897.00 (difference 50.00).',
          field: 'reconciliation[0]',
          rule: 'booked-equals-ledger',
          suggestion: null,
          args: { booked: '897.00', check: 'output-vat', difference: '50.00', ledger: '947.00' },
        },
      ],
    },
  ),
);

/** VR19: January 2027 on 21 Jan 2027: not ended, nothing yet. */
export const KMD_JAN_UNFINISHED_JSON = serverJson(
  kmdNovember(
    { start: '2027-01-01', end: '2027-01-31', dueDate: '2027-02-20', overdue: false, ended: false },
    {
      return: { returnCode: 'KMD', start: '2027-01-01', end: '2027-01-31', boxes: kmdBoxes({}), annexes: [{ code: 'INF-A', rows: [], partyRows: null }, { code: 'INF-B', rows: [], partyRows: null }] },
      file: { fileName: 'KMD-12345678-2027-01.xml', mediaType: 'application/xml', content: '<vatDeclaration/>\n', hash: 'sha256:aa' },
      reconciliation: [],
    },
  ),
);

const VD_COLUMNS = [
  { code: 'GOODS', labels: L('Intra-Community supply of goods', 'Kauba ühendusesisene käive') },
  { code: 'TRIANGULAR', labels: L('Triangular transactions', 'Kolmnurktehingud') },
  { code: 'SERVICES', labels: L('Services supplied to taxable persons of other member states', 'Teise liikmesriigi maksukohustuslasele osutatud teenused') },
];

const VD_LAYOUT = {
  boxes: VD_COLUMNS.map((c) => ({ ...c, formula: null, clamp: 'none' })),
  annexes: [{ code: 'VD-BUYERS', labels: L('Buyers', 'Ostjad'), grouping: 'per-party', columns: VD_COLUMNS }],
};

function vd(start: string, end: string, over: Record<string, unknown>, preview: Record<string, unknown>) {
  return {
    returnCode: 'VD',
    returnLabels: VD_LABELS,
    start,
    end,
    dueDate: '2026-12-20',
    status: 'open',
    overdue: true,
    filingPending: false,
    required: true,
    ended: true,
    filings: [],
    lateDocuments: [],
    layout: VD_LAYOUT,
    ...over,
    preview: {
      file: { fileName: 'VD-12345678-2026-11.xml', mediaType: 'application/xml', content: '<vdDeclaration/>\n', hash: 'sha256:bb' },
      errors: [],
      next: 'file',
      difference: null,
      reconciliation: [],
      warnings: [],
      warningParties: [],
      channels: CHANNELS,
      ...preview,
    },
  };
}

/** VR21: VD November, N's goods and services. */
export const VD_NOV_JSON = serverJson(
  vd('2026-11-01', '2026-11-30', {}, {
    return: {
      returnCode: 'VD',
      start: '2026-11-01',
      end: '2026-11-30',
      boxes: [
        { code: 'GOODS', amount: n('1000.00'), sources: [si('SI-4', '1000.00')] },
        { code: 'TRIANGULAR', amount: n('0.00'), sources: [] },
        { code: 'SERVICES', amount: n('300.00'), sources: [si('SI-4', '300.00')] },
      ],
      annexes: [
        {
          code: 'VD-BUYERS',
          rows: [],
          partyRows: [
            {
              vatNumber: 'SE556677889901',
              partyName: 'Nordic Design AB',
              amounts: [
                { column: 'GOODS', amount: n('1000.00'), sources: [si('SI-4', '1000.00')] },
                { column: 'TRIANGULAR', amount: n('0.00'), sources: [] },
                { column: 'SERVICES', amount: n('300.00'), sources: [si('SI-4', '300.00')] },
              ],
            },
          ],
        },
      ],
    },
  }),
);

/** VR62: VD December with nothing to list: not required. */
export const VD_DEC_NOT_REQUIRED_JSON = serverJson(
  vd('2026-12-01', '2026-12-31', { dueDate: '2027-01-20', overdue: false, required: false }, {
    next: 'none',
    return: {
      returnCode: 'VD',
      start: '2026-12-01',
      end: '2026-12-31',
      boxes: VD_COLUMNS.map((c) => ({ code: c.code, amount: n('0.00'), sources: [] })),
      annexes: [{ code: 'VD-BUYERS', rows: [], partyRows: [] }],
    },
  }),
);

const row = (returnCode: string, start: string, end: string, dueDate: string, status: string, over: Record<string, unknown> = {}) => ({
  returnCode,
  returnLabels: returnCode === 'VD' ? VD_LABELS : KMD_LABELS,
  start,
  end,
  dueDate,
  status,
  overdue: false,
  filingPending: false,
  lateDocuments: 0,
  lastFiling: null,
  required: true,
  ended: true,
  ...over,
});

/** VR50: VR1's list (21 Jan 2027) and an amended VD and a pending KMD of October. */
export const PERIODS_JSON = serverJson([
  row('KMD', '2027-01-01', '2027-01-31', '2027-02-20', 'open', { ended: false }),
  row('KMD', '2026-12-01', '2026-12-31', '2027-01-20', 'open', { overdue: true }),
  row('KMD', '2026-11-01', '2026-11-30', '2026-12-20', 'filed', { lateDocuments: 1, lastFiling: { filingNo: 1, kind: 'original', channel: 'manual', status: 'filed-by-hand', reference: null } }),
  row('VD', '2026-11-01', '2026-11-30', '2026-12-20', 'amended', { lastFiling: { filingNo: 2, kind: 'amendment', channel: 'manual', status: 'filed-by-hand', reference: null } }),
  row('KMD', '2026-10-01', '2026-10-31', '2026-11-20', 'filed', { filingPending: true, lastFiling: { filingNo: 1, kind: 'original', channel: 'emta', status: 'pending', reference: null } }),
]);

/** VR56: after filing by hand: filed, the preview file is the filed one, nothing to do. */
export const KMD_NOV_FILED_JSON = serverJson(
  kmdNovember(
    { status: 'filed', overdue: false, filings: [filing('filed-by-hand', 'manual', null, [], KMD_NOVEMBER_PREVIEW_CONTENT, KMD_NOVEMBER_PREVIEW_HASH)] },
    { next: 'none', difference: NO_DIFFERENCE },
  ),
);

/** VR63 / VR14: filed; SI-8 and its full credit memo SC-2 (customer D, below the INF threshold) are late and change nothing. */
export const KMD_NOV_LATE_NO_CHANGE_JSON = serverJson(
  kmdNovember(
    {
      status: 'filed',
      overdue: false,
      filings: [filing('filed-by-hand', 'manual', null)],
      lateDocuments: [
        { kind: 'sales-invoice', no: 'SI-8' },
        { kind: 'sales-credit-memo', no: 'SC-2' },
      ],
    },
    { next: 'amend', difference: NO_DIFFERENCE, file: { ...KMD_FILE, content: KMD_NOVEMBER_FILED_CONTENT, hash: KMD_NOVEMBER_FILED_HASH } },
  ),
);

/** Spec issued-numbers-and-annex-warnings IN30: F's confirm key, its partner key `{annex}:p:{party kind}:{party id}` (#409 review m2). */
export const F_CONFIRM_KEY = 'INF-A:p:customer:00000000-0000-4000-8000-0000000c4001';

/** Customer F's id: the party of IN30's warning. */
export const F_PARTY_ID = '00000000-0000-4000-8000-0000000c4001';

/**
 * IN30 as amended by command-warnings.md section 7 (#324): the warning the server puts first in `preview.warnings` names F
 * by kind, id and number (C-0006), never by name (its English message as the server writes it).
 */
const IDENTIFIER_MISSING = {
  code: 'vat.annex-identifier-missing',
  message: 'A party (C-0006) reaches the INF-A threshold with 7378.00, but has no registration number the annex can list, so its documents SI-7, SI-8 are left out.',
  field: 'annexes',
  rule: 'annex-identifier',
  suggestion: null,
  args: {
    amount: '7378.00',
    annex: 'INF-A',
    confirmKey: F_CONFIRM_KEY,
    documents: 'SI-7, SI-8',
    partyId: F_PARTY_ID,
    partyKind: 'customer',
    partyNumber: 'C-0006',
    threshold: '1000.00',
  },
};

/** CW56: the party of each annex warning with its current name, read by the period read (nothing stores it). */
const F_WARNING_PARTY = { confirmKey: F_CONFIRM_KEY, partyKind: 'customer', partyId: F_PARTY_ID, name: 'Foxtrot Net OÜ' };

/** IN52: KMD November with F's November: F is left out of INF A and named by the warning; filing is possible once confirmed. */
export const KMD_NOV_IDENTIFIER_MISSING_JSON = serverJson(kmdNovember({}, { warnings: [IDENTIFIER_MISSING], warningParties: [F_WARNING_PARTY] }));

/** Decision 12: the same warning on a filed period whose preview is the amendment (VR13's late SI-7). */
export const KMD_NOV_FILED_LATE_IDENTIFIER_MISSING_JSON = serverJson(
  kmdNovember(
    { status: 'filed', overdue: false, filings: [filing('filed-by-hand', 'manual', null)], lateDocuments: [{ kind: 'sales-invoice', no: 'SI-7' }] },
    {
      next: 'amend',
      difference: {
        boxes: [{ code: '1', before: n('3700.00'), after: n('4200.00'), change: n('500.00') }],
        annexes: [],
      },
      warnings: [IDENTIFIER_MISSING],
      warningParties: [F_WARNING_PARTY],
    },
  ),
);

/** #409 review m1: the same period read again after F got a (non-matching) registration number: another partner, another key. */
/** Decision 9: `r:` names the group's lowest partner (F), never the registration number nor a hash of it. */
export const F_REGISTRATION_CONFIRM_KEY = 'INF-A:r:customer:00000000-0000-4000-8000-0000000c4001';

export const KMD_NOV_IDENTIFIER_MISSING_OTHER_KEY_JSON = serverJson(
  kmdNovember(
    {},
    {
      warnings: [{ ...IDENTIFIER_MISSING, args: { ...IDENTIFIER_MISSING.args, confirmKey: F_REGISTRATION_CONFIRM_KEY } }],
      warningParties: [{ ...F_WARNING_PARTY, confirmKey: F_REGISTRATION_CONFIRM_KEY }],
    },
  ),
);
