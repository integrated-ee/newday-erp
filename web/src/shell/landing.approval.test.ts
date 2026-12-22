import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptResult, parseJsonExact } from '../api/adapt';
import { landingAfterCommit } from './landing';

// #812: a page lands on the record a commit made (spec ui-polish U50-U52). A command a policy rule holds for approval
// made nothing: its answer only proposes the record (committed false, policy.approvalId). The page must not go to a
// record that does not exist, so `landingAfterCommit` gives no landing for the adapted held answer, while the same
// answer committed lands as before (the control).

const COMPANY = '0d000000-0000-4000-8000-0000000000c1';
const records = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8'))).records ?? [];

function answer(committed: boolean) {
  return parseJsonExact(
    JSON.stringify({
      planId: '9a000000-0000-4000-8000-000000000812',
      mode: 'execute',
      committed,
      duplicate: false,
      succeeded: true,
      steps: [
        {
          command: 'sales.post-invoice',
          commandId: 'c-812',
          succeeded: true,
          events: [{ stream: `sales.invoice/${COMPANY}:SI-1`, type: 'sales.invoice-posted', data: { number: 'SI-1' } }],
          journalEntries: [],
          numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }],
          errors: [],
          records: [],
          warnings: [],
        },
      ],
      errors: [],
      warnings: [],
      policy: committed
        ? null
        : { level: 'approval-required', rule: 'hold-invoices', policyVersion: 2, consequenceClass: false, approvalId: '5a1e0000-0000-4000-8000-000000000812', noticeId: null, followUp: null },
    }),
  );
}

describe('#812 landingAfterCommit and a command held for approval', () => {
  it('control: the committed invoice lands on its record', () => {
    expect(landingAfterCommit(adaptResult(answer(true), 'committed', 'c-812'), records)?.path).toBe('/records/sales-invoice/SI-1');
  });

  it('the held invoice lands nowhere: SI-1 does not exist yet', () => {
    expect(landingAfterCommit(adaptResult(answer(false), 'committed', 'c-812'), records)).toBeNull();
  });
});
