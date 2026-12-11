import { screen, waitFor, within } from '@testing-library/react';
import { adaptCommand } from '../api/adapt';
import { ApiError } from '../api/http';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, ContractCatalog, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// docs/specs/production-web.md (#517) mechanisms 5 and 6 in the form: the query preview panel (PW115) and line-number
// pickers resolved by exact id (PW116), with validateView's codes for both.
//
// Declared view shape (test-first; production-web.md "Thin form views"): ViewDefinition.queryPreview?: { query: string;
// filters: Record<string, string>; title: LocalizedText }. A fieldHints entry with `lookup` may sit on an integer field or
// line cell; `lookupFilter` may name a top-level `$field` from a line cell.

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

const commandOf = (name: string, fields: Raw[]): CommandMeta =>
  adaptCommand({ name, module: 'test', tool: name.replace(/[.-]/g, '_'), labels: { en: name, et: name }, hints: {}, schema: { type: 'object', properties: {} }, fields });

const changeMethod = commandOf('item.change-costing-method', [
  field('itemNo', 'text', { required: true, nullable: false, labels: { en: 'Item', et: 'Kaup' }, reference: 'item' }),
  field('postingDate', 'date', { required: true, nullable: false, labels: { en: 'Posting date', et: 'Kande kuupäev' } }),
  field('to', 'enum', { required: true, nullable: false, options: ['average', 'fifo'] }),
]);

const consumption = commandOf('production.post-consumption', [
  field('orderNo', 'text', { required: true, nullable: false, labels: { en: 'Production order', et: 'Tootmistellimus' } }),
  field('postingDate', 'date', { required: true, nullable: false }),
  field('lines', 'array', { required: true, nullable: false, labels: { en: 'Lines', et: 'Read' } }),
  field('lines[].componentLineNo', 'integer', { labels: { en: 'Component line', et: 'Komponendi rida' } }),
  field('lines[].quantity', 'number', { required: true, nullable: false, labels: { en: 'Quantity', et: 'Kogus' } }),
]);

const effectQuery = {
  name: 'item.costing-method-change-effect',
  label: { en: 'Effect', et: 'Mõju' },
  entity: 'item',
  filters: ['itemNo', 'date'],
  columns: [
    { name: 'locationCode', type: 'text', required: true, label: { en: 'Location', et: 'Ladu' } },
    { name: 'carrying', type: 'money', required: true, label: { en: 'Carrying amount', et: 'Bilansiline väärtus' } },
    { name: 'fifoValue', type: 'money', required: true, label: { en: 'FIFO value', et: 'FIFO väärtus' } },
  ],
};

const catalog = {
  version: 'test',
  commands: [changeMethod, consumption],
  queries: [effectQuery],
  lookups: [
    { entity: 'item', filters: [] },
    { entity: 'production-component-line', filters: ['orderNo'] },
  ],
} as unknown as ContractCatalog;

const changeView = {
  id: 'item.change-costing-method',
  version: 1,
  kind: 'form',
  title: { en: 'Change costing method', et: 'Muuda kulumeetodit' },
  command: 'item.change-costing-method',
  defaults: { postingDate: '$today' },
  preview: 'journal-lines',
  queryPreview: {
    query: 'item.costing-method-change-effect',
    filters: { itemNo: '$itemNo', date: '$postingDate' },
    title: { en: 'Effect of the change', et: 'Muutuse mõju' },
  },
} as unknown as ViewDefinition;

const consumptionView = {
  id: 'production.post-consumption',
  version: 1,
  kind: 'form',
  title: { en: 'Post consumption', et: 'Konteeri materjalikulu' },
  command: 'production.post-consumption',
  preview: 'journal-lines',
  fieldHints: { 'lines[].componentLineNo': { lookup: 'production-component-line', lookupFilter: { orderNo: '$orderNo' } } },
} as unknown as ViewDefinition;

// ==== PW115: validateView ===============================================================================================

