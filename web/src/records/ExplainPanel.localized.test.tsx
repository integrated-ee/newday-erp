import { screen, within } from '@testing-library/react';
import type { Explanation, ExplainTarget, Locale, MessageCatalog } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, invoiceEntry, revenueLine, vatLine, vatLineExplanation, vatLineTarget } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { ExplainPanel } from './ExplainPanel';

// docs/specs/explain-palette-et.md E15 and E19 (#241, #242): the explain panel shows a revenue line's facts (the
// document lines and the posting setup rows), labels and values in the UI language from the catalogue, the line's
// amount as debit or credit, and plain words when a line has nothing more to say.

const catalog: MessageCatalog = {
  errors: {},
  facts: {
    'posting.source-line': { label: { en: 'Document line', et: 'Dokumendi rida' }, kind: 'amount' },
    'posting.setup': { label: { en: 'Posting setup', et: 'Konteerimise seadistus' }, kind: 'text' },
    'tax.category': { label: { en: 'Tax category', et: 'Maksukategooria' }, kind: 'text' },
    'tax.treatment': { label: { en: 'Tax treatment', et: 'Maksustamise viis' }, kind: 'enum' },
    'tax.rate': { label: { en: 'Tax rate (%)', et: 'Maksumäär (%)' }, kind: 'number' },
    'tax.valid-from': { label: { en: 'Rate valid from', et: 'Määr kehtib alates' }, kind: 'date' },
    'tax.date': { label: { en: 'Tax date', et: 'Maksukuupäev' }, kind: 'date' },
    'tax.base': { label: { en: 'Tax base', et: 'Maksustatav summa' }, kind: 'amount' },
  },
  values: { 'tax.treatment': { normal: { en: 'Normal', et: 'Tavaline' } } },
  scopes: {},
};

const revenueTarget: ExplainTarget = { kind: 'line', sequence: '17', line: 1 };
const revenueWithFacts = {
  ...revenueLine,
  amount: '-371.00',
  credit: '371.00',
  facts: [
    { code: 'posting.source-line', label: 'Document line', value: '300.00', source: 'sales.invoice/SI-2' },
    { code: 'posting.source-line', label: 'Document line', value: '50.00', source: 'sales.invoice/SI-2' },
    { code: 'posting.source-line', label: 'Document line', value: '21.00', source: 'sales.invoice/SI-2' },
    { code: 'posting.setup', label: 'Posting setup', value: 'DOMESTIC × SERVICES', source: 'finance.general-posting-setup/demo:DOMESTIC:SERVICES' },
    { code: 'posting.setup', label: 'Posting setup', value: 'DOMESTIC × GOODS', source: 'finance.general-posting-setup/demo:DOMESTIC:GOODS' },
  ],
};
const revenueExplanation: Explanation = {
  target: revenueTarget,
  amount: '-371.00',
  currency: 'EUR',
  entryCount: 1,
  truncated: false,
  entries: [{ ...invoiceEntry, amount: '-371.00', lines: [revenueWithFacts] }],
};

function renderLine(target: ExplainTarget, explanation: Explanation, locale: Locale, withCatalog = true) {
  const client = fakeClient();
  client.explain.mockResolvedValue(explanation);
  const panel = (
    <ExplainPanel
      target={target}
      title="SI-2, account 3000"
      client={client}
      companyId="co-1"
      records={allRecords}
      commandLabel={commandLabel}
      onOpenRecord={() => {}}
      onClose={() => {}}
    />
  );
  return renderIn(withCatalog ? <ServerTextContext.Provider value={catalog}>{panel}</ServerTextContext.Provider> : panel, locale);
}

const rows = (table: HTMLElement) =>
  within(table)
    .getAllByRole('row')
    .slice(1)
    .map((r) => within(r).getAllByRole('cell').map((c) => c.textContent?.trim()));

describe('ExplainPanel: a revenue line in Estonian (E19)', () => {
  it('lists the document lines and the setup rows with Estonian labels and amounts', async () => {
    renderLine(revenueTarget, revenueExplanation, 'et');
    const panel = await screen.findByRole('dialog', { name: 'Selgitus' });
    const facts = await within(panel).findByRole('table', { name: 'Kuidas see rida tekkis' });
    expect(rows(facts)).toEqual([
      ['Dokumendi rida', '300,00'],
      ['Dokumendi rida', '50,00'],
      ['Dokumendi rida', '21,00'],
      ['Konteerimise seadistus', 'DOMESTIC × SERVICES'],
      ['Konteerimise seadistus', 'DOMESTIC × GOODS'],
    ]);
  });

  it('the VAT line facts read in Estonian, the treatment by its label', async () => {
    renderLine(vatLineTarget, vatLineExplanation, 'et');
    const panel = await screen.findByRole('dialog', { name: 'Selgitus' });
    const facts = await within(panel).findByRole('table', { name: 'Kuidas see rida tekkis' });
    expect(rows(facts)).toEqual([
      ['Maksukategooria', 'STANDARD'],
      ['Maksustamise viis', 'Tavaline'],
      ['Maksumäär (%)', '24'],
      ['Määr kehtib alates', '01.07.2025'],
      ['Maksukuupäev', '05.11.2026'],
      ['Maksustatav summa', '300,00'],
    ]);
    expect(panel).not.toHaveTextContent(/Tax (category|treatment|rate|date|base)/);
  });
});

describe('ExplainPanel: debit and credit, empty lines (E15)', () => {
  it('a line target reads Credit with the amount, not a signed amount', async () => {
    renderLine(revenueTarget, revenueExplanation, 'en');
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByRole('table', { name: 'How this line was made' });
    expect(panel).toHaveTextContent(/Credit\s*371\.00\s?EUR/);
    expect(panel).not.toHaveTextContent(/[-−]371\.00/);
  });

  it('in Estonian the line reads Kreedit 371,00 EUR', async () => {
    renderLine(revenueTarget, revenueExplanation, 'et');
    const panel = await screen.findByRole('dialog', { name: 'Selgitus' });
    await within(panel).findByRole('table', { name: 'Kuidas see rida tekkis' });
    expect(panel).toHaveTextContent(/Kreedit\s*371,00\s?EUR/);
  });

  it('a debit line target reads Debit', async () => {
    const receivable: Explanation = {
      ...revenueExplanation,
      target: { kind: 'line', sequence: '17', line: 0 },
      amount: '456.89',
      entries: [{ ...invoiceEntry, amount: '456.89', lines: [{ ...vatLine, index: 0, account: '1200', amount: '456.89', debit: '456.89', credit: '0' }] }],
    };
    renderLine({ kind: 'line', sequence: '17', line: 0 }, receivable, 'en');
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByRole('table', { name: 'How this line was made' });
    expect(panel).toHaveTextContent(/Debit\s*456\.89\s?EUR/);
  });

  it('a line without facts says "No further details for this line." in plain words', async () => {
    const plain = { ...vatLineExplanation, entries: [{ ...vatLineExplanation.entries[0]!, lines: [{ ...vatLine, facts: [] }] }] };
    renderLine(vatLineTarget, plain, 'en', false);
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(await within(panel).findByText('No further details for this line.')).toBeInTheDocument();
    expect(within(panel).queryByText(/module/i)).not.toBeInTheDocument();
  });
});
