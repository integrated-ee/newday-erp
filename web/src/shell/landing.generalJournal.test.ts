import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { result } from '../test/fixtures';
import { landingAfterCommit } from './landing';

// Spec docs/specs/general-journal-ui.md GJU28 (#363), ui-polish U50: after posting a general journal the person lands on
// its record. The record type comes from the REAL generated metadata (the general-journal record on stream category
// ledger.journal); the event's stream key carries the company prefix as the real server sends it.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const records = catalog.records ?? [];
const company = '00000000-0000-0000-0000-0000000000c1';

describe('GJU28: landing after a general journal commit', () => {
  it('journal.post lands on /records/general-journal/GJ-1 with "Posted GJ-1"', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'ledger.journal-posted', stream: `ledger.journal/${company}:GJ-1`, data: { no: 'GJ-1' } }],
        numbers: [{ series: 'GJ', number: 'GJ-1', preview: false }],
        journalLines: [
          { account: '4100', accountName: 'Muud tegevuskulud', description: 'Office rent', debit: '500.00', credit: '0.00', currency: 'EUR' },
          { account: '2000', accountName: 'Lühiajalised laenud', description: 'November rent accrual', debit: '0.00', credit: '500.00', currency: 'EUR' },
        ],
      }),
      records,
    );

    expect(landing).toEqual({
      entity: 'general-journal',
      id: 'GJ-1',
      path: '/records/general-journal/GJ-1',
      notice: { en: 'Posted GJ-1', et: 'Kinnitatud GJ-1' },
    });
  });

  it('journal.reverse lands back on the journal it reversed', () => {
    const landing = landingAfterCommit(
      result({
        status: 'committed',
        events: [{ type: 'ledger.journal-reversed', stream: `ledger.journal/${company}:GJ-1`, data: { no: 'GJ-1', postingDate: '2026-11-30' } }],
      }),
      records,
    );

    expect(landing?.path).toBe('/records/general-journal/GJ-1');
  });
});
