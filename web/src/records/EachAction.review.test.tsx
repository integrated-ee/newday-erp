import { screen, waitFor, within } from '@testing-library/react';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { CommandMeta, RecordAction, RecordActionEach, RecordData } from '../contracts/types';
import { commandIdField, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { EachAction } from './EachAction';

// Review of #512 on Activate all (operations-web.md "Each", OW55, OW58):
// - m2: the dialog stops reading pages as soon as the rows exceed limits.planMaxSteps, and the message then says
//   "more than N" (it does not know the full count); the number of page requests is asserted.
// - m3: an execute answer `succeeded: true, committed: false` (the plan waits for approval) shows a waiting-for-approval
//   text, not "Done", and does not report the plan as committed.

const each: RecordActionEach = {
  query: 'standard-cost.version-items',
  filters: { versionCode: '$self', costingMethod: 'standard', active: 'false' },
  rowPrefill: { itemNo: '$row.itemNo', versionCode: '$self' },
  asked: ['postingDate'],
};

const action: RecordAction & { each: RecordActionEach } = {
  command: 'standard-cost.activate',
  label: { en: 'Activate all', et: 'Aktiveeri kõik' },
  prefill: {},
  each,
};

const activate: CommandMeta = {
  name: 'standard-cost.activate',
  module: 'inventory',
  label: { en: 'Activate standard cost', et: 'Aktiveeri standardkulu' },
  simulate: true,
  fields: [
    commandIdField,
    { name: 'itemNo', type: 'text', required: true, label: { en: 'Item', et: 'Kaup' } },
    { name: 'versionCode', type: 'text', required: true, label: { en: 'Cost version', et: 'Kuluversioon' } },
    { name: 'postingDate', type: 'date', required: true, label: { en: 'Posting date', et: 'Kande kuupäev' } },
  ],
};

const record: RecordData = { id: 'STD-2027', entity: 'cost-version', stream: 'inventory.cost-version/STD-2027', version: 1, values: { code: 'STD-2027', effectiveDate: '2027-01-01' } };

const row = (n: number) => ({ id: `I${n}`, itemNo: `I${String(n).padStart(4, '0')}`, description: `Item ${n}`, costingMethod: 'standard', source: 'set', total: '1.000000', active: false });

function plans(execute: PlanOutcome): PlanClient & { simulatePlan: ReturnType<typeof vi.fn>; executePlan: ReturnType<typeof vi.fn> } {
  const ok = (plan: PlanBody): PlanOutcome => ({
    succeeded: true,
    committed: false,
    steps: plan.steps.map((s) => ({ command: s.command, commandId: String(s.input.commandId), succeeded: true, journalLines: [], errors: [], warnings: [] })),
    errors: [],
    warnings: [],
  });
  return {
    simulatePlan: vi.fn(async (plan: PlanBody) => ok(plan)),
    executePlan: vi.fn(async () => execute),
  };
}

function render(client: ReturnType<typeof fakeClient>, planClient: PlanClient, planMaxSteps: number, onCommitted = vi.fn()) {
  const utils = renderIn(
    <EachAction
      action={action}
      command={activate}
      label="Activate all"
      record={record}
      client={client}
      plans={planClient}
      companyId="c1"
      planMaxSteps={planMaxSteps}
      today="2026-11-20"
      commandLabel={(name) => name}
      onCommitted={onCommitted}
    />,
  );
  return { ...utils, onCommitted };
}

async function start(user: ReturnType<typeof renderIn>['user']) {
  await user.click(screen.getByRole('button', { name: 'Activate all' }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Simulate' }));
  return dialog;
}

describe('m2 Activate all stops reading once the rows exceed the plan limit', () => {
  it('pages of 100 and a limit of 250: three page requests, nothing simulated, "more than 250"', async () => {
    const client = fakeClient();
    let page = 0;
    client.queryPage.mockImplementation(async () => {
      const first = page * 100;
      page += 1;
      // Twenty pages (2,000 rows): a reader that does not stop early asks for all of them.
      return { rows: Array.from({ length: 100 }, (_, i) => row(first + i)), nextAfter: page < 20 ? `after-${page}` : null };
    });
    const planClient = plans({ succeeded: true, committed: true, steps: [], errors: [], warnings: [] });
    const { user } = render(client, planClient, 250);

    const dialog = await start(user);

    await waitFor(() => expect(within(dialog).getByText(/more than 250/)).toBeInTheDocument());
    expect(client.queryPage).toHaveBeenCalledTimes(3);
    expect(client.queryPage.mock.calls.every((call) => call[0] === 'standard-cost.version-items')).toBe(true);
    expect(planClient.simulatePlan).not.toHaveBeenCalled();
    expect(planClient.executePlan).not.toHaveBeenCalled();
  });

  it('exactly 250 rows over three pages make one plan of 250 steps', async () => {
    const client = fakeClient();
    const pages = [100, 100, 50];
    let page = 0;
    client.queryPage.mockImplementation(async () => {
      const size = pages[page]!;
      const first = page * 100;
      page += 1;
      return { rows: Array.from({ length: size }, (_, i) => row(first + i)), nextAfter: page < pages.length ? `after-${page}` : null };
    });
    const planClient = plans({ succeeded: true, committed: true, steps: [], errors: [], warnings: [] });
    const { user } = render(client, planClient, 250);

    await start(user);

    await waitFor(() => expect(planClient.simulatePlan).toHaveBeenCalledTimes(1));
    expect(client.queryPage).toHaveBeenCalledTimes(3);
    expect((planClient.simulatePlan.mock.calls[0]![0] as PlanBody).steps).toHaveLength(250);
  });
});

describe('m3 an executed plan that waits for approval', () => {
  it('succeeded but not committed: a waiting-for-approval text, never Done, and not reported as committed', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async () => ({ rows: [row(1), row(2)], nextAfter: null }));
    const planClient = plans({ succeeded: true, committed: false, steps: [], errors: [], warnings: [] });
    const { user, onCommitted } = render(client, planClient, 250);

    const dialog = await start(user);
    await user.click(await within(dialog).findByRole('button', { name: 'Execute' }));

    await waitFor(() => expect(planClient.executePlan).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(within(dialog).getByText(/approv/i)).toBeInTheDocument());
    expect(within(dialog).queryByText(/Done/)).not.toBeInTheDocument();
    expect(onCommitted).not.toHaveBeenCalled();
  });

  it('committed: Done with the count (the contrast)', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async () => ({ rows: [row(1), row(2)], nextAfter: null }));
    const planClient = plans({ succeeded: true, committed: true, steps: [], errors: [], warnings: [] });
    const { user, onCommitted } = render(client, planClient, 250);

    const dialog = await start(user);
    await user.click(await within(dialog).findByRole('button', { name: 'Execute' }));

    await waitFor(() => expect(within(dialog).getByText(/Done/)).toBeInTheDocument());
    expect(within(dialog).queryByText(/approv/i)).not.toBeInTheDocument();
    expect(onCommitted).toHaveBeenCalled();
  });
});
