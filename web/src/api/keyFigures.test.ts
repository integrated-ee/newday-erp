import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { parseJsonExact } from './adapt';
import { adaptKeyFigures, keyFigureHref, type KeyFigureLink } from './keyFigures';
import { KEY_FIGURES_FULL_JSON, KEY_FIGURES_NARROW_JSON, KEY_FIGURES_PACK_UPDATES_JSON } from '../test/keyFiguresFixtures';

// docs/specs/home-key-figures.md (#403), "Links" and HK73: a key figure's link is data; the web builds its address with
// one function of the link's kind (never a per-figure map), and the client's types come from the generated OpenAPI.

const link = (kind: KeyFigureLink['kind'], target: string, parameters: Record<string, string> = {}): KeyFigureLink => ({
  kind,
  target,
  parameters: Object.entries(parameters).map(([name, value]) => ({ name, value })),
});

describe('keyFigureHref: one address per link kind (Links table)', () => {
  it.each([
    ['list', link('list', 'bank-account.list'), '/views/bank-account.list'],
    ['list with filters, in order', link('list', 'bank-entry.list', { status: 'unmatched', bankAccount: 'LHV-EUR' }), '/views/bank-entry.list?status=unmatched&bankAccount=LHV-EUR'],
    ['record', link('record', 'company-bank-account', { id: 'LHV-EUR' }), '/records/company-bank-account/LHV-EUR'],
    ['report', link('report', 'IS', { from: '2026-12-01', to: '2026-12-03' }), '/reports/run/IS?from=2026-12-01&to=2026-12-03'],
    ['report as of a day', link('report', 'BS', { to: '2026-12-03' }), '/reports/run/BS?to=2026-12-03'],
    ['aged report', link('aged-report', 'payables', { asOf: '2026-12-03' }), '/reports/aged/payables?asOf=2026-12-03'],
    ['G/L detail', link('gl-detail', 'gl-detail', { from: '2026-12-01', to: '2026-12-03', accounts: '10111' }), '/reports/gl-detail?from=2026-12-01&to=2026-12-03&accounts=10111'],
    ['VAT period', link('vat-period', 'KMD', { periodStart: '2026-11-01' }), '/vat-returns/KMD/2026-11-01'],
    ['the queue on the same page', link('queue', 'home'), '#queue'],
    ['an app page (#505: the System modules page)', link('page', 'system-modules'), '/setup/system'],
  ])('%s', (_name, given, expected) => {
    expect(keyFigureHref(given)).toBe(expected);
  });

  it('URI-encodes every part it puts in the address', () => {
    expect(keyFigureHref(link('record', 'account', { id: 'A/B 1' }))).toBe('/records/account/A%2FB%201');
    expect(keyFigureHref(link('list', 'bank-entry.list', { bankAccount: 'R&D' }))).toBe('/views/bank-entry.list?bankAccount=R%26D');
    expect(keyFigureHref(link('vat-period', 'K M', { periodStart: '2026-11-01' }))).toBe('/vat-returns/K%20M/2026-11-01');
  });
});

describe('adaptKeyFigures: the answer as the page holds it', () => {
  it('keeps every amount as the exact text the server sent and every section it sent', () => {
    const figures = adaptKeyFigures(parseJsonExact(KEY_FIGURES_FULL_JSON));

    expect(figures.asOf).toBe('2026-12-03');
    expect(figures.cash?.total).toBe('8390.50');
    expect(figures.cash?.bankAccounts.map((b) => [b.code, b.balance, b.difference])).toEqual([
      ['LHV-EUR', '4800.00', '-2.50'],
      ['LHV-USD', '920.00', null],
    ]);
    expect(figures.receivables?.open).toBe('670.08');
    expect(figures.profitAndLoss?.monthLastYear?.revenue).toBe('1000.00');
    expect(figures.vat?.link).toEqual({ kind: 'vat-period', target: 'KMD', parameters: [{ name: 'periodStart', value: '2026-11-01' }] });
    expect(figures.work.map((w) => w.code)).toEqual(['approvals', 'bank-entries', 'bank-proposals']);
  });

  it('keeps a section the server left out as null, not an empty section', () => {
    const figures = adaptKeyFigures(parseJsonExact(KEY_FIGURES_NARROW_JSON));

    expect([figures.cash, figures.receivables, figures.payables, figures.balanceSheet, figures.profitAndLoss, figures.vat]).toEqual([null, null, null, null, null, null]);
    expect(figures.work.map((w) => w.code)).toEqual(['approvals', 'bank-entries', 'bank-proposals']);
  });

  it('refuses a body that is not the record', () => {
    expect(() => adaptKeyFigures(parseJsonExact('[]'))).toThrow();
    expect(() => adaptKeyFigures(parseJsonExact('{"asOf":"2026-12-03"}'))).toThrow();
    expect(() => adaptKeyFigures(parseJsonExact('{"asOf":"2026-12-03","currency":"EUR","cash":null,"work":"none"}'))).toThrow();
  });
});

// ---- HK73: the types come from the generated OpenAPI ----------------------------------------------------------------

const web = process.cwd();
const WIRE_TYPES = [
  'KeyFigures',
  'CashFigures',
  'BankAccountFigure',
  'CashAccountFigure',
  'OpenItemFigures',
  'BalanceSheetFigures',
  'ProfitAndLossFigures',
  'PeriodFigures',
  'VatFigures',
  'WorkFigure',
  'KeyFigureLink',
];

/** The source without comments, so a name in a doc comment is not mistaken for a declaration. */
function code(path: string): string {
  return readFileSync(path, 'utf-8')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/.*$/gm, '$1');
}

describe('HK73: the key figures client uses the generated types', () => {
  const text = code(resolve(web, 'src/api/keyFigures.ts'));

  it('imports from the generated OpenAPI module', () => {
    expect(text).toMatch(/from\s+['"]\.\/generated\/openapi(\.ts)?['"]/);
  });

  it.each(WIRE_TYPES)('declares %s by no interface or object type of its own', (name) => {
    expect(text, `${name} must be an alias of a generated type`).not.toMatch(new RegExp(`\\binterface\\s+${name}\\b`));
    expect(text).not.toMatch(new RegExp(`\\btype\\s+${name}\\b[^=]*=\\s*\\{`));
  });

  it('the generated module has the route and its answer', () => {
    const generated = readFileSync(resolve(web, 'src/api/generated/openapi.ts'), 'utf-8');

    expect(generated).toContain('"/home/key-figures"');
    expect(generated).toMatch(/\bKeyFigures:\s*\{/);
    expect(generated).toContain('get_key_figures');
  });
});

// docs/specs/auto-pack-updates.md §7 (#505): the work item pack-updates links to an app page.
describe('adaptKeyFigures: the page link kind', () => {
  it('keeps a work item that links to an app page', () => {
    const figures = adaptKeyFigures(parseJsonExact(KEY_FIGURES_PACK_UPDATES_JSON));

    const item = figures.work.find((w) => w.code === 'pack-updates');
    expect(item).toMatchObject({ count: '1', more: false, labels: { en: 'Country pack updates', et: 'Riigipaketi uuendused' }, link: { kind: 'page', target: 'system-modules', parameters: [] } });
    expect(keyFigureHref(item!.link)).toBe('/setup/system');
  });

});
