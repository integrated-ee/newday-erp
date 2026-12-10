import { act, screen, waitFor, within } from '@testing-library/react';
import type { ExplainedEntry, Explanation, ExplainTarget } from '../contracts/types';
import { deferred, fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  documentExplanation,
  documentTarget,
  explainName,
  invoiceEntry,
  vatLine,
  vatLineExplanation,
  vatLineTarget,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { ExplainPanel } from './ExplainPanel';
import type { ExplainPanelProps } from './types';

// Review fixes for the explain panel (#119): a page that arrives after the person has drilled away
// must not land on the wrong explanation, and keyboard focus follows the subject when drilling and
// going back (visual language: keyboard first).

type Client = ReturnType<typeof fakeClient>;

const sameTarget = (a: ExplainTarget, b: ExplainTarget) => JSON.stringify(a) === JSON.stringify(b);

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

/** The VAT account's balance: SI-1's VAT line on the first page, SI-2's on the second. */
const vatBalanceTarget: ExplainTarget = { kind: 'balance', account: '2410' };

const si2VatEntry: ExplainedEntry = {
  ...invoiceEntry,
  sequence: '18',
  documentNo: 'SI-2',
  description: 'Sales invoice SI-2',
  amount: '-24.00',
  lines: [{ ...vatLine, amount: '-24.00', credit: '24.00' }],
  command: { ...invoiceEntry.command, commandId: '55555555-5555-4555-8555-555555555555', streams: ['sales.invoice/SI-2'] },
};

const vatBalanceFirstPage: Explanation = {
  target: vatBalanceTarget,
  amount: '-96.00',
  currency: 'EUR',
  entryCount: 2,
  truncated: true,
  entries: [{ ...invoiceEntry, amount: '-72.00', lines: [vatLine] }],
};

const vatBalanceSecondPage: Explanation = { ...vatBalanceFirstPage, truncated: false, entries: [si2VatEntry] };

function renderPanel(props: Partial<ExplainPanelProps> & { client: Client }) {
  const onOpenRecord = vi.fn();
  const onClose = vi.fn();
  const utils = renderIn(
    <ExplainPanel
      target={vatBalanceTarget}
      title="Balance — account 2410"
      companyId="co-1"
      records={allRecords}
      commandLabel={commandLabel}
      onOpenRecord={onOpenRecord}
      onClose={onClose}
      {...props}
    />,
  );
  return { onOpenRecord, onClose, ...utils };
}

describe('ExplainPanel review: a page that arrives after drilling away', () => {
  it('does not land on the line view; the line view stays, and Back still returns to the balance', async () => {
    // [SCENARIO] Review finding on #119: "Show more entries" is a request in flight. If the person drills
    // into a line before it answers, the late page belongs to the balance, not to the line now on screen.
    // Appending it there would show SI-2's VAT entry as part of SI-1's VAT line - a wrong explanation of a
    // number, which is the one thing this panel must never do.
    const paging = deferred<Explanation | null>();
    const client = fakeClient();
    client.explain.mockImplementation(async (target, _companyId, page) => {
      if (sameTarget(target, vatBalanceTarget)) return page?.after ? paging.promise : vatBalanceFirstPage;
      if (sameTarget(target, vatLineTarget)) return vatLineExplanation;
      return null;
    });
    const { user } = renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });

    await user.click(await within(panel).findByRole('button', { name: 'Show more entries' }));
    await waitFor(() => expect(client.explain.mock.calls.some(([t, , p]) => sameTarget(t, vatBalanceTarget) && p?.after === '17')).toBe(true));

    await user.click(within(panel).getByRole('button', { name: explainName('account 2410', '72.00') }));
    await within(panel).findByRole('table', { name: 'How this line was made' });

    await act(async () => paging.resolve(vatBalanceSecondPage));
    await settle();

    expect(
      within(panel).getAllByRole('table', { name: 'How this line was made' }),
      'the late balance page must not add entries to the line view',
    ).toHaveLength(1);
    expect(panel).not.toHaveTextContent('SI-2');
    expect(within(panel).queryByRole('button', { name: explainName('account 2410', '24.00') })).not.toBeInTheDocument();

    await user.click(within(panel).getByRole('button', { name: 'Back' }));

    expect(await within(panel).findByRole('button', { name: explainName('account 2410', '72.00') })).toBeInTheDocument();
    expect(within(panel).queryByRole('table', { name: 'How this line was made' })).not.toBeInTheDocument();
    expect(within(panel).getByText('Amount')).toBeInTheDocument();
    expect(panel).toHaveTextContent(/-96\.00\s?EUR/);
  });
});

describe('ExplainPanel review: focus follows the subject', () => {
  async function drillIntoVatLine() {
    const client = fakeClient();
    client.explain.mockImplementation(async (target) => {
      if (sameTarget(target, documentTarget)) return documentExplanation;
      if (sameTarget(target, vatLineTarget)) return vatLineExplanation;
      return null;
    });
    const utils = renderPanel({ client, target: documentTarget, title: 'Total — SI-1' });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await utils.user.click(await within(panel).findByRole('button', { name: explainName('account 2410', '72.00') }));
    await within(panel).findByRole('table', { name: 'How this line was made' });
    return { panel, ...utils };
  }

  /** The focused element, which must be inside the dialog and be exactly the subject text. */
  function expectFocusOnSubject(panel: HTMLElement, subject: string) {
    const focused = document.activeElement as HTMLElement | null;
    expect(focused, 'focus must not fall back to the page body').not.toBe(document.body);
    expect(focused && panel.contains(focused), 'focus must stay inside the explain dialog').toBe(true);
    expect(focused?.textContent?.trim(), `focus must be on the subject "${subject}"`).toBe(subject);
  }

  it('after drilling into a line, focus is on the line\'s subject "SI-1, account 2410"', async () => {
    // [SCENARIO] Review finding on #119: clicking a line amount replaces the content the person was on,
    // so the focused button disappears. Focus must move to the new subject inside the dialog - left on the
    // body, a keyboard or screen-reader user is thrown out of the panel and does not hear what is now
    // explained.
    const { panel } = await drillIntoVatLine();
    await waitFor(() => expectFocusOnSubject(panel, 'SI-1, account 2410'));
  });

  it('after Back, focus is on the previous subject "Total — SI-1"', async () => {
    // [SCENARIO] Review finding on #119: Back is the same kind of content swap; focus returns to the
    // subject of the explanation the person came back to, inside the dialog.
    const { panel, user } = await drillIntoVatLine();
    await user.click(within(panel).getByRole('button', { name: 'Back' }));
    await within(panel).findByRole('button', { name: explainName('account 1200', '372.00') });
    await waitFor(() => expectFocusOnSubject(panel, 'Total — SI-1'));
  });
});
