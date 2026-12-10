import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import { initialValues, buildPayload } from './formValues';
import { listActionPrefill, offeredListActions } from './listActions';
import type { ViewDefinition, ViewListAction } from './viewDefinition';

// Web.md "List actions" (planning P3, MRP82, PE47): the generic prefill of a grid's list action, and the nested lists a
// prefilled line keeps and sends with their types.

const action: ViewListAction = {
  command: 'planning.save-proposals',
  label: { en: 'Save proposals', et: 'Salvesta ettepanekud' },
  prefill: {
    locationCode: '$filter.locationCode',
    asOf: '$first.asOf',
    scope: { itemNo: '$filterList.itemNo', horizonDays: '$first.horizonDays' },
    basis: '$first.basis',
    note: 'from the list',
    proposals: {
      $each: '$rows',
      map: {
        id: '$.id',
        quantity: '$.quantity',
        batches: '$.batches',
        cuts: { $each: '$.cuts', map: { batches: '$.batches', lot: '$.lot', receipt: { orderNo: '$.orderNo', lineNo: '$.lineNo' } } },
      },
    },
  },
};

const rows = [
  { id: 'P-1', quantity: '4', batches: null, cuts: [], asOf: '2026-12-07', horizonDays: '90', basis: 'abc' },
  { id: 'P-2', quantity: '2', batches: '2', horizonDays: '90', cuts: [{ batches: '2', lot: 'K-23', orderNo: null, lineNo: null }, { batches: '1', lot: null, orderNo: 'PO-1', lineNo: '1' }] },
];

describe('listActionPrefill', () => {
  it('reads the filters, the first row and every row; nothing and empty members are left out', () => {
    const prefill = listActionPrefill(action, { filters: { itemNo: 'DOOR,BLANK', locationCode: 'PLANT' }, rows });
    expect(prefill).toEqual({
      locationCode: 'PLANT',
      asOf: '2026-12-07',
      scope: { itemNo: ['DOOR', 'BLANK'], horizonDays: '90' },
      basis: 'abc',
      note: 'from the list',
      proposals: [
        { id: 'P-1', quantity: '4' },
        {
          id: 'P-2',
          quantity: '2',
          batches: '2',
          cuts: [
            { batches: '2', lot: 'K-23' },
            { batches: '1', receipt: { orderNo: 'PO-1', lineNo: '1' } },
          ],
        },
      ],
    });
  });

  it('with no rows and no filters leaves the members out', () => {
    expect(listActionPrefill(action, { filters: {}, rows: [] })).toEqual({ note: 'from the list' });
  });
});

describe('offeredListActions', () => {
  const view = { id: 'v', version: 1, kind: 'grid', title: { en: 'V', et: 'V' }, query: 'q', listActions: [action, { ...action, command: 'nope' }] } as ViewDefinition;
  const commands = [{ name: 'planning.save-proposals', module: 'planning', label: { en: 'x', et: 'x' }, fields: [], simulate: true }];

  it('offers only known commands the session permits', () => {
    expect(offeredListActions(view, commands).map((a) => a.command)).toEqual(['planning.save-proposals']);
    expect(offeredListActions(view, commands, () => false)).toEqual([]);
  });
});

describe('a prefilled save-proposals on the shipped contracts', () => {
  const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const command = catalog.commands.find((c) => c.name === 'planning.save-proposals')!;

  it('keeps the cuts as nested lines of a proposal, with their fields', () => {
    const proposals = command.fields.find((f) => f.name === 'proposals')!;
    const cuts = proposals.nested?.find((f) => f.name === 'cuts');
    expect(cuts?.type).toBe('lines');
    expect(cuts?.fields?.map((f) => [f.name, f.type])).toEqual(
      expect.arrayContaining([
        ['batches', 'decimal'],
        ['lot', 'text'],
        ['receipt.orderNo', 'text'],
        ['receipt.lineNo', 'integer'],
      ]),
    );
    // Not a cell of the proposals grid.
    expect(proposals.fields?.some((f) => f.name === 'cuts')).toBe(false);
  });

  it('sends the cuts with numbers as JSON numbers and a receipt as an object', () => {
    const prefill = listActionPrefill(action, { filters: { itemNo: 'BLANK', locationCode: 'PLANT' }, rows: [rows[1]!] });
    const values = initialValues(command, { ...prefill, proposals: (prefill.proposals as Record<string, unknown>[]).map((p) => ({ ...p, kind: 'production', itemNo: 'BLANK', dueDate: '2026-12-09' })) });
    const body = JSON.parse(serializeCommand(command, buildPayload(command, values, { commandId: '00000000-0000-4000-8000-000000000001' }))) as Record<string, unknown>;
    const [proposal] = body.proposals as Record<string, unknown>[];
    expect(proposal!.batches).toBe(2);
    expect(proposal!.cuts).toEqual([
      { batches: 2, lot: 'K-23' },
      { batches: 1, receipt: { orderNo: 'PO-1', lineNo: 1 } },
    ]);
    expect(body.scope).toEqual({ itemNo: ['BLANK'], horizonDays: 90 });
  });
});
