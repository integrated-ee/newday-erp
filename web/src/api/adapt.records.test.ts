import { adaptResult } from './adapt';

// A master-data command on the real server (customer.create, customer.update) answers with the saved
// record in `steps[].records` rather than with domain events. The web app finds "Open Customer <name>"
// and the record to show from the result's events and their streams, so a saved record must surface as
// an event `record.saved` on that record's stream; without it the person has no way from "Done" to the
// customer they just created (spec U2, U3).

const companyStream = 'sales.customer/0d000000-0000-4000-8000-0000000000c1:7b1f0b8e-1111-4000-8000-000000000001';

describe('adaptResult: saved records', () => {
  it('a step with a saved record and no events yields a record.saved event on its stream with its data', () => {
    const result = adaptResult(
      {
        committed: true,
        succeeded: true,
        steps: [{ command: 'customer.create', commandId: 'c-1', succeeded: true, records: [{ record: companyStream, version: 1, data: { name: 'X' } }] }],
        errors: [],
      },
      'committed',
      'c-1',
    );
    expect(result.status).toBe('committed');
    expect(result.events).toEqual([{ type: 'record.saved', stream: companyStream, data: { name: 'X' } }]);
  });

  it('saved records come after the step\'s events, which keep their order', () => {
    const result = adaptResult(
      {
        committed: true,
        succeeded: true,
        steps: [
          {
            command: 'customer.update',
            commandId: 'c-2',
            succeeded: true,
            events: [{ stream: 'audit/1', type: 'first.happened', data: {} }],
            records: [{ record: companyStream, version: 2, data: { name: 'Y' } }],
          },
        ],
        errors: [],
      },
      'committed',
      'c-2',
    );
    expect(result.events.map((e) => e.type)).toEqual(['first.happened', 'record.saved']);
    expect(result.events[1]).toEqual({ type: 'record.saved', stream: companyStream, data: { name: 'Y' } });
  });
});