describe('PW115 validateView: queryPreview', () => {
  const at = (issues: ViewIssue[]) => issues.map((i) => [i.code, i.path]);

  it('a valid query preview has no issue', () => {
    expect(validateView(changeView, catalog)).toEqual([]);
  });

  it('an unknown query, an undeclared filter and a $field the command lacks are refused at their paths', () => {
    const broken = JSON.parse(JSON.stringify(changeView)) as Raw & { queryPreview: Raw };
    broken.queryPreview = { query: 'item.no-such-query', filters: { itemNo: '$itemNo' }, title: { en: 'x', et: 'x' } };
    expect(at(validateView(broken, catalog))).toContainEqual(['view.unknown-query', 'queryPreview.query']);

    const filter = JSON.parse(JSON.stringify(changeView)) as Raw & { queryPreview: { filters: Record<string, string> } };
    filter.queryPreview.filters = { itemNo: '$itemNo', location: 'PLANT' };
    expect(at(validateView(filter, catalog))).toContainEqual(['view.unknown-filter', 'queryPreview.filters.location']);

    const missing = JSON.parse(JSON.stringify(changeView)) as Raw & { queryPreview: { filters: Record<string, string> } };
    missing.queryPreview.filters = { itemNo: '$itemNo', date: '$effectiveDate' };
    expect(at(validateView(missing, catalog))).toContainEqual(['view.unknown-field', 'queryPreview.filters.date']);
  });

  it('PW116: a lookup hint on an integer line cell is valid', () => {
    expect(validateView(consumptionView, catalog)).toEqual([]);
  });
});

// ==== PW115: the panel ==================================================================================================

function renderChange(props: Partial<Omit<FormRendererProps, 'client'>> = {}, locale: Locale = 'en') {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity) => (entity === 'item' ? [{ id: 'GLUE', label: 'GLUE', detail: 'Glue' }] : []));
  client.query.mockImplementation(async (name, _company, filter) => {
    if (name !== 'item.costing-method-change-effect') return [];
    if (filter?.['date'] === '2026-12-15') throw new ApiError('Refused', 400, 'query.invalid-filter');
    return [{ id: 'GLUE:PLANT', itemNo: 'GLUE', locationCode: 'PLANT', quantity: '100', carrying: '150.00', fifoValue: '200.00', difference: '50.00' }];
  });
  const utils = renderIn(
    <FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={changeMethod} view={changeView} {...props} client={client} />,
    locale,
  );
  return { client, ...utils };
}

const previewCalls = (client: ReturnType<typeof fakeClient>) =>
  [...client.query.mock.calls, ...client.queryPage.mock.calls].filter(([name]) => name === 'item.costing-method-change-effect');

describe('PW115 the query preview panel', () => {
  it('with Item empty it says which field to fill in and reads nothing', async () => {
    const { client } = renderChange({ initialValues: { postingDate: '2027-01-01', to: 'fifo' } });

    expect(await screen.findByText('Fill in Item to see this.')).toBeInTheDocument();
    expect(previewCalls(client)).toHaveLength(0);
  });

  it('in Estonian the hint names the field in Estonian', async () => {
    renderChange({ initialValues: { postingDate: '2027-01-01', to: 'fifo' } }, 'et');

    expect(await screen.findByText('Selle nägemiseks täida Kaup.')).toBeInTheDocument();
  });

  it('with every $field filled it reads the query with the picked id and the date and shows the rows under its title', async () => {
    const { client } = renderChange({ initialValues: { itemNo: { id: 'GLUE', label: 'GLUE' }, postingDate: '2027-01-01', to: 'fifo' } });

    const panel = (await screen.findByText('Effect of the change')).closest('section, div, fieldset')! as HTMLElement;
    expect(await within(panel).findByText('PLANT')).toBeInTheDocument();
    expect(within(panel).getByText(/200[.,]00/)).toBeInTheDocument();
    await waitFor(() => expect(previewCalls(client).length).toBeGreaterThan(0));
    expect(previewCalls(client).at(-1)![2]).toEqual({ itemNo: 'GLUE', date: '2027-01-01' });
  });

  it('a refused read shows its text in the panel and never blocks the simulation', async () => {
    const { client, user } = renderChange({ initialValues: { itemNo: { id: 'GLUE', label: 'GLUE' }, postingDate: '2026-12-15', to: 'fifo' } });

    expect(await screen.findByText(/Refused|query\.invalid-filter|not valid/i)).toBeInTheDocument();
    // Simulation is live: leaving a field simulates (there is no Simulate button; erratum PW-E21).
    await user.click(screen.getAllByLabelText(/^Posting date/)[0]!);
    await user.tab();
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
  });

  it('the submitted body never holds the panel rows', async () => {
    const { client, user } = renderChange({ initialValues: { itemNo: { id: 'GLUE', label: 'GLUE' }, postingDate: '2027-01-01', to: 'fifo' } });
    await screen.findByText('PLANT');

    // Simulation is live: leaving a field simulates (there is no Simulate button; erratum PW-E21).
    await user.click(screen.getAllByLabelText(/^Posting date/)[0]!);
    await user.tab();
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    const payload = JSON.stringify(client.simulate.mock.calls.at(-1)![1]);
    expect(payload).not.toContain('fifoValue');
    expect(payload).not.toContain('PLANT');
  });
});

