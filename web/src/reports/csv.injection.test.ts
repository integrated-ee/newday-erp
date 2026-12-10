import { parseJsonExact } from '../api/adapt';
import { adaptAgedReport, adaptGlDetailPage, adaptReportResult } from '../api/reports';
import { AGED_RECEIVABLES_JSON, GL_MARCH_APRIL_JSON, TB_MARCH_JSON } from '../test/reportFixtures';
import { agedCsv, glDetailCsv, statementCsv } from './csv';

// Review of #365 (M1): a CSV opened in a spreadsheet must not run text from the data as a formula (CSV injection).
// Names, labels, document numbers and descriptions may come from inbound e-invoices; text that starts with = + - @, a
// tab or a carriage return gets a leading apostrophe. Amounts are numbers and are never changed (-300.00 stays).

const lines = (csv: string) => csv.slice(1, -2).split('\r\n');

describe.each(['en', 'et'] as const)('CSV neutralises formula text (%s)', (locale) => {
  const sep = locale === 'et' ? ';' : ',';
  const dec = (text: string) => (locale === 'et' ? text.replace('.', ',') : text);

  it('a statement row label "=1+1" is text; a negative amount is unchanged', () => {
    const tb = adaptReportResult(parseJsonExact(TB_MARCH_JSON));
    tb.rows[7]!.translations = [];
    tb.rows[7]!.label = '=1+1';

    const rows = lines(statementCsv(tb, locale));

    expect(rows[8]!.startsWith(`'=1+1${sep}`)).toBe(true);
    expect(rows[3]).toBe(['2100 Payables', '0.00', '0.00', '300.00', '-300.00', '-300.00'].map(dec).join(sep));
  });

  it('a party "@SUM(A1)" in an aged report is text', () => {
    const aged = adaptAgedReport(parseJsonExact(AGED_RECEIVABLES_JSON));
    aged.parties[0]!.name = '@SUM(A1)';

    expect(lines(agedCsv(aged, locale))[1]!.startsWith(`'@SUM(A1)${sep}`)).toBe(true);
  });

  it('a G/L description "+cmd" and a document "-2+3" are text; the credit amount keeps its digits', () => {
    const page = adaptGlDetailPage(parseJsonExact(GL_MARCH_APRIL_JSON));
    page.accounts[0]!.lines[1]!.description = '+cmd';
    page.accounts[0]!.lines[1]!.documentNo = '-2+3';

    const row = lines(glDetailCsv(page.accounts, locale))[3]!;

    expect(row).toBe(['1000 Bank', '2026-04-15', "'-2+3", "'+cmd", '', dec('800.00'), dec('2940.00')].join(sep));
  });

  it('a tab or carriage return at the start is neutralised too, and quoting still applies', () => {
    const tb = adaptReportResult(parseJsonExact(TB_MARCH_JSON));
    tb.rows[7]!.translations = [];
    tb.rows[7]!.label = `\t=A1${sep}x`;

    expect(statementCsv(tb, locale)).toContain(`"'\t=A1${sep}x"${sep}`);
  });
});
