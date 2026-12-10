import { adaptCommand } from './adapt';
import { serializeCommand } from './serialize';

// docs/specs/production-web.md (#517) mechanisms 1 to 3 in the serializer: text lists (PW111), object fields (PW112) and
// keepWhenEmpty lines (PW113). The commands are adapted from server-shaped metadata (adapt.productionWeb.test.ts
// declares the shapes), so the serializer is tested on what the adapter really hands it.

type Raw = Record<string, unknown>;

const field = (path: string, kind: string, extra: Raw = {}): Raw => ({
  path,
  kind,
  required: false,
  nullable: true,
  labels: { en: path, et: path },
  hints: {},
  scale: null,
  options: null,
  ...extra,
});

const commandOf = (name: string, fields: Raw[]) =>
  adaptCommand({ name, module: 'test', tool: name.replace(/[.-]/g, '_'), labels: { en: name, et: name }, hints: {}, schema: { type: 'object', properties: {} }, fields });

const id = '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11';
const send = (command: ReturnType<typeof commandOf>, payload: Record<string, unknown>) => JSON.parse(serializeCommand(command, { commandId: id, ...payload })) as Record<string, unknown>;

const reserve = commandOf('production.reserve', [
  field('orderNo', 'text', { required: true, nullable: false }),
  field('componentLineNo', 'integer', { required: true, nullable: false }),
  field('quantity', 'number', { required: true, nullable: false }),
  field('serials', 'array', { items: { kind: 'text', options: null } }),
]);

describe('PW111 a text list', () => {
  it.each([['C-1, C-2'], ['C-1 C-2'], ['C-1\nC-2'], ['  C-1 ,\n C-2  ']])('"%s" is sent as ["C-1","C-2"]', (typed) => {
    expect(send(reserve, { orderNo: 'MO-80', componentLineNo: '1', quantity: '2', serials: typed }).serials).toEqual(['C-1', 'C-2']);
  });

  it.each([[' '], [', ,'], ['']])('"%s" leaves the member out', (typed) => {
    expect(send(reserve, { orderNo: 'MO-80', componentLineNo: '1', quantity: '2', serials: typed })).not.toHaveProperty('serials');
  });

  it('keeps duplicates and the typed order (the server refuses duplicates)', () => {
    expect(send(reserve, { orderNo: 'MO-80', componentLineNo: '1', quantity: '3', serials: 'C-2, C-1, C-2' }).serials).toEqual(['C-2', 'C-1', 'C-2']);
  });

  it('a date list is sent as yyyy-MM-dd in picked order; an enum list in option order', () => {
    const calendar = commandOf('calendar.create', [
      field('code', 'text', { required: true, nullable: false }),
      field('nonWorkingDays', 'array', { items: { kind: 'date', options: null } }),
      field('workingDays', 'array', {
        items: { kind: 'enum', options: ['monday', 'tuesday', 'wednesday'].map((d) => ({ value: d, label: { en: d, et: d } })) },
      }),
    ]);
    const body = send(calendar, { code: 'EE', nonWorkingDays: ['2026-12-24', '2026-12-01'], workingDays: ['wednesday', 'monday'] });
    expect(body.nonWorkingDays).toEqual(['2026-12-24', '2026-12-01']);
    expect(body.workingDays).toEqual(['monday', 'wednesday']);
    expect(send(calendar, { code: 'EE', nonWorkingDays: [], workingDays: [] })).not.toHaveProperty('workingDays');
  });
});

