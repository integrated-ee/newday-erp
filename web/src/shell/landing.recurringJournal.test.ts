import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptResult, parseJsonExact } from '../api/adapt';
import { result } from '../test/fixtures';
import { landingAfterCommit } from './landing';

// Spec docs/specs/recurring-journal-ui.md RJ47 and RJ61 (#366), ui-polish U50-U52: after creating or changing a template
// the person lands on its record (a saved master-data record, no number: "Saved"); after Post now on the journal it
// posted. The record types come from the REAL generated metadata (recurring-journal on record category
// ledger.recurring-journal); stream keys carry the company prefix as the real server sends them.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];
const company = '00000000-0000-0000-0000-0000000000c1';

describe('RJ47: landing after journal.create-recurring', () => {
  it('the server\'s result with the saved record lands on /records/recurring-journal/RENT with "Saved"', () => {
    // The wire result of a committed create: no events, one saved record (StepOutcome.records), as the server sends it.
    const wire = {
      planId: '00000000-0000-4000-8000-000000000001',
      mode: 'Execute',
      committed: true,
      duplicate: false,
      succeeded: true,
      steps: [
        {
          command: 'journal.create-recurring',
          commandId: '00000000-0000-4000-8000-000000000002',
          succeeded: true,
          events: [],
          journalEntries: [],
          numbers: [],
          errors: [],
          records: [{ record: `ledger.recurring-journal/${company}:RENT`, version: 1, data: { code: 'RENT', description: 'Office rent' } }],
          warnings: [],
        },
      ],
      errors: [],
      warnings: [],
    };

    const landing = landingAfterCommit(adaptResult(wire, 'committed', '00000000-0000-4000-8000-000000000002'), records, company);

    expect(landing).toEqual({
      entity: 'recurring-journal',
      id: 'RENT',
      path: '/records/recurring-journal/RENT',
      notice: { en: 'Saved', et: 'Salvestatud' },
    });
  });

  it('a code with a hyphen lands on its own record', () => {
    const landing = landingAfterCommit(
      result({ status: 'committed', events: [{ type: 'record.saved', stream: `ledger.recurring-journal/${company}:LOAN-INT`, data: {} }] }),
      records,
      company,
    );

    expect(landing?.path).toBe('/records/recurring-journal/LOAN-INT');
  });
});

describe('RJ61: landing after Post now', () => {
  it('journal.post-recurring lands on the journal it posted with "Posted GJ-1"', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'ledger.journal-posted', stream: `ledger.journal/${company}:GJ-1`, data: { no: 'GJ-1', recurringCode: 'RENT' } }],
        numbers: [{ series: 'GJ', number: 'GJ-1', preview: false }],
        journalLines: [
          { account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', currency: 'EUR' },
          { account: '1020', accountName: 'Arvelduskontod', description: 'Office rent', debit: '0.00', credit: '500.00', currency: 'EUR' },
        ],
      }),
      records,
      company,
    );

    expect(landing).toEqual({
      entity: 'general-journal',
      id: 'GJ-1',
      path: '/records/general-journal/GJ-1',
      notice: { en: 'Posted GJ-1', et: 'Kinnitatud GJ-1' },
    });
  });
});
