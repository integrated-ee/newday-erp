import { invoiceJournal, result } from '../test/fixtures';
import { allRecords } from '../test/recordFixtures';
import { landingAfterCommit, withEarlierMayWait } from './landing';

// #812, second review of #871 (major 1): a commit the server answered from what it keeps (a retry of what an earlier
// send, or an approval, committed) lands on its record saying that nothing new was done; and a commit sent after an
// earlier post got no answer, not found committed, says that the earlier one may still wait for approval.

const posted = (duplicate: boolean) =>
  result({
    status: 'committed',
    ...(duplicate ? { duplicate: true } : {}),
    events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-2', data: { no: 'SI-2' } }],
    numbers: [{ series: 'SI', number: 'SI-2', preview: false }],
    journalLines: invoiceJournal,
  });

describe('#812 landingAfterCommit of a duplicate', () => {
  it('a posting: "Already posted as SI-2; nothing new was posted", on the same record', () => {
    expect(landingAfterCommit(posted(true), allRecords)).toEqual({
      entity: 'sales-invoice',
      id: 'SI-2',
      path: '/records/sales-invoice/SI-2',
      notice: { en: 'Already posted as SI-2; nothing new was posted', et: 'Juba kinnitatud numbriga SI-2; uut ei kinnitatud' },
    });
  });

  it('a number without journal lines: "Already saved as Q-3"; neither: "Already saved"', () => {
    const quote = result({ status: 'committed', duplicate: true, events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/Q-3', data: {} }], numbers: [{ series: 'Q', number: 'Q-3', preview: false }] });
    const saved = result({ status: 'committed', duplicate: true, events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-4', data: {} }] });

    expect(landingAfterCommit(quote, allRecords)?.notice).toEqual({ en: 'Already saved as Q-3; nothing new was saved', et: 'Juba salvestatud numbriga Q-3; uut ei salvestatud' });
    expect(landingAfterCommit(saved, allRecords)?.notice).toEqual({ en: 'Already saved; nothing new was saved', et: 'Juba salvestatud; uut ei salvestatud' });
  });

  it('not a duplicate: "Posted SI-2", as before', () => {
    expect(landingAfterCommit(posted(false), allRecords)?.notice).toEqual({ en: 'Posted SI-2', et: 'Kinnitatud SI-2' });
  });
});

describe('#812 withEarlierMayWait', () => {
  it('adds that what was sent before, whose answer was lost, may have been saved, or may still wait for approval', () => {
    const landing = landingAfterCommit(posted(false), allRecords)!;

    expect(withEarlierMayWait(landing)).toEqual({
      ...landing,
      notice: {
        en: 'Posted SI-2. What you sent before, whose answer was lost, may have been saved, or may still wait for approval: see the queue',
        et: 'Kinnitatud SI-2. Varem saadetu, mille vastus kadus, võib olla salvestatud või veel kinnitamist oodata: vaata töölauda',
      },
    });
  });
});