describe('PW112 object fields', () => {
  const consumption = commandOf('production.post-consumption', [
    field('orderNo', 'text', { required: true, nullable: false }),
    field('postingDate', 'date', { required: true, nullable: false }),
    field('lines', 'array', { required: true, nullable: false }),
    field('lines[].componentLineNo', 'integer'),
    field('lines[].quantity', 'number', { required: true, nullable: false }),
    field('lines[].serials', 'array', { items: { kind: 'text', options: null } }),
    field('lines[].forUnit', 'object'),
    field('lines[].forUnit.itemNo', 'text', { reference: 'item' }),
    field('lines[].forUnit.lot', 'text'),
    field('lines[].forUnit.serial', 'text'),
  ]);

  it('every For unit cell empty leaves forUnit out', () => {
    const body = send(consumption, { orderNo: 'MO-10', postingDate: '2026-11-12', lines: [{ componentLineNo: '2', quantity: '1', 'forUnit.itemNo': null, 'forUnit.lot': '', 'forUnit.serial': '' }] });
    expect((body.lines as Raw[])[0]).not.toHaveProperty('forUnit');
  });

  it('PW73: item and serial filled are sent as one object with the filled members, the serials as a list', () => {
    const body = send(consumption, {
      orderNo: 'MO-10',
      postingDate: '2026-11-12',
      lines: [{ componentLineNo: '2', quantity: '1', serials: 'C-1', 'forUnit.itemNo': { id: 'MACHINE', label: 'Machine' }, 'forUnit.serial': 'SN-1' }],
    });
    expect(body.lines).toEqual([{ componentLineNo: 2, quantity: 1, serials: ['C-1'], forUnit: { itemNo: 'MACHINE', serial: 'SN-1' } }]);
  });

  const correct = commandOf('lot.correct-attributes', [
    field('itemNo', 'text', { required: true, nullable: false }),
    field('lot', 'text', { required: true, nullable: false }),
    field('attributes', 'object', { required: true, nullable: false }),
    field('attributes.width', 'number'),
    field('attributes.thickness', 'number'),
    field('attributes.length', 'number'),
    field('attributes.weight', 'number'),
  ]);

  it('a prefilled object fills its fields by member name and is sent with the filled members only', () => {
    const body = send(correct, { itemNo: 'COIL-1250', lot: 'K-3', 'attributes.width': '1250', 'attributes.weight': '471', 'attributes.thickness': '', 'attributes.length': '' });
    expect(body.attributes).toEqual({ width: 1250, weight: 471 });
  });

  it('a required object with every member empty is sent as {} (the server answers with its own error)', () => {
    expect(send(correct, { itemNo: 'COIL-1250', lot: 'K-3' }).attributes).toEqual({});
  });

  it('decimals inside an object stay exact', () => {
    const text = serializeCommand(correct, { commandId: id, itemNo: 'COIL-1000', lot: 'K-4', 'attributes.weight': '31.40' });
    expect(text).toMatch(/"weight"\s*:\s*31\.40(?=\s*[,}])/);
  });
});

describe('PW113 keepWhenEmpty', () => {
  const change = commandOf('production.change-order', [
    field('orderNo', 'text', { required: true, nullable: false }),
    field('dueDate', 'date'),
    field('components', 'array', { keepWhenEmpty: true }),
    field('components[].itemNo', 'text'),
    field('components[].expectedQuantity', 'number'),
    field('operations', 'array', { keepWhenEmpty: true }),
    field('operations[].operationNo', 'integer'),
  ]);

  it('empty Components and Operations grids are left out, blank lines dropped first', () => {
    const body = send(change, { orderNo: 'MO-1', dueDate: '2026-11-20', components: [{ itemNo: '', expectedQuantity: '' }], operations: [] });
    expect(body).toEqual({ commandId: id, orderNo: 'MO-1', dueDate: '2026-11-20' });
  });

  it('a filled grid is sent as its lines', () => {
    const body = send(change, { orderNo: 'MO-1', components: [{ itemNo: 'BOARD', expectedQuantity: '48' }], operations: [] });
    expect(body.components).toEqual([{ itemNo: 'BOARD', expectedQuantity: 48 }]);
    expect(body).not.toHaveProperty('operations');
  });

  it('an optional list without keepWhenEmpty is still sent as [] (project.update still clears it)', () => {
    const update = commandOf('project.update', [
      field('code', 'text', { required: true, nullable: false }),
      field('budgetLines', 'array'),
      field('budgetLines[].amount', 'number'),
    ]);
    expect(send(update, { code: 'P-1', budgetLines: [] }).budgetLines).toEqual([]);
  });

  it('a required lines member with every line removed is sent as []', () => {
    const consumption = commandOf('production.post-consumption', [
      field('orderNo', 'text', { required: true, nullable: false }),
      field('lines', 'array', { required: true, nullable: false }),
      field('lines[].quantity', 'number', { required: true, nullable: false }),
    ]);
    expect(send(consumption, { orderNo: 'MO-1', lines: [] }).lines).toEqual([]);
  });
});
