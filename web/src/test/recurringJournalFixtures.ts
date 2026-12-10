// The recurring journal views as docs/specs/recurring-journal-ui.md RJ40 and RJ70 describe them (#366). The shipped
// views come from the ledger module (GET /views, src/NewDay.Modules.Ledger/LedgerViews.cs) and are kept equal to these
// by hand: NewDay.Contracts.Tests checks the shipped views' shape (RecurringJournalUiContractTests), not that they equal
// this file. The web tests use these together with the REAL generated contracts (contracts/ui-metadata.json).
import type { RecordData } from '../contracts/types';
import type { ViewDefinition, ViewSection } from '../views/viewDefinition';

const header: ViewSection = { id: 'header', columns: 3, fields: [{ field: 'code' }, { field: 'description', wide: true }, { field: 'reverseNextDay' }] };
const lines: ViewSection = { id: 'lines', title: { en: 'Journal lines', et: 'Kanderead' }, columns: 1, fields: [{ field: 'lines' }] };

/** The create form on journal.create-recurring (RJ40, RJ41): Debit and Credit columns for the signed line amount. */
export const recurringJournalView: ViewDefinition = {
  id: 'journal.recurring',
  version: 1,
  kind: 'form',
  title: { en: 'New recurring journal', et: 'Uus korduv kanne' },
  command: 'journal.create-recurring',
  keywords: { en: ['recurring journal', 'standard journal'], et: ['korduv kanne', 'püsikanne'] },
  fieldHints: { 'lines[].amount': { debitCredit: true } },
  sections: [header, lines],
};

/** The change form on journal.update-recurring (RJ40, RJ48): the create form's sections; Edit prefills it. */
export const updateRecurringJournalView: ViewDefinition = {
  id: 'journal.update-recurring',
  version: 1,
  kind: 'form',
  title: { en: 'Change recurring journal', et: 'Muuda korduvat kannet' },
  command: 'journal.update-recurring',
  fieldHints: { 'lines[].amount': { debitCredit: true } },
  sections: [header, lines],
};

/** The Post now form on journal.post-recurring (RJ40, RJ60): today's date and the simulated journal before posting. */
export const postRecurringJournalView: ViewDefinition = {
  id: 'journal.post-recurring',
  version: 1,
  kind: 'form',
  title: { en: 'Post recurring journal', et: 'Kirjenda korduv kanne' },
  command: 'journal.post-recurring',
  preview: 'journal-lines',
  defaults: { postingDate: '$today' },
  sections: [{ id: 'header', columns: 2, fields: [{ field: 'code' }, { field: 'postingDate' }] }],
};

/** The list of templates (RJ70): Finance, right after General journals. */
export const recurringJournalListView: ViewDefinition = {
  id: 'journal.recurring-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Recurring journals', et: 'Korduvad kanded' },
  query: 'journal.recurring-list',
  section: { id: 'finance', title: { en: 'Finance', et: 'Finants' }, order: 30 },
  navOrder: 25,
  create: { view: 'journal.recurring' },
  keywords: { en: ['recurring journal', 'standard journal'], et: ['korduv kanne', 'püsikanne'] },
  columns: [{ field: 'code' }, { field: 'description' }, { field: 'total' }, { field: 'reverseNextDay' }],
};

export const COMPANY_ID = '00000000-0000-0000-0000-0000000000c1';

/** RENT as GET /records/recurring-journal/RENT returns it (RJ20), at `version`. */
export function rentRecord(version = 1): RecordData {
  return {
    id: 'RENT',
    entity: 'recurring-journal',
    stream: `ledger.recurring-journal/${COMPANY_ID}:RENT`,
    version,
    values: {
      code: 'RENT',
      description: 'Office rent',
      reverseNextDay: false,
      total: '500.00',
      lines: [
        { lineNo: 1, account: '4100', accountName: 'Muud tegevuskulud', description: null, debit: '500.00', credit: '0.00', amount: '500.00', dimensions: null, dimensionValues: null },
        { lineNo: 2, account: '1020', accountName: 'Arvelduskontod', description: null, debit: '0.00', credit: '500.00', amount: '-500.00', dimensions: null, dimensionValues: null },
      ],
    },
  };
}

/** PARENT as its record returns it (RJ21): a dimension on line 1, a line without its own text. */
export function parentRecord(version = 1): RecordData {
  return {
    id: 'PARENT',
    entity: 'recurring-journal',
    stream: `ledger.recurring-journal/${COMPANY_ID}:PARENT`,
    version,
    values: {
      code: 'PARENT',
      description: 'Parent company recharge',
      reverseNextDay: false,
      total: '500.00',
      lines: [
        {
          lineNo: 1,
          account: '4100',
          accountName: 'Muud tegevuskulud',
          description: 'Management fee',
          debit: '300.00',
          credit: '0.00',
          amount: '300.00',
          dimensions: [{ dimension: 'DEPT', value: 'SALES' }],
          dimensionValues: 'DEPT=SALES',
        },
        { lineNo: 2, account: '4100', accountName: 'Muud tegevuskulud', description: 'IT services', debit: '200.00', credit: '0.00', amount: '200.00', dimensions: null, dimensionValues: null },
        { lineNo: 3, account: '2000', accountName: 'Lühiajalised laenud', description: null, debit: '0.00', credit: '500.00', amount: '-500.00', dimensions: null, dimensionValues: null },
      ],
    },
  };
}
