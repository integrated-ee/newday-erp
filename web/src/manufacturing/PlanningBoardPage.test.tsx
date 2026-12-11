import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { Locale, RecordData } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient, refused, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { PlanningBoardPage } from './PlanningBoardPage';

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

function setup(options: { permitted?: readonly string[]; locale?: Locale } = {}) {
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
  client.execute.mockResolvedValue(result({ status: 'committed' }));

  const allowed = options.permitted ?? ['production.change-order'];
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: (name) => allowed.includes(name),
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
  return { client, ...utils };
}

describe('PlanningBoardPage (spec shop-floor-planning-board PB2-PB9)', () => {
  it('PB2: renders work-center swimlanes with remaining hours, order bars, and Shortage badge without double-fetching', async () => {
    const { client } = setup();
    expect(await screen.findByText('CNC')).toBeInTheDocument();
    expect(screen.getByText('ASSY')).toBeInTheDocument();
    expect(screen.getByText('FIT')).toBeInTheDocument();
    expect(screen.getByText('2 h left')).toBeInTheDocument();
    expect(screen.getByText('5 h left')).toBeInTheDocument();
    expect(screen.getByText('14 h left')).toBeInTheDocument();
    expect(screen.getByText('Unassigned')).toBeInTheDocument();
    expect(screen.getByText('Shortage')).toBeInTheDocument();
    expect(client.queryPage.mock.calls.filter((c) => c[0] === 'work-center.list')).toHaveLength(1);
  });

  it('PB3 & PB5: filters by status and switches grouping to By order', async () => {
    const { user } = setup();
    await screen.findByText('CNC');

    await user.selectOptions(screen.getByLabelText('Orders'), 'draft');
    expect(screen.queryByRole('button', { name: /MO-1\b/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /MO-20/ })).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Orders'), 'all');
    await user.selectOptions(screen.getByLabelText('Group by'), 'order');
    expect(screen.getAllByText('MO-1').length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('MO-10').length).toBeGreaterThanOrEqual(1);
    expect(screen.getAllByText('MO-20').length).toBeGreaterThanOrEqual(1);
  });

  it('PB6: selecting an order and shifting +1 day submits production.change-order with shifted dates', async () => {
    const { user, client } = setup();
    await screen.findByText('CNC');

    await user.click(screen.getAllByRole('button', { name: /MO-1\b/ })[0]!);
    expect(await screen.findByText('MO-1 · TABLE')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: '+1 day' }));
    await user.click(screen.getByRole('button', { name: 'Reschedule' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]?.[0]).toBe('production.change-order');
    expect(client.execute.mock.calls[0]?.[1]).toMatchObject({
      orderNo: 'MO-1',
      startDate: '2026-11-03',
      dueDate: '2026-11-06',
    });
    expect(await screen.findByText('Schedule updated for MO-1.')).toBeInTheDocument();
  });

  it('PB7: shows refusal error when production.change-order is refused', async () => {
    const { user, client } = setup();
    client.execute.mockResolvedValueOnce(refused({ code: 'production.date-invalid', message: 'Due date cannot be earlier than start date.' }));
    await screen.findByText('CNC');

    await user.click(screen.getAllByRole('button', { name: /MO-1\b/ })[0]!);
    await user.click(screen.getByRole('button', { name: 'Reschedule' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Due date cannot be earlier than start date.');
  });

  it('PB8: hides reschedule controls when user lacks production.change-order', async () => {
    const { user } = setup({ permitted: [] });
    await screen.findByText('CNC');
    expect(screen.getByText(/Read-only/)).toBeInTheDocument();

    await user.click(screen.getAllByRole('button', { name: /MO-1\b/ })[0]!);
    expect(await screen.findByText('MO-1 · TABLE')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Reschedule' })).not.toBeInTheDocument();
  });

  it('PB9: renders headings and controls in Estonian', async () => {
    setup({ locale: 'et' });
    expect(await screen.findByRole('heading', { level: 1, name: 'Planeerimistahvel' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Eelmine nädal' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Järgmine nädal' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 2, name: 'Tellimuse üksikasjad' })).toBeInTheDocument();
  });
});
