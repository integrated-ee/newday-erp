import type { RecordAction } from '../contracts/types';
import { actionSearch, lockedFieldsFor } from './recordModel';

// Review of #255, minors 4 and 5.

const restore: RecordAction = {
  command: 'customer.restore-version',
  prefill: { customerId: '$self', version: '$historyVersion', expectedVersion: '$version' },
};

describe('lockedFieldsFor with the prefilled values (minor 5)', () => {
  it('locks the version only when it was prefilled', () => {
    expect(lockedFieldsFor(restore, { customerId: { id: 'cust-1', label: 'A' }, expectedVersion: 3 })).toEqual(['customerId']);
    expect([...lockedFieldsFor(restore, { customerId: { id: 'cust-1', label: 'A' }, version: 1 })].sort()).toEqual(['customerId', 'version']);
  });
});

describe('actionSearch (minor 4)', () => {
  it('a restore carries the History row\'s version and the version on screen', () => {
    expect(actionSearch(restore, { customerId: { id: 'cust-1' }, version: 1, expectedVersion: 3 })).toBe('?version=1&expected=3');
  });

  it('an Edit carries the version on screen', () => {
    const edit: RecordAction = { command: 'customer.update', prefill: { customerId: '$self', expectedVersion: '$version' } };
    expect(actionSearch(edit, { customerId: { id: 'cust-1' }, expectedVersion: 2 })).toBe('?expected=2');
  });

  it('an action with neither has no query string', () => {
    const post: RecordAction = { command: 'sales.post-invoice', prefill: { customerId: '$self', postingDate: '$today' } };
    expect(actionSearch(post, { customerId: { id: 'cust-1' }, postingDate: '2026-11-10' })).toBe('');
  });
});