// ==== PW116: line-number pickers ========================================================================================

const lines: LookupOption[] = [
  { id: '1', label: '1 · BOARD', detail: 'open 40 at PLANT' },
  { id: '2', label: '2 · SCREW', detail: 'open 160 at PLANT' },
  { id: '10', label: '10 · RESIN', detail: 'open 5 at PLANT' },
  { id: '11', label: '11 · GLUE', detail: 'open 1 at PLANT' },
];

function renderConsumption(options: LookupOption[] = lines) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text, _company, filters) => {
    if (entity !== 'production-component-line' || filters?.['orderNo'] !== 'MO-1') return [];
    return options.filter((o) => text === '' || o.id.startsWith(text) || o.label.toLowerCase().includes(text.toLowerCase()));
  });
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={consumption}
      view={consumptionView}
      initialValues={{ orderNo: 'MO-1', postingDate: '2026-11-03', lines: [{ componentLineNo: '1', quantity: '40' }] }}
      client={client}
    />,
    'en',
  );
  return { client, ...utils };
}

describe('PW116 a line-number picker', () => {
  it('shows a prefilled 1 as the option whose id is exactly 1, asked by filters and never by q=1', async () => {
    const { client } = renderConsumption();

    expect(await screen.findByDisplayValue('1 · BOARD')).toBeInTheDocument();
    const asked = client.lookup.mock.calls.filter(([entity]) => entity === 'production-component-line');
    expect(asked.length).toBeGreaterThan(0);
    expect(asked.every(([, text, , filters]) => text === '' && filters?.['orderNo'] === 'MO-1')).toBe(true);
    expect(screen.queryByDisplayValue('10 · RESIN')).not.toBeInTheDocument();
  });

  it('a picked 10 and the prefilled 1 are sent as JSON numbers', async () => {
    const { client, user } = renderConsumption();
    await screen.findByDisplayValue('1 · BOARD');

    await user.click(screen.getByRole('button', { name: 'Add line' }));
    const pickers = screen.getAllByRole('combobox', { name: /^Component line/ });
    await user.type(pickers.at(-1)!, 'RESIN');
    await user.click(await screen.findByRole('option', { name: /10 · RESIN/ }));
    await user.type(screen.getAllByRole('textbox', { name: /^Quantity/ }).at(-1)!, '5');
    await user.tab(); // simulation is live (erratum PW-E21)

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    const body = JSON.parse(serializeCommand(consumption, client.simulate.mock.calls.at(-1)![1])) as { lines: { componentLineNo: unknown }[] };
    expect(body.lines.map((l) => l.componentLineNo)).toEqual([1, 10]);
  });

  it('a prefilled value no option has is shown as typed', async () => {
    renderConsumption(lines.filter((o) => o.id !== '1'));

    expect(await screen.findByDisplayValue('1')).toBeInTheDocument();
  });
});

// ==== Review of PR #525: the line picker's edges and the check-box group ================================================

/** A lookup double that answers as the server does: options whose id starts with q, at most `limit` (default 20, max 100). */
function serverLike(options: LookupOption[]) {
  return async (entity: string, text: string, _company: string, filters?: Record<string, string>, limit?: number) => {
    if (entity !== 'production-component-line' || filters?.['orderNo'] !== 'MO-1') return [];
    const matching = options.filter((o) => text === '' || o.id.startsWith(text) || o.label.toLowerCase().includes(text.toLowerCase()));
    return matching.slice(0, Math.min(limit ?? 20, 100));
  };
}

function renderLines(options: LookupOption[], initialLines: Record<string, unknown>[]) {
  const client = fakeClient();
  client.lookup.mockImplementation(serverLike(options) as typeof client.lookup);
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={consumption}
      view={consumptionView}
      initialValues={{ orderNo: 'MO-1', postingDate: '2026-11-03', lines: initialLines }}
      client={client}
    />,
    'en',
  );
  return { client, ...utils };
}

