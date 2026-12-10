import { parseJsonExact } from '../api/adapt';
import { adaptAgedReport, adaptGlDetailPage, adaptReportResult } from '../api/reports';
import { AGED_RECEIVABLES_JSON, GL_MARCH_APRIL_JSON, OPT_MARCH_JSON, TB_MARCH_JSON } from '../test/reportFixtures';
import { agedCsv, csvFileName, glDetailCsv, statementCsv } from './csv';

// docs/specs/reports-and-navigation-ui.md RN51 (#365): CSV from the results (never from the page's text), in the UI
// language's spreadsheet convention: en ',' and '.', et ';' and ','. A byte order mark first, every line ended by CRLF,
// no thousands separators, dates yyyy-MM-dd, quoting as RFC 4180.

const BOM = '﻿';
const lines = (csv: string) => {
  expect(csv.startsWith(BOM)).toBe(true);
  expect(csv.endsWith('\r\n')).toBe(true);
  return csv.slice(1, -2).split('\r\n');
};

const tb = () => adaptReportResult(parseJsonExact(TB_MARCH_JSON));

describe('statementCsv', () => {
  it('en: header of the shown captions, one line per row, exact amounts with a dot and no grouping', () => {
    expect(lines(statementCsv(tb(), 'en'))).toEqual([
      'Description,Opening balance,Debit,Credit,Net change,Closing balance',
      '1000 Bank,2500.00,0.00,0.00,0.00,2500.00',
      '1200 Receivables,0.00,1240.00,0.00,1240.00,1240.00',
      '2100 Payables,0.00,0.00,300.00,-300.00,-300.00',
      '2410 VAT payable,0.00,0.00,240.00,-240.00,-240.00',
      '2900 Share capital,-2500.00,0.00,0.00,0.00,-2500.00',
      '3000 Revenue,0.00,0.00,1000.00,-1000.00,-1000.00',
      '4000 Purchases,0.00,300.00,0.00,300.00,300.00',
      'Total,0.00,1540.00,1540.00,0.00,0.00',
    ]);
  });

  it('et: semicolons, decimal commas and the Estonian captions', () => {
    const rows = lines(statementCsv(tb(), 'et'));

    expect(rows[0]).toBe('Nimetus;Algsaldo;Deebet;Kreedit;Muutus;Lõppsaldo');
    expect(rows[1]).toBe('1000 Bank;2500,00;0,00;0,00;0,00;2500,00');
    expect(rows[3]).toBe('2100 Payables;0,00;0,00;300,00;-300,00;-300,00');
    expect(rows[8]).toBe('Kokku;0,00;1540,00;1540,00;0,00;0,00');
  });

  it('a heading line has empty amount fields, an empty cell is an empty field', () => {
    const rows = lines(statementCsv(adaptReportResult(parseJsonExact(OPT_MARCH_JSON)), 'en'));

    expect(rows).toEqual(['Description,Period', 'Operations,', '3000 Revenue,1000.00', 'Sales,1000.00', 'Expenses,300.00', 'Net,700.00', 'Ratio,']);
  });

  it('quotes a field with the separator, a quote or a line break, doubling quotes; only the separator of the language counts', () => {
    const result = tb();
    result.rows[0]!.label = 'Bank, main';
    result.rows[1]!.label = 'Say "hi"';
    result.rows[2]!.label = 'Two\nlines';
    result.rows[3]!.label = 'Semi; colon';

    const en = lines(statementCsv(result, 'en'));
    const et = lines(statementCsv(result, 'et'));

    expect(en[1]!.startsWith('"1000 Bank, main",')).toBe(true);
    expect(en[2]!.startsWith('"1200 Say ""hi""",')).toBe(true);
    expect(en[4]!.startsWith('2410 Semi; colon,')).toBe(true);
    expect(et[1]!.startsWith('1000 Bank, main;')).toBe(true);
    expect(et[4]!.startsWith('"2410 Semi; colon";')).toBe(true);
    expect(statementCsv(result, 'en')).toContain('"2100 Two\nlines",');
  });

  it('pads amounts to two decimals and never rounds', () => {
    const result = tb();
    result.rows[0]!.cells[0]!.amount = '2500';
    result.rows[0]!.cells[4]!.amount = '2500.005';

    expect(lines(statementCsv(result, 'en'))[1]).toBe('1000 Bank,2500.00,0.00,0.00,0.00,2500.005');
  });
});

describe('glDetailCsv', () => {
  it('per account an opening line, its journal lines and a closing line with the totals; ISO dates', () => {
    const page = adaptGlDetailPage(parseJsonExact(GL_MARCH_APRIL_JSON));

    expect(lines(glDetailCsv(page.accounts, 'en'))).toEqual([
      'Account,Date,Document,Description,Debit,Credit,Balance',
      '1000 Bank,,,Opening balance,,,2500.00',
      '1000 Bank,2026-04-02,PAY-1,PAY-1,1240.00,,3740.00',
      '1000 Bank,2026-04-15,SAL-1,SAL-1,,800.00,2940.00',
      '1000 Bank,,,Closing balance,1240.00,800.00,2940.00',
      '1200 Receivables,,,Opening balance,,,0.00',
      '1200 Receivables,2026-03-10,INV-1,INV-1,1240.00,,1240.00',
      '1200 Receivables,2026-04-02,PAY-1,PAY-1,,1240.00,0.00',
      '1200 Receivables,,,Closing balance,1240.00,1240.00,0.00',
    ]);
  });

  it('et', () => {
    const page = adaptGlDetailPage(parseJsonExact(GL_MARCH_APRIL_JSON));
    const rows = lines(glDetailCsv(page.accounts, 'et'));

    expect(rows[0]).toBe('Konto;Kuupäev;Dokument;Selgitus;Deebet;Kreedit;Saldo');
    expect(rows[1]).toBe('1000 Bank;;;Algsaldo;;;2500,00');
    expect(rows[3]).toBe('1000 Bank;2026-04-15;SAL-1;SAL-1;;800,00;2940,00');
  });
});

describe('agedCsv', () => {
  it('one line per party, then the total; bucket captions as on the page', () => {
    const aged = adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_JSON));

    expect(lines(agedCsv(aged, 'en'))).toEqual([
      'Customer,Not due,1–30,31–60,61–90,Over 90,Total',
      'Acme OÜ,124.00,234.00,0.00,0.00,0.00,358.00',
      'Beta AS,0.00,0.00,0.00,124.00,0.00,124.00',
      'Total,124.00,234.00,0.00,124.00,0.00,482.00',
    ]);
    expect(lines(agedCsv(aged, 'et'))[0]).toBe('Klient;Tähtaeg saabumata;1–30;31–60;61–90;Üle 90;Kokku');
  });
});

describe('csvFileName', () => {
  it('names the report and its dates', () => {
    expect(csvFileName({ code: 'TB', from: '2026-03-01', to: '2026-03-31' })).toBe('TB-2026-03-01-2026-03-31.csv');
    expect(csvFileName({ code: 'gl-detail', from: '2026-03-01', to: '2026-04-30' })).toBe('gl-detail-2026-03-01-2026-04-30.csv');
    expect(csvFileName({ code: 'aged-receivables', to: '2026-11-30' })).toBe('aged-receivables-2026-11-30.csv');
    expect(csvFileName({ code: 'BS', from: null, to: '2026-04-30' })).toBe('BS-2026-04-30.csv');
  });
});
