import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { Locale, RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { approvalServer } from '../test/approvalServer';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { PlanningBoardPage } from './PlanningBoardPage';

// #812, review of #871 (major 5, minor 4): a reschedule held for approval on the planning board. The notice belongs to
// the order it was sent for: selecting another order does not show it. Rescheduling the same order to the same dates
// again while it waits is the same command, with the same id; other dates a new one. From the reviewer's probe
// (Probe.board.test.tsx) with its assertions turned to the wanted behaviour.
const session: { value: Session | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const RELEASED_ROWS = [
  { id: 'MO-1', orderNo: 'MO-1', itemNo: 'TABLE', description: 'Table', locationCode: 'PLANT', status: 'released', startDate: '2026-11-02', dueDate: '2026-11-05', quantity: 10, outputQuantity: 4 },
  { id: 'MO-10', orderNo: 'MO-10', itemNo: 'MACHINE', description: 'Machine', locationCode: 'PLANT', status: 'released', startDate: '2026-11-04', dueDate: '2026-11-08', quantity: 5, outputQuantity: 0 },
];

const DRAFT_ROWS = [
  { id: 'MO-20', orderNo: 'MO-20', itemNo: 'PANEL', description: 'Panel', locationCode: 'PLANT', status: 'draft', startDate: '2026-11-03', dueDate: '2026-11-04', quantity: 20, outputQuantity: 0 },
];

const RECORDS: Record<string, RecordData> = {
  'MO-1': {
    id: 'MO-1',
    entity: 'production-order',
    stream: 'manufacturing.production-order/demo:MO-1',
    version: 3,
    values: {
      no: 'MO-1',
      status: 'released',
      itemNo: 'TABLE',
      description: 'Table',
      locationCode: 'PLANT',
      quantity: 10,
      outputQuantity: 4,
      startDate: '2026-11-02',
      dueDate: '2026-11-05',
      components: [],
      operations: [
        { operationNo: 10, workCenterCode: 'CNC', expectedHours: 3, actualHours: 1, crewSize: 1, subcontractPrice: null },
        { operationNo: 20, workCenterCode: 'ASSY', expectedHours: 5, actualHours: 0, crewSize: 1, subcontractPrice: null },
      ],
      outputs: [],
      warnings: [],
      canChange: 'true',
    },
  },
  'MO-10': {
    id: 'MO-10',
    entity: 'production-order',
    stream: 'manufacturing.production-order/demo:MO-10',
    version: 1,
    values: {
      no: 'MO-10',
      status: 'released',
      itemNo: 'MACHINE',
      description: 'Machine',
      locationCode: 'PLANT',
      quantity: 5,
      outputQuantity: 0,
      startDate: '2026-11-04',
      dueDate: '2026-11-08',
      components: [],
      operations: [{ operationNo: 10, workCenterCode: 'FIT', expectedHours: 14, actualHours: 0, crewSize: 1, subcontractPrice: null }],
      outputs: [],
      warnings: [{ code: 'reservation.short', message: 'Line 1 is short of 2 STEEL.' }],
      canChange: 'true',
    },
  },
  'MO-20': {
    id: 'MO-20',
    entity: 'production-order',
    stream: 'manufacturing.production-order/demo:MO-20',
    version: 1,
    values: {
      no: 'MO-20',
      status: 'draft',
      itemNo: 'PANEL',
      description: 'Panel',
      locationCode: 'PLANT',
      quantity: 20,
      outputQuantity: 0,
      startDate: '2026-11-03',
      dueDate: '2026-11-04',
      components: [],
      operations: [],
      outputs: [],
      warnings: [],
      canChange: 'true',
    },
  },
};

function setup(options: { locale?: Locale } = {}) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name, _companyId, filter) => {
    if (name === 'production.order-list') {
      if (filter?.status === 'released') return { rows: RELEASED_ROWS, nextAfter: null };
      if (filter?.status === 'draft') return { rows: DRAFT_ROWS, nextAfter: null };
    }
    if (name === 'work-center.list') {
      return {
        rows: [
          { id: 'CNC', code: 'CNC', name: 'CNC Milling', kind: 'internal', blocked: false },
          { id: 'ASSY', code: 'ASSY', name: 'Assembly', kind: 'internal', blocked: false },
          { id: 'FIT', code: 'FIT', name: 'Fitting', kind: 'internal', blocked: false },
        ],
        nextAfter: null,
      };
    }
    return { rows: [], nextAfter: null };
  });
  client.getRecord.mockImplementation(async (_entity, id) => RECORDS[id] ?? null);
  const server = approvalServer(client);
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: (name) => name === 'production.change-order',
    operationPermitted: () => true,
  };
  const utils = renderIn(
    <MemoryRouter initialEntries={['/manufacturing/planning-board']}>
      <Routes>
        <Route path="/manufacturing/planning-board" element={<PlanningBoardPage />} />
      </Routes>
    </MemoryRouter>,
    options.locale ?? 'en',
  );
  return { client, server, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

const WAITING = /Waiting for approval/;
const inspector = () => document.querySelector('aside.planning-board-inspector') as HTMLElement;

async function reschedule(user: User, client: ReturnType<typeof fakeClient>, executes: number) {
  await user.click(screen.getByRole('button', { name: 'Reschedule' }));
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(executes));
  await waitFor(() => expect(screen.getByRole('button', { name: 'Reschedule' })).toBeEnabled());
}

async function selectMo1(user: User) {
  await screen.findByText('CNC');
  await user.click(screen.getAllByRole('button', { name: /MO-1\b/ })[0]!);
  await screen.findByText('MO-1 · TABLE');
}

describe('#812 a reschedule held for approval on the planning board', () => {
  it('another order selected after the hold: its inspector shows no waiting notice; back on the order, the notice is there', async () => {
    const { client, user } = setup();
    await selectMo1(user);
    await user.click(screen.getByRole('button', { name: '+1 day' }));
    await reschedule(user, client, 1);
    expect(await screen.findByText(WAITING)).toBeInTheDocument();

    await user.click(screen.getAllByRole('button', { name: /MO-10/ })[0]!);
    await screen.findByText('MO-10 · MACHINE');
    expect(inspector().querySelector('strong')!.textContent).toContain('MO-10');
    expect(inspector().textContent).not.toMatch(WAITING);

    await user.click(screen.getAllByRole('button', { name: /MO-1\b/ })[0]!);
    await screen.findByText('MO-1 · TABLE');
    expect(inspector().textContent).toMatch(WAITING);
  });

  it('the same dates again while it waits: the same id, the same approval; other dates: a new id', async () => {
    const { client, server, user } = setup();
    await selectMo1(user);
    await user.click(screen.getByRole('button', { name: '+1 day' }));
    await reschedule(user, client, 1);
    await screen.findByText(WAITING);

    await reschedule(user, client, 2);
    await user.click(screen.getByRole('button', { name: '+1 day' }));
    await reschedule(user, client, 3);

    const [a, b, c] = server.executedIds();
    expect(b).toBe(a);
    expect(c).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1', 'approval-2']);
  });
});
