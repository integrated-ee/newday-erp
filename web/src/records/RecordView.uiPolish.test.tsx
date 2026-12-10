import { screen } from '@testing-library/react';
import type { RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { allRecords, invoiceMeta, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec ui-polish U15 (#246): on a credited invoice "Credit memo: SC-2" was plain text, not a link; a text field the
// metadata marks as a reference to another record is a link that opens it.

const invoiceWithCreditMemo: RecordMeta = {
  ...invoiceMeta,
  fields: [
    ...invoiceMeta.fields,
    { name: 'creditMemoNo', type: 'text', required: false, reference: { entity: 'sales-credit-memo' }, label: { en: 'Credit memo', et: 'Kreeditarve' } },
  ],
};

function invoice(creditMemoNo: string | null): RecordData {
  return {
    id: 'SI-1',
    entity: 'sales-invoice',
    stream: 'sales.invoice/SI-1',
    version: 2,
    values: {
      no: 'SI-1',
      status: creditMemoNo ? 'credited' : 'posted',
      creditMemoNo,
      customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
      postingDate: '2026-11-05',
      dueDate: '2026-11-19',
      currency: 'EUR',
      lines: [],
      total: '372.00',
    },
  };
}

async function show(data: RecordData, onOpenRecord = vi.fn()) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async () => data);
  renderIn(
    <RecordView
      meta={invoiceWithCreditMemo}
      id="SI-1"
      client={client}
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={recordCommands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={onOpenRecord}
    />,
  );
  await screen.findByRole('heading', { level: 1, name: /SI-1/ });
  return onOpenRecord;
}

const linkOrButton = (name: string) => screen.queryByRole('link', { name }) ?? screen.queryByRole('button', { name });

describe('U15: a text field that references a record is a link', () => {
  it('"Credit memo: SC-1" opens the credit memo', async () => {
    const onOpenRecord = await show(invoice('SC-1'));

    const link = linkOrButton('SC-1');
    expect(link, 'SC-1 must be a link to the credit memo').not.toBeNull();
    link!.click();
    expect(onOpenRecord).toHaveBeenCalledWith('sales-credit-memo', 'SC-1');
  });

  it('an empty reference is no link', async () => {
    await show(invoice(null));

    expect(linkOrButton('SC-1')).toBeNull();
  });
});
