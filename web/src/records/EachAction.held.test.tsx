import { screen, waitFor, within } from '@testing-library/react';
import type { PlanClient } from '../api/plans';
import type { CommandMeta, RecordAction, RecordActionEach, RecordData } from '../contracts/types';
import { planServer } from '../test/approvalServer';
import { commandIdField, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { givenScrolling, givenSizes, stopScrolling } from '../test/scrolling';
import { EachAction } from './EachAction';

// #812, review of #871 (minor 4): an "each" action (Activate all) whose plan is held for approval. The dialog says it
// waits and links to the queue with the approval; running the action again over the same rows and answers makes the
// same plan (the same plan id and step ids), so the server answers the same approval; other rows make a new plan; a
// rejected plan's ids are not sent again. The plan server is a stand-in with the kernel's answers
// (test/approvalServer.ts).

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

function setup(rows: () => ReturnType<typeof row>[]) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async () => ({ rows: rows(), nextAfter: null }));
  const server = planServer();
  const onCommitted = vi.fn();
  const utils = renderIn(
    <EachAction
      action={action}
      command={activate}
      label="Activate all"
      record={record}
      client={client}
      plans={server.plans as PlanClient}
      companyId="c1"
      planMaxSteps={250}
      today="2026-11-20"
      commandLabel={(name) => name}
      onCommitted={onCommitted}
    />,
  );
  return { server, onCommitted, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

/** Opens the action, simulates, executes, and waits for the `executes`-th execution's answer. */
async function run(user: User, server: ReturnType<typeof planServer>, executes: number) {
  await user.click(screen.getByRole('button', { name: 'Activate all' }));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Simulate' }));
  await user.click(await within(dialog).findByRole('button', { name: 'Execute' }));
  await waitFor(() => expect(server.plans.executePlan).toHaveBeenCalledTimes(executes));
  return dialog;
}

async function close(user: User, dialog: HTMLElement) {
  await user.click(await within(dialog).findByRole('button', { name: 'Close' }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
}

const ids = (server: ReturnType<typeof planServer>) => server.plans.executePlan.mock.calls.map(([plan]) => [plan.planId, ...plan.steps.map((s) => String(s.input.commandId))]);

describe('#812 an each action held for approval', () => {
  it('the waiting text links to the queue with the approval', async () => {
    const { server, user, onCommitted } = setup(() => [row(1), row(2)]);
    const dialog = await run(user, server, 1);

    const notice = (await within(dialog).findByText(/approv/i)).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-1');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');
    expect(onCommitted).not.toHaveBeenCalled();
  });

  it('run again over the same rows: the same plan id and step ids, the same approval', async () => {
    const { server, user } = setup(() => [row(1), row(2)]);
    await close(user, await run(user, server, 1));

    await run(user, server, 2);

    const [a, b] = ids(server);
    expect(b).toEqual(a);
    expect(server.approvals.size).toBe(1);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-1']);
  });

  it('other rows: a new plan with new ids', async () => {
    let rows = [row(1), row(2)];
    const { server, user } = setup(() => rows);
    await close(user, await run(user, server, 1));
    rows = [row(1), row(2), row(3)];

    await run(user, server, 2);

    const [a, b] = ids(server);
    for (const id of b!) expect(a).not.toContain(id);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-2']);
  });

  it('rejected: the simulation refuses it, and the next run is a new plan', async () => {
    const { server, user } = setup(() => [row(1), row(2)]);
    await close(user, await run(user, server, 1));
    server.rejectAll();

    await user.click(screen.getByRole('button', { name: 'Activate all' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Simulate' }));
    expect(await within(dialog).findByText(/Refused: approval\.rejected/)).toBeInTheDocument();
    await close(user, dialog);
    await run(user, server, 2);

    const [a, b] = ids(server);
    for (const id of b!) expect(a).not.toContain(id);
    expect((await server.answers()).map((o) => o?.approvalId)).toEqual(['approval-1', 'approval-2']);
  });

  it('approved, then run again over the same rows: answered as done, never a second plan', async () => {
    const { server, user, onCommitted } = setup(() => [row(1), row(2)]);
    await close(user, await run(user, server, 1));
    server.approveAll();

    const dialog = await run(user, server, 2);

    expect(await within(dialog).findByText(/Done/)).toBeInTheDocument();
    const [a, b] = ids(server);
    expect(b).toEqual(a);
    expect(onCommitted).toHaveBeenCalled();
  });
});

it('#955 the plan, wider than a phone, is a Tab stop with a name: nothing in it takes the focus', async () => {
  givenScrolling();
  givenSizes({ content: 900, box: 300 });
  try {
    const { user } = setup(() => [row(1), row(2)]);
    await user.click(screen.getByRole('button', { name: 'Activate all' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Simulate' }));

    const plan = await within(dialog).findByRole('region', { name: 'Steps of the plan' });

    expect(plan).toHaveAttribute('tabindex', '0');
    expect(within(plan).getByRole('table')).toBeInTheDocument();
  } finally {
    stopScrolling();
    vi.restoreAllMocks();
  }
});
