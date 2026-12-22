import { parseJsonExact } from '../api/adapt';
import { adaptVatReconciliation } from '../api/vatReconciliation';
import { DISTINCT_FIGURES_JSON, KMD_NOV_DEC_JSON, KMD_OVER_THE_CAP_JSON, VD_NO_CHECKS_JSON } from '../test/vatReconciliationFixtures';
import { vatReconciliationCsv } from './csv';

// docs/specs/standard-reports.md SR117 and SRG10 (#95): the VAT reconciliation's CSV, by RN51's rules: a byte order mark,
// CRLF, en ',' and '.', et ';' and ',', the shown captions, one line per period and check, then the totals and the
// accounts, from the answer.

const report = (json: string) => adaptVatReconciliation(parseJsonExact(json));

const lines = (csv: string) => {
  expect(csv.charCodeAt(0)).toBe(0xfeff);
  expect(csv.endsWith('\r\n')).toBe(true);
  return csv.slice(1, -2).split('\r\n');
};

describe('vatReconciliationCsv', () => {
  it('en: SR60', () => {
    expect(lines(vatReconciliationCsv(report(KMD_NOV_DEC_JSON), 'en'))).toEqual([
      'Period,Status,Check,Declared,Filed,Booked,Ledger,Box difference,Ledger difference,Allowance,Reconciles',
      '2026-11-01 – 2026-11-30,Filed,Output VAT (box 4),240.00,240.00,240.00,250.00,0.00,10.00,0.01,No',
      '2026-11-01 – 2026-11-30,Filed,Input VAT (box 5),120.00,120.00,120.00,120.00,0.00,0.00,0.01,Yes',
      '2026-12-01 – 2026-12-31,Open,Output VAT (box 4),480.00,,480.00,480.00,0.00,0.00,0.01,Yes',
      '2026-12-01 – 2026-12-31,Open,Input VAT (box 5),0.00,,0.00,0.00,0.00,0.00,0.00,Yes',
      'Total,,Output VAT (box 4),720.00,240.00,720.00,730.00,,,,',
      'Total,,Input VAT (box 5),120.00,120.00,120.00,120.00,,,,',
      'Check,Accounts,Opening balance,Movement,Settlements,Closing balance,Ledger,Tax date difference,,,',
      'Output VAT (box 4),"2410, 2411",0.00,730.00,-240.00,490.00,730.00,0.00,,,',
      'Input VAT (box 5),1310,0.00,120.00,-120.00,0.00,120.00,0.00,,,',
    ]);
  });

  it('et: SR60 with semicolons, decimal commas and the Estonian captions; dates stay yyyy-MM-dd', () => {
    expect(lines(vatReconciliationCsv(report(KMD_NOV_DEC_JSON), 'et'))).toEqual([
      'Periood;Olek;Kontroll;Deklareeritud;Esitatud;Kirjendatud dokumentidega;Pearaamat;Lahtrite vahe;Pearaamatu vahe;Lubatud vahe;Klapib',
      '2026-11-01 – 2026-11-30;Esitatud;Käibemaks (lahter 4);240,00;240,00;240,00;250,00;0,00;10,00;0,01;Ei',
      '2026-11-01 – 2026-11-30;Esitatud;Sisendkäibemaks (lahter 5);120,00;120,00;120,00;120,00;0,00;0,00;0,01;Jah',
      '2026-12-01 – 2026-12-31;Esitamata;Käibemaks (lahter 4);480,00;;480,00;480,00;0,00;0,00;0,01;Jah',
      '2026-12-01 – 2026-12-31;Esitamata;Sisendkäibemaks (lahter 5);0,00;;0,00;0,00;0,00;0,00;0,00;Jah',
      'Kokku;;Käibemaks (lahter 4);720,00;240,00;720,00;730,00;;;;',
      'Kokku;;Sisendkäibemaks (lahter 5);120,00;120,00;120,00;120,00;;;;',
      'Kontroll;Kontod;Algsaldo;Liikumine;Tasaarveldused;Lõppsaldo;Pearaamat;Maksukuupäeva vahe;;;',
      'Käibemaks (lahter 4);2410, 2411;0,00;730,00;-240,00;490,00;730,00;0,00;;;',
      'Sisendkäibemaks (lahter 5);1310;0,00;120,00;-120,00;0,00;120,00;0,00;;;',
    ]);
  });

  it('over the cap an unknown figure is an empty field, and no line says a plain Yes', () => {
    const rows = lines(vatReconciliationCsv(report(KMD_OVER_THE_CAP_JSON), 'en'));

    // The mark and the accounts hold a comma, so en quotes them.
    expect(rows[1]).toBe('2026-11-01 – 2026-11-30,Filed,Output VAT (box 4),240.00,240.00,240.00,,0.00,,0.01,"Yes, without the ledger"');
    expect(rows[5]).toBe('Total,,Output VAT (box 4),720.00,240.00,720.00,,,,,');
    expect(rows[8]).toBe('Output VAT (box 4),"2410, 2411",0.00,,,490.00,,,,,');
    expect(rows.filter((row) => row.endsWith(',Yes'))).toEqual([]);
  });

  it('the server’s figures in their own columns, padded and never rounded or added up; an amendment due is said', () => {
    expect(lines(vatReconciliationCsv(report(DISTINCT_FIGURES_JSON), 'en'))).toEqual([
      'Period,Status,Check,Declared,Filed,Booked,Ledger,Box difference,Ledger difference,Allowance,Reconciles',
      '2026-11-01 – 2026-11-30,Amended (Amendment due),Output VAT (box 4),1101.01,1102.02,1103.03,1104.04,-2.15,1.16,0.17,No',
      '2026-12-01 – 2026-12-31,Filed (Amendment due),Output VAT (box 4),2201.50,2202.12,2203.13,2204.145,-1.25,-3.26,0.27,No',
      'Total,,Output VAT (box 4),9301.31,9302.32,9303.33,9304.34,,,,',
      'Check,Accounts,Opening balance,Movement,Settlements,Closing balance,Ledger,Tax date difference,,,',
      'Output VAT (box 4),"2410, 2411",-401.41,402.42,-403.43,404.44,405.45,-406.46,,,',
    ]);
  });

  it('a return without checks: one line per period, nothing that looks compared, no accounts', () => {
    expect(lines(vatReconciliationCsv(report(VD_NO_CHECKS_JSON), 'en')).slice(1)).toEqual(['2026-11-01 – 2026-11-30,Open,,,,,,,,,', '2026-12-01 – 2026-12-31,Open,,,,,,,,,']);
  });

  it.each(['en', 'et'] as const)('a check whose name could be a formula is text (%s)', (locale) => {
    const odd = report(KMD_NOV_DEC_JSON);
    for (const period of odd.periods) period.checks[0]!.labels = { en: '=1+1', et: '=1+1' };
    const separator = locale === 'et' ? ';' : ',';

    const rows = lines(vatReconciliationCsv(odd, locale));

    expect(rows[1]!.split(separator)[2]).toBe("'=1+1");
    expect(rows[5]!.split(separator)[2]).toBe("'=1+1");
    expect(rows[8]!.split(separator)[0]).toBe("'=1+1");
  });

  it('[PROPERTY] over random answers: a line per period and check in the server’s order, each with exactly the server’s figures', () => {
    let seed = 95;
    const next = (max: number) => (seed = (seed * 48271) % 2147483647) % max;
    const money = () => `${next(4) === 0 ? '-' : ''}${next(1_000_000)}.${String(next(100)).padStart(2, '0')}`;
    const maybe = () => (next(4) === 0 ? null : money());
    const template = report(KMD_NOV_DEC_JSON);
    for (let run = 0; run < 100; run++) {
      const periods = Array.from({ length: 1 + next(24) }, (_, i) => ({
        ...template.periods[0]!,
        start: `20${10 + i}-01-01`,
        end: `20${10 + i}-12-31`,
        checks: template.periods[0]!.checks.map((c) => ({
          ...c,
          declared: money(),
          filed: maybe(),
          booked: money(),
          ledger: maybe(),
          boxDifference: money(),
          ledgerDifference: maybe(),
          allowance: money(),
        })),
      }));

      const rows = lines(vatReconciliationCsv({ ...template, periods }, 'et')).map((line) => line.split(';'));

      const field = (value: string | null) => (value === null ? '' : value.replace('.', ','));
      const expected = periods.flatMap((p) =>
        p.checks.map((c) => [`${p.start} – ${p.end}`, c.labels.et, ...[c.declared, c.filed, c.booked, c.ledger, c.boxDifference, c.ledgerDifference, c.allowance].map(field)]),
      );
      expect(rows.slice(1, 1 + expected.length).map((r) => [r[0], r[2], ...r.slice(3, 10)]), `run ${run}`).toEqual(expected);
      expect(new Set(rows.map((r) => r.length)), `run ${run}: every line has as many fields`).toEqual(new Set([11]));
    }
  });
});
