import { screen } from '@testing-library/react';
import { adaptCommand } from '../api/adapt';
import type { RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/production-web.md (#517) "The production order record", Actions (review of PR #525): Change and Change lines
// both run production.change-order under the same condition. Both are offered, each hands over its own action, and
// the record renders them without duplicate React keys (both had the key `production.change-order:true`).

const changeOrder = adaptCommand({
  name: 'production.change-order',
  module: 'manufacturing',
  tool: 'production_change_order',
  labels: { en: 'Change production order', et: 'Muuda tootmistellimust' },
  hints: {},
  schema: { type: 'object', properties: {} },
  fields: [{ path: 'orderNo', kind: 'text', required: true, nullable: false, labels: { en: 'Order', et: 'Tellimus' }, hints: {}, scale: null, options: null }],
});

const meta: RecordMeta = {
  entity: 'production-order',
  label: { en: 'Production order', et: 'Tootmistellimus' },
  stream: 'production-order',
  titleField: 'no',
  fields: [
    { name: 'no', type: 'text', required: true, label: { en: 'No.', et: 'Nr' } },
    { name: 'canChange', type: 'text', required: true, label: { en: 'Can change', et: 'Saab muuta' }, hints: { hidden: true } },
  ],
  actions: [
    { command: 'production.change-order', label: { en: 'Change', et: 'Muuda' }, prefill: { orderNo: '$self' }, when: { field: 'canChange', equals: 'true' } },
    { command: 'production.change-order', label: { en: 'Change lines', et: 'Muuda ridu' }, prefill: { orderNo: '$self', components: 'components' }, when: { field: 'canChange', equals: 'true' } },
  ],
};

const mo1: RecordData = { id: 'MO-1', entity: 'production-order', stream: 'production-order/MO-1', version: 2, values: { no: 'MO-1', canChange: 'true' } };

it('Change and Change lines render once each, without duplicate React keys, and hand over their own action', async () => {
  const errors = vi.spyOn(console, 'error').mockImplementation(() => {});
  try {
    const client = fakeClient();
    client.getRecord.mockResolvedValue(mo1);
    const onAction = vi.fn();
    const { user } = renderIn(
      <RecordView
        meta={meta}
        id="MO-1"
        client={client}
        companyId="co-1"
        records={[meta]}
        queries={[]}
        commands={[changeOrder]}
        commandLabel={(n) => n}
        onAction={onAction}
        onOpenRecord={vi.fn()}
      />,
    );

    expect(await screen.findAllByRole('button', { name: 'Change' })).toHaveLength(1);
    expect(screen.getAllByRole('button', { name: 'Change lines' })).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: 'Change lines' }));
    expect(onAction.mock.calls[0]![0]).toBe(meta.actions![1]);

    const duplicateKeys = errors.mock.calls.filter((args) => args.map(String).join(' ').includes('same key'));
    expect(duplicateKeys).toEqual([]);
  } finally {
    errors.mockRestore();
  }
});
