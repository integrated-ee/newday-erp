import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { CommandMeta, Locale, RecordData, RecordMeta } from '../contracts/types';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/operations-web.md "Each (one plan from a list)", OW55-OW58, on the record view: Activate all reads every page
// of the list with `$self` as the version, asks the posting date once, simulates one plan and shows each row's outcome;
// Execute posts the same body. Nothing to do, more rows than limits.planMaxSteps, or no limit in the metadata: nothing sent.

const activate: CommandMeta = {
  ...contractCatalog.commands[0]!,
  name: 'standard-cost.activate',
  label: { en: 'Activate standard cost', et: 'Aktiveeri standardkulu' },
  fields: [
    { name: 'itemNo', type: 'text', required: true, label: { en: 'Item', et: 'Kaup' } },
    { name: 'versionCode', type: 'text', required: true, label: { en: 'Version', et: 'Versioon' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
  ],
};

const meta: RecordMeta = {
  entity: 'cost-version',
  label: { en: 'Cost version', et: 'Kuluversioon' },
  stream: 'inventory.cost-version',
  titleField: 'code',
  fields: [{ name: 'code', type: 'text', required: true, label: { en: 'Code', et: 'Kood' } }],
  actions: [
    {
      command: 'standard-cost.activate',
      label: { en: 'Activate all', et: 'Aktiveeri kõik' },
      prefill: {},
      each: {
        query: 'standard-cost.version-items',
        filters: { versionCode: '$self', costingMethod: 'standard', active: 'false' },
        rowPrefill: { itemNo: '$row.itemNo', versionCode: '$self' },
        asked: ['postingDate'],
      },
    },
  ],
};

const record: RecordData = { id: 'STD-2027', entity: 'cost-version', stream: 'inventory.cost-version/STD-2027', version: 1, values: { code: 'STD-2027' } };

const ok = (plan: PlanBody, committed: boolean): PlanOutcome => ({
  succeeded: true,
  committed,
  errors: [],
  warnings: [],
  steps: plan.steps.map((s, i) => ({
    command: s.command,
    commandId: String(s.input.commandId),
    succeeded: true,
    errors: [],
    warnings: [],
    journalLines: i === 0 ? [{ account: '1500', debit: '20.00', credit: '0', currency: 'EUR' }, { account: '4060', debit: '0', credit: '20.00', currency: 'EUR' }] : [],
  })),
});

function given(pages: Record<string, unknown>[][], options: { maxSteps?: number; plans?: PlanClient; locale?: Locale } = {}) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  client.queryPage.mockImplementation(async (_name, _company, _filter, after) => {
    const index = after === undefined ? 0 : Number(after);
    return { rows: pages[index] ?? [], nextAfter: index + 1 < pages.length ? String(index + 1) : null };
  });
  const plans = options.plans ?? {
    simulatePlan: vi.fn<PlanClient['simulatePlan']>(async (plan) => ok(plan, false)),
    executePlan: vi.fn<PlanClient['executePlan']>(async (plan) => ok(plan, true)),
  };
  renderIn(
    <RecordView
      meta={meta}
      id="STD-2027"
      client={client}
      plans={plans}
      {...(options.maxSteps !== undefined ? { planMaxSteps: options.maxSteps } : {})}
      companyId="co-1"
      records={[meta]}
      queries={[]}
      commands={[activate]}
      currency="EUR"
      commandLabel={(n) => n}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2027-01-01"
    />,
    options.locale ?? 'en',
  );
  return { client, plans };
}

const row = (itemNo: string) => ({ id: itemNo, itemNo });

describe('Activate all on the record', () => {
  it('reads every page with $self, simulates one plan, shows each row, and Execute posts the same body', async () => {
    const user = userEvent.setup();
    const { client, plans } = given([[row('BOARD'), row('TABLE')], [row('TABLE-P')]], { maxSteps: 250 });

    await user.click(await screen.findByRole('button', { name: 'Activate all' }));
    expect(screen.getByLabelText(/Posting date/)).toHaveValue('2027-01-01');
    await user.click(screen.getByRole('button', { name: 'Simulate' }));

    expect(await screen.findByRole('cell', { name: 'TABLE-P' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '1500 +20.00 / 4060 −20.00' })).toBeInTheDocument();
    expect(client.queryPage).toHaveBeenCalledWith('standard-cost.version-items', 'co-1', { versionCode: 'STD-2027', costingMethod: 'standard', active: 'false' }, undefined);
    expect(client.queryPage).toHaveBeenCalledWith('standard-cost.version-items', 'co-1', { versionCode: 'STD-2027', costingMethod: 'standard', active: 'false' }, '1');
    const simulated = vi.mocked(plans.simulatePlan).mock.calls[0]![0];
    expect(simulated.steps.map((s) => s.input.itemNo)).toEqual(['BOARD', 'TABLE', 'TABLE-P']);
    expect(simulated.steps[0]!.input).toMatchObject({ versionCode: 'STD-2027', postingDate: '2027-01-01' });

    await user.click(screen.getByRole('button', { name: 'Execute' }));

    await waitFor(() => expect(plans.executePlan).toHaveBeenCalledWith(simulated, 'co-1'));
    expect(await screen.findByText('Done: 3 committed.')).toBeInTheDocument();
  });

  it('a refused simulation names the first refused row with the error and offers no Execute', async () => {
    const user = userEvent.setup();
    const refusing: PlanClient = {
      simulatePlan: vi.fn(async (plan: PlanBody) => ({
        succeeded: false,
        committed: false,
        steps: [{ command: plan.steps[0]!.command, commandId: String(plan.steps[0]!.input.commandId), succeeded: false, journalLines: [], errors: [{ code: 'standard-cost.before-effective', message: 'Before the effective date.', field: 'postingDate', rule: null, suggestion: null }], warnings: [] }],
        errors: [{ code: 'standard-cost.before-effective', message: 'Before the effective date.', field: 'postingDate', rule: null, suggestion: null }],
        warnings: [],
      })),
      executePlan: vi.fn(),
    };
    given([[row('BOARD'), row('TABLE')]], { maxSteps: 250, plans: refusing });

    await user.click(await screen.findByRole('button', { name: 'Activate all' }));
    await user.click(screen.getByRole('button', { name: 'Simulate' }));

    expect(await screen.findByText('BOARD: Before the effective date.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Execute' })).not.toBeInTheDocument();
    expect(refusing.executePlan).not.toHaveBeenCalled();
  });

  it('OW57 nothing to activate, in Estonian: nothing sent', async () => {
    const user = userEvent.setup();
    const { plans } = given([[]], { maxSteps: 250, locale: 'et' });

    await user.click(await screen.findByRole('button', { name: 'Aktiveeri kõik' }));
    await user.click(screen.getByRole('button', { name: 'Simuleeri' }));

    expect(await screen.findByText('Pole midagi aktiveerida.')).toBeInTheDocument();
    expect(plans.simulatePlan).not.toHaveBeenCalled();
  });

  it('OW58 more rows than the metadata limit: the cap message, nothing sent', async () => {
    const user = userEvent.setup();
    const { plans } = given([[row('A'), row('B'), row('C')]], { maxSteps: 2 });

    await user.click(await screen.findByRole('button', { name: 'Activate all' }));
    await user.click(screen.getByRole('button', { name: 'Simulate' }));

    expect(await screen.findByText(/at most 2 items; this version has 3 to activate/)).toBeInTheDocument();
    expect(plans.simulatePlan).not.toHaveBeenCalled();
  });

  it('without limits.planMaxSteps the action reads nothing and sends nothing', async () => {
    const user = userEvent.setup();
    const { client, plans } = given([[row('A')]]);

    await user.click(await screen.findByRole('button', { name: 'Activate all' }));

    expect(await screen.findByText(/does not say how many steps/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Simulate' })).not.toBeInTheDocument();
    expect(client.queryPage).not.toHaveBeenCalled();
    expect(plans.simulatePlan).not.toHaveBeenCalled();
  });
});
