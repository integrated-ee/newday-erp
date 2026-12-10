// The general journal views as docs/specs/general-journal-ui.md GJU30 and GJU60 describe them (#363). The shipped views
// come from the ledger module (GET /views, src/NewDay.Modules.Ledger/LedgerViews.cs) and are kept equal to these by
// hand: NewDay.Contracts.Tests checks the shipped views' shape (GJU30, GJU60), not that they equal this file. The web
// tests use these together with the REAL generated contracts (contracts/ui-metadata.json).
import type { ViewDefinition } from '../views/viewDefinition';

/** The designed entry form on journal.post (GJU30): Debit and Credit columns for the signed line amount. */
export const generalJournalView: ViewDefinition = {
  id: 'journal.general',
  version: 1,
  kind: 'form',
  title: { en: 'New general journal', et: 'Uus pearaamatu kanne' },
  command: 'journal.post',
  preview: 'journal-lines',
  defaults: { postingDate: '$today' },
  keywords: { en: ['general journal', 'manual entry'], et: ['žurnaal', 'pearaamatu kanne', 'käsitsi kanne'] },
  fieldHints: { 'lines[].amount': { debitCredit: true } },
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'postingDate' }, { field: 'reverseOn' }, { field: 'description', wide: true }] },
    { id: 'lines', title: { en: 'Journal lines', et: 'Kanderead' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
};

/** The list of posted general journals (GJU60). */
export const generalJournalListView: ViewDefinition = {
  id: 'journal.list',
  version: 1,
  kind: 'grid',
  title: { en: 'General journals', et: 'Pearaamatu kanded' },
  query: 'journal.list',
  create: { view: 'journal.general' },
  keywords: { en: ['general journal', 'manual journal'], et: ['žurnaal', 'pearaamat'] },
  columns: [
    { field: 'number' },
    { field: 'postingDate' },
    { field: 'description' },
    { field: 'total' },
    { field: 'status' },
    { field: 'reverseOn' },
    { field: 'reversedOn' },
  ],
  filters: [{ field: 'status' }, { field: 'postingDate' }],
};