describe('PW116 review: line pickers', () => {
  it('a prefilled line number past the lookup\'s first page (default 20 options) still resolves to its option', async () => {
    const thirty = Array.from({ length: 30 }, (_, i) => ({ id: String(i + 1), label: `${i + 1} · ITEM-${i + 1}`, detail: 'open 1 at PLANT' }));
    renderLines(thirty, [{ componentLineNo: '25', quantity: '1' }]);

    expect(await screen.findByDisplayValue('25 · ITEM-25')).toBeInTheDocument();
  });

  it('options whose id is not a whole number are not offered and are reported as view.invalid-shape (PW-E7 ruling)', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    try {
      const mixed: LookupOption[] = [
        { id: '1', label: '1 · BOARD' },
        { id: 'L-2', label: 'L-2 · SCREW' },
        { id: '10', label: '10 · RESIN' },
      ];
      const { user } = renderLines(mixed, [{ componentLineNo: '1', quantity: '40' }]);
      await screen.findByDisplayValue('1 · BOARD');

      await user.click(screen.getByRole('button', { name: 'Add line' }));
      const picker = screen.getAllByRole('combobox', { name: /^Component line/ }).at(-1)!;
      await user.type(picker, '·'); // every label has it, so the double answers all three options
      expect(await screen.findByRole('option', { name: /10 · RESIN/ })).toBeInTheDocument();
      expect(screen.queryByRole('option', { name: /L-2/ })).not.toBeInTheDocument();
      await waitFor(() =>
        expect(warn.mock.calls.some((args) => args.map(String).join(' ').includes('view.invalid-shape') && args.map(String).join(' ').includes('L-2'))).toBe(true),
      );
    } finally {
      warn.mockRestore();
    }
  });

  it('a prefilled line number past 100 resolves via exact id search (#535)', async () => {
    const many = Array.from({ length: 120 }, (_, i) => ({ id: String(i + 1), label: `${i + 1} · ITEM-${i + 1}`, detail: '1 · PLANT' }));
    renderLines(many, [{ componentLineNo: '115', quantity: '1' }]);

    expect(await screen.findByDisplayValue('115 · ITEM-115')).toBeInTheDocument();
  });

  it('clears the line-picker options cache after simulate so newly added lines resolve (#535)', async () => {
    const current: LookupOption[] = [{ id: '1', label: '1 · BOARD', detail: '40 · PLANT' }];
    const client = fakeClient();
    client.lookup.mockImplementation((...args) => serverLike(current)(...args));
    const { user } = renderIn(
      <FormRenderer
        companyId="co-1"
        width={1280}
        currency="EUR"
        simulateDelay={0}
        command={consumption}
        view={consumptionView}
        initialValues={{
          orderNo: 'MO-1',
          postingDate: '2026-11-03',
          lines: [
            { componentLineNo: '1', quantity: '10' },
            { componentLineNo: '2', quantity: '5' },
          ],
        }}
        client={client}
      />,
      'en',
    );
    // Initial lookup resolves line 1 and leaves line 2 unresolved ('2') via one shared empty-query lookup.
    expect(await screen.findByDisplayValue('1 · BOARD')).toBeInTheDocument();
    expect(screen.getByDisplayValue('2')).toBeInTheDocument();
    const emptyLookups = () => client.lookup.mock.calls.filter((c) => c[0] === 'production-component-line' && c[1] === '').length;
    expect(emptyLookups()).toBe(1);

    // Line 2 is added on the server; editing quantity and blurring runs simulate, which clears the exactOptions cache
    // and re-resolves already-mounted ExactLookup rows.
    current.push({ id: '2', label: '2 · NEW-PART', detail: '5 · PLANT' });
    const qty = screen.getAllByRole('textbox', { name: /Quantity/ })[0]!;
    await user.clear(qty);
    await user.type(qty, '12');
    await user.tab();
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());

    expect(await screen.findByDisplayValue('2 · NEW-PART')).toBeInTheDocument();
    expect(emptyLookups()).toBe(1 + client.simulate.mock.calls.length);
  });
});

describe('PW110 review: the check-box group of an enum list', () => {
  it('is a group named by the field label, one check box per option', async () => {
    const calendar = commandOf('calendar.create', [
      field('code', 'text', { required: true, nullable: false, labels: { en: 'Code', et: 'Kood' } }),
      field('workingDays', 'array', {
        labels: { en: 'Working days', et: 'Tööpäevad' },
        items: { kind: 'enum', options: ['monday', 'tuesday'].map((d) => ({ value: d, label: { en: d === 'monday' ? 'Monday' : 'Tuesday', et: d === 'monday' ? 'Esmaspäev' : 'Teisipäev' } })) },
      }),
    ]);
    renderIn(<FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={calendar} client={fakeClient()} />, 'et');

    const group = await screen.findByRole('group', { name: 'Tööpäevad' });
    expect(within(group).getAllByRole('checkbox')).toHaveLength(2);
    expect(within(group).getByRole('checkbox', { name: 'Esmaspäev' })).toBeInTheDocument();
    expect(within(group).getByRole('checkbox', { name: 'Teisipäev' })).toBeInTheDocument();
  });
});
