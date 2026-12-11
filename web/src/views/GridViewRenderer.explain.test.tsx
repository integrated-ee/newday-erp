import { screen, waitFor, within } from '@testing-library/react';
import type { ExplainTarget, QueryMeta } from '../contracts/types';
import { customerList, fakeClient } from '../test/fixtures';
import {
  allRecords,
  balanceExplanation,
  balanceTarget,
  commandLabel,
  documentExplanation,
  documentTarget,
  explainName,
  invoiceList,
  invoiceRow,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { GridViewRendererProps } from './rendererTypes';

// U5 "click any amount" also holds in lists: the Customers list Balance and the Sales invoices list
// Total explain from the cell (Explain from a report cell). The explain button must not also open the
// row - a person asking "why is this 372.00?" must not be thrown onto another page.

type Client = ReturnType<typeof fakeClient>;
const sameTarget = (a: ExplainTarget, b: ExplainTarget) => JSON.stringify(a) === JSON.stringify(b);

function renderGrid(props: Partial<Omit<GridViewRendererProps, 'client'>> & { query: QueryMeta; client: Client }) {
  const onOpen = vi.fn();
  const onOpenRecord = vi.fn();
  const utils = renderIn(
    <GridViewRenderer companyId="co-1" currency="EUR" records={allRecords} commandLabel={commandLabel} onOpen={onOpen} onOpenRecord={onOpenRecord} {...props} />,
    'en',
  );
  return { onOpen, onOpenRecord, ...utils };
}

const balanceColumn = (q: QueryMeta): QueryMeta => ({
  ...q,
  columns: q.columns.map((c) => (c.name === 'balance' ? { ...c, hints: { ...c.hints, explain: { kind: 'balance', party: 'customer' } } } : c)),
});

describe('GridViewRenderer: explainable amounts', () => {
  it('a document-hinted Total renders an explain button per row; it opens the panel for that document, not the row', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([invoiceRow, { ...invoiceRow, id: 'SI-2', no: 'SI-2', total: '124.00' }]);
    client.explain.mockImplementation(async (target) => (sameTarget(target, documentTarget) ? documentExplanation : null));
    const { user, onOpen } = renderGrid({ query: invoiceList, client });

    const first = await screen.findByRole('button', { name: explainName('Total', '372.00') });
    expect(screen.getByRole('button', { name: explainName('Total', '124.00') })).toBeInTheDocument();
    await user.click(first);

    expect(await screen.findByRole('dialog', { name: 'Explain' })).toBeInTheDocument();
    await waitFor(() => expect(client.explain.mock.calls.some(([t, c]) => sameTarget(t, documentTarget) && c === 'co-1')).toBe(true));
    expect(onOpen).not.toHaveBeenCalled();
  });

  it('a balance-hinted column explains the party balance of the row id', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ', registrationNumber: '12345678', paymentTermsDays: '14', balance: '372.00' }]);
    client.explain.mockImplementation(async (target) => (sameTarget(target, balanceTarget) ? balanceExplanation : null));
    const { user, onOpen } = renderGrid({ query: balanceColumn(customerList), client });

    await user.click(await screen.findByRole('button', { name: explainName('Balance', '372.00') }));
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await waitFor(() => expect(client.explain.mock.calls.some(([t]) => sameTarget(t, balanceTarget))).toBe(true));
    expect(onOpen).not.toHaveBeenCalled();
    expect(await within(panel).findByText('Post sales invoice')).toBeInTheDocument();
  });

  it('the source document in the panel opens its record', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ', balance: '372.00' }]);
    client.explain.mockResolvedValue(balanceExplanation);
    const { user, onOpenRecord } = renderGrid({ query: balanceColumn(customerList), client });
    await user.click(await screen.findByRole('button', { name: explainName('Balance', '372.00') }));
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    await user.click(within(panel).queryByRole('link', { name: 'SI-1' }) ?? within(panel).getByRole('button', { name: 'SI-1' }));
    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
  });

  it('a row is still opened by clicking elsewhere in it', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([invoiceRow]);
    const { user, onOpen } = renderGrid({ query: invoiceList, client });
    await screen.findByRole('button', { name: explainName('Total', '372.00') });
    await user.click(screen.getByText('2026-11-19'));
    expect(onOpen).toHaveBeenCalledWith(invoiceRow);
  });

  it('a money column without an explain hint is plain text', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ', balance: '372.00' }]);
    renderGrid({ query: customerList, client });
    expect(await screen.findByText('372.00')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Explain/ })).not.toBeInTheDocument();
  });
});

describe('GridViewRenderer: number columns', () => {
  it('a decimal column shows no trailing zeros; money still pads to 2', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ', creditLimit: '5000.000', balance: '372.5' }]);
    renderGrid({ query: customerList, client });
    expect(await screen.findByRole('gridcell', { name: '5,000' })).toBeInTheDocument();
    expect(screen.queryByText('5,000.000')).not.toBeInTheDocument();
    expect(screen.getByRole('gridcell', { name: '372.50' })).toBeInTheDocument();
  });

  it('a decimal with a meaningful fraction keeps it, without padding', async () => {
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ', creditLimit: '2.50' }]);
    renderGrid({ query: customerList, client });
    expect(await screen.findByRole('gridcell', { name: '2.5' })).toBeInTheDocument();
  });
});

describe('GridViewRenderer: WIP reconciliation summary (#538)', () => {
  it('shows WIP account balance, referenced WIP, unreferenced difference and opens explain withoutCostObject', async () => {
    const wipQuery: QueryMeta = {
      name: 'production.wip-reconciliation',
      entity: 'production-order',
      label: { en: 'WIP reconciliation', et: 'Lõpetamata toodangu võrdlus' },
      columns: [
        { name: 'orderNo', type: 'text', required: true, label: { en: 'Order no.', et: 'Tellimuse nr' } },
        { name: 'difference', type: 'money', required: true, label: { en: 'Difference', et: 'Vahe' } },
      ],
      filters: [],
    };
    const client = fakeClient();
    client.queryPage.mockResolvedValue({
      rows: [{ id: 'MO-1', orderNo: 'MO-1', difference: '0.00' }],
      nextAfter: null,
      summary: {
        accountBalance: '3100.00',
        referencedLedgerWip: '100.00',
        unreferencedDifference: '3000.00',
        accounts: [
          {
            account: '1520',
            accountBalance: '3100.00',
            referencedLedgerWip: '100.00',
            unreferencedDifference: '3000.00',
            explainUnreferenced: { kind: 'balance', account: '1520', withoutCostObject: true },
          },
        ],
        warnings: [],
      },
    });
    client.explain.mockResolvedValue({
      target: { kind: 'balance', account: '1520', withoutCostObject: true },
      amount: '3000.00',
      currency: 'EUR',
      entryCount: 1,
      truncated: false,
      entries: [],
    });

    const { user } = renderGrid({ query: wipQuery, client });

    expect(await screen.findByText('3,100.00')).toBeInTheDocument();
    expect(screen.getByText('100.00')).toBeInTheDocument();
    expect(screen.getByText('3,000.00')).toBeInTheDocument();

    const btn = screen.getByRole('button', { name: /Explain unreferenced lines \(1520\)/i });
    await user.click(btn);
    await waitFor(() =>
      expect(
        client.explain.mock.calls.some(([t]) => sameTarget(t, { kind: 'balance', account: '1520', withoutCostObject: true })),
      ).toBe(true),
    );
  });
});
