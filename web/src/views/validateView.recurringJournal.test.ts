import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { postRecurringJournalView, recurringJournalListView, recurringJournalView, updateRecurringJournalView } from '../test/recurringJournalFixtures';
import { validateView, type ViewIssue } from './viewDefinition';

// Spec docs/specs/recurring-journal-ui.md RJ40 and RJ70 (#366): the shipped recurring journal views are untrusted data,
// validated against the REAL generated contracts before the app uses them (an invalid view is dropped, so a list or
// form that silently fails validation would never show).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);
const allForms = [recurringJournalView, updateRecurringJournalView, postRecurringJournalView];

describe('validateView: recurring journal views (RJ40, RJ70)', () => {
  it('RJ40: the create form with debitCredit on lines[].amount is valid on the real journal.create-recurring contract', () => {
    expect(validateView(recurringJournalView, catalog)).toEqual([]);
  });

  it('RJ40: the change form is valid on the real journal.update-recurring contract', () => {
    expect(validateView(updateRecurringJournalView, catalog)).toEqual([]);
  });

  it('RJ40: the Post now form with its preview and $today default is valid on the real journal.post-recurring contract', () => {
    expect(validateView(postRecurringJournalView, catalog)).toEqual([]);
  });

  it('RJ70: the Recurring journals list is valid once journal.recurring-list is in the real contracts', () => {
    expect(validateView(recurringJournalListView, catalog, allForms)).toEqual([]);
  });

  it('a template form naming a field its command lacks is refused (postingDate is not a template member)', () => {
    const view: Json = { ...recurringJournalView, sections: [{ id: 'header', columns: 2, fields: [{ field: 'code' }, { field: 'postingDate' }] }] };

    expect(codes(validateView(view, catalog)).some((c) => c.startsWith('view.unknown-field'))).toBe(true);
  });
});
