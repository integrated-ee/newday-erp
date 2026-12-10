import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { generalJournalListView, generalJournalView } from '../test/generalJournalFixtures';
import { validateView, type ViewIssue } from './viewDefinition';

// Spec docs/specs/general-journal-ui.md GJU30 and GJU31 (#363): the designed general journal form says, as data, that a
// line's signed amount is entered as Debit and Credit (`debitCredit` on `lines[].amount`). A view is untrusted data, so
// the hint is validated against the REAL generated journal.post contract before a form uses it.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

describe('validateView: debit and credit columns (GJU30, GJU31)', () => {
  it('GJU30: the general journal form with debitCredit on lines[].amount is valid on the real journal.post contract', () => {
    expect(validateView(generalJournalView, catalog)).toEqual([]);
  });

  it('GJU60: the General journals list is valid once the journal.list query is in the real contracts', () => {
    expect(validateView(generalJournalListView, catalog, [generalJournalView])).toEqual([]);
  });

  it('GJU31: debitCredit on a text field is refused at its path', () => {
    const view: Json = { ...generalJournalView, fieldHints: { 'lines[].description': { debitCredit: true } } };

    expect(codes(validateView(view, catalog))).toContain('view.invalid-shape @ fieldHints.lines[].description.debitCredit');
  });

  it('GJU31: debitCredit on a top-level field (not a cell of a lines grid) is refused', () => {
    const view: Json = { ...generalJournalView, command: 'payment.record-received', sections: undefined, fieldHints: { amount: { debitCredit: true } } };

    expect(codes(validateView(view, catalog))).toContain('view.invalid-shape @ fieldHints.amount.debitCredit');
  });

  it('GJU31: debitCredit must be true, not another value', () => {
    for (const value of ['yes', 1, false, {}]) {
      const view: Json = { ...generalJournalView, fieldHints: { 'lines[].amount': { debitCredit: value } } };

      expect(codes(validateView(view, catalog)), JSON.stringify(value)).toContain('view.invalid-shape @ fieldHints.lines[].amount.debitCredit');
    }
  });
});
