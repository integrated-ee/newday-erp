import { screen, within } from '@testing-library/react';
import type { Explanation } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, invoiceEntry, receivableLine } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { flat, rateText, rateWarning, realMessages } from '../test/warningFixtures';
import { ExplainPanel } from './ExplainPanel';

// docs/specs/command-warnings.md CW96 (#324): an explain entry whose command trace has CW48's warning shows, under the
// command's reason, Warnings and the warning's text (alone, decision 14); a trace without warnings shows no list.

const target = { kind: 'line' as const, sequence: '21', line: 0 };

function explanation(warnings: Explanation['entries'][number]['command']['warnings']): Explanation {
  return {
    target,
    amount: '80.00',
    currency: 'EUR',
    entryCount: 1,
    truncated: false,
    entries: [
      {
        ...invoiceEntry,
        sequence: '21',
        documentNo: 'PR-1',
        description: 'Received payment PR-1',
        amount: '80.00',
        lines: [{ ...receivableLine, account: '1020', amount: '80.00', debit: '80.00', credit: '0' }],
        command: { ...invoiceEntry.command, command: 'payment.record-received', reason: 'Bank statement 21 Nov', warnings },
      },
    ],
  };
}

function render(value: Explanation) {
  const client = fakeClient();
  client.explain.mockResolvedValue(value);
  return renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <ExplainPanel
        target={target}
        title="PR-1, account 1020"
        client={client}
        companyId="co-1"
        records={allRecords}
        commandLabel={commandLabel}
        onOpenRecord={() => {}}
        onClose={() => {}}
      />
    </ServerTextContext.Provider>,
    'en',
  );
}

describe('CW96 explain shows the posting command’s warnings', () => {
  it('under the reason: Warnings and the text, without a field label', async () => {
    // [SCENARIO] CW96
    render(explanation([rateWarning]));

    const panel = await screen.findByRole('dialog');
    const reason = await within(panel).findByText(/Bank statement 21 Nov/);
    const text = flat(panel);
    expect(text).toContain('Warnings');
    expect(text).toContain(rateText.en);
    expect(text).not.toContain(`Amount in account currency: ${rateText.en}`);
    const warning = within(panel).getByText((_, el) => el !== null && el.children.length === 0 && flat(el).includes('implies a rate of 1.25'));
    expect(reason.compareDocumentPosition(warning) & Node.DOCUMENT_POSITION_FOLLOWING, 'the warnings come under the reason').toBeTruthy();
  });

  it('a trace without warnings shows no warning list', async () => {
    render(explanation([]));

    const panel = await screen.findByRole('dialog');
    await within(panel).findByText(/Bank statement 21 Nov/);
    expect(within(panel).queryByText('Warnings')).not.toBeInTheDocument();
    expect(panel.querySelector('.notice.notice-warning')).toBeNull();
  });
});
