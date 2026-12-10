import { describe, expect, it } from 'vitest';
import type { CommandResult, RecordMeta } from '../contracts/types';
import { landingAfterCommit } from './landing';

// A record action whose commit drew no number returns to its record when the commit changed it (production-web PW135):
// reversing MP-1 appends to MO-1's stream first and saves MP-1's new version after it.
const meta = (entity: string, stream: string): RecordMeta => ({ entity, label: { en: entity, et: entity }, stream, titleField: 'no', fields: [] });
const records = [meta('production-order', 'manufacturing.production-order'), meta('production-posting', 'manufacturing.production-posting')];
const reversal: CommandResult = {
  status: 'committed',
  commandId: 'c1',
  events: [
    { type: 'production.posting-reversed', stream: 'manufacturing.production-order/demo:MO-1', data: {} },
    { type: 'record.saved', stream: 'manufacturing.production-posting/demo:MP-1', data: {} },
  ],
  journalLines: [],
  numbers: [],
  errors: [],
  warnings: [],
};

describe('landingAfterCommit with the action origin', () => {
  it('lands on the record the action came from when the commit changed it', () => {
    expect(landingAfterCommit(reversal, records, 'demo', { entity: 'production-posting', id: 'MP-1' })?.path).toBe('/records/production-posting/MP-1');
  });

  it('lands on the first record when the commit drew a number (a new document, U50)', () => {
    const credit: CommandResult = {
      ...reversal,
      events: [
        { type: 'sales.credit-memo-posted', stream: 'manufacturing.production-posting/demo:MP-2', data: {} },
        { type: 'record.saved', stream: 'manufacturing.production-order/demo:MO-1', data: {} },
      ],
      numbers: [{ series: 'MP', number: 'MP-2', preview: false }],
    };
    expect(landingAfterCommit(credit, records, 'demo', { entity: 'production-order', id: 'MO-1' })?.path).toBe('/records/production-posting/MP-2');
  });

  it('lands on the first record the events name otherwise', () => {
    expect(landingAfterCommit(reversal, records, 'demo')?.path).toBe('/records/production-order/MO-1');
    expect(landingAfterCommit(reversal, records, 'demo', { entity: 'production-posting', id: 'MP-9' })?.path).toBe('/records/production-order/MO-1');
  });
});
