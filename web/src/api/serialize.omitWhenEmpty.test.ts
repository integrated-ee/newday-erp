import { describe, expect, it } from 'vitest';
import { adaptCommand } from './adapt';
import { serializeCommand } from './serialize';

// An optional member the server does not take as null (a default, e.g. production.create-order's cost sharing) is left
// out when empty, so the server fills its default; an optional nullable one is still sent as null (production-web PW12,
// found by PW136 on the real stack: `"sharing":null` was refused "sharing is required").
const command = adaptCommand({
  name: 'production.create-order',
  module: 'manufacturing',
  tool: 'production_create_order',
  labels: { en: 'Create production order', et: 'Loo tootmistellimus' },
  hints: {},
  schema: { type: 'object', properties: {} },
  fields: [
    { path: 'itemNo', kind: 'text', required: true, nullable: false, labels: { en: 'Item' }, hints: {} },
    { path: 'dueDate', kind: 'date', required: false, nullable: true, labels: { en: 'Due date' }, hints: {} },
    { path: 'sharing', kind: 'enum', required: false, nullable: false, labels: { en: 'Cost sharing' }, hints: {}, options: ['planned', 'equivalent-units'] },
  ],
});

describe('optional members that may not be null', () => {
  it('leaves an empty one out and keeps null for a nullable one', () => {
    expect(JSON.parse(serializeCommand(command, { itemNo: 'TABLE', dueDate: '', sharing: '' }))).toEqual({ itemNo: 'TABLE', dueDate: null });
  });

  it('sends a chosen value', () => {
    expect(JSON.parse(serializeCommand(command, { itemNo: 'TABLE', dueDate: '', sharing: 'equivalent-units' }))).toMatchObject({ sharing: 'equivalent-units' });
  });
});
