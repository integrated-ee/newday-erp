import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import { serializeCommand } from '../api/serialize';
import type { AuthUser } from '../auth/auth';
import type { CommandMeta, Locale, RecordData, RecordMeta } from '../contracts/types';
import { RecordView } from '../records/RecordView';
import { fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { RecordActionPage } from './pages';
import type { Session } from './session';

// Review m4 of PR #836 (#358, ADR 0061): the contract record shows its bill-from and its Edit ("Change contract")
// prefills it. The server checks a bill-from only when it differs from the stored one, so sending it back as stored
// never refuses an Edit (CE7 in tests/NewDay.Modules.Contracts.Tests/ContractEditBillFromTests.cs). On the REAL
// generated contracts (contracts/ui-metadata.json); the record's values are what GET /records/contract/CT-1 returns.
// The scenarios, stated so the PR can quote them:
//
// CE-W7  Given CT-1 billed from 1 Dec 2026. When its record is opened. Then it shows "Bill from" 2026-12-01 (in Estonian
//        "Arvelda alates" 01.12.2026); a contract without a bill-from shows "Bill from" as "—".
// CE-W8  When Edit is chosen on CT-1. Then "Change contract" shows Bill from 2026-12-01, and the simulation on opening and
//        the save unchanged both send billFrom "2026-12-01".
// CE-W9  When the person empties Bill from and saves. Then billFrom is sent as null (clear), not left out (keep).
// CE-W10 Given a contract without a bill-from. When Edit is chosen and saved unchanged. Then Bill from is empty and
//        billFrom is left out of the simulation and the save (keep), never null.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

function contractUpdate(): CommandMeta {
  const found = catalog.commands.find((c) => c.name === 'contract.update');
  if (!found) throw new Error('the real metadata has no command contract.update');
  return found;
}

function contractRecordMeta(): RecordMeta {
  const found = (catalog.records ?? []).find((r) => r.entity === 'contract');
  if (!found) throw new Error('the real metadata has no contract record');
  return found;
}

type Payload = Record<string, unknown>;

const hosting = { description: 'Hosting', quantity: '1', unitPrice: '49.90', productGroup: 'SERVICES', taxCategory: 'STANDARD', dimensions: [] };

/** A contract as its record returns it, version 3, with the given bill-from (null: none). */
function contract(code: string, billFrom: string | null): RecordData {
  return {
    id: code,
    entity: 'contract',
    stream: `contracts.contract/c1:${code}`,
    version: 3,
    values: {
      code,
      description: 'Hosting',
      customer: { id: '00000000-0000-4000-8000-00000000c0c1', label: 'Acme OÜ' },
      startDate: '2026-11-01',
      endDate: null,
      interval: 'monthly',
      timing: 'in-advance',
      currency: 'EUR',
      reference: null,
      billFrom,
      lines: [hosting],
      indexations: [],
      periods: [],
      billingProblem: null,
    },
  };
}

const ct1 = contract('CT-1', '2026-12-01');
const ct2 = contract('CT-2', null);

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));

/** What the server gets for a payload (api/http.ts serializes with serializeCommand). */
const wire = (payload: unknown): Payload => JSON.parse(serializeCommand(contractUpdate(), payload as Payload)) as Payload;

/** The value shown next to a record field's label (a dt and its dd). */
function shownValue(term: string): string | undefined {
  const dt = screen.getAllByRole('term').find((t) => t.textContent?.trim() === term);
  expect(dt, `the record must show a field "${term}"`).toBeDefined();
  return dt!.nextElementSibling?.textContent?.trim();
}

function openRecord(record: RecordData, locale: Locale = 'en') {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  return renderIn(
    <RecordView
      meta={contractRecordMeta()}
      id={record.id}
      client={client}
      companyId="c1"
      records={catalog.records ?? []}
      queries={catalog.queries}
      commands={catalog.commands}
      currency="EUR"
      commandLabel={(c) => c}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-12-22"
    />,
    locale,
  );
}

function edit(record: RecordData) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(record);
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  auth.user = { id: 'u1', name: 'Villem', email: 'villem@dev', tenant: 'dev', scopes: [], accessToken: 'dev:villem@dev' };
  session.value = { client, catalog, views: [], companies: [company], company, switchCompany: () => {}, commandLabel: (name) => name };
  const router = createMemoryRouter([{ path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> }], {
    initialEntries: [`/records/contract/${record.id}/do/contract.update`],
  });
  const utils = renderIn(<RouterProvider router={router} />);
  return { client, ...utils };
}

async function simulatedOnOpening(client: ReturnType<typeof fakeClient>): Promise<Payload> {
  await waitFor(() => expect(client.simulate, 'the simulation must run on opening, without a field being touched').toHaveBeenCalled());
  await settle();
  const [name, payload] = client.simulate.mock.calls.at(-1)!;
  expect(name).toBe('contract.update');
  return wire(payload);
}

async function executed(client: ReturnType<typeof fakeClient>): Promise<Payload> {
  await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
  const [name, payload] = client.execute.mock.calls[0]!;
  expect(name).toBe('contract.update');
  return wire(payload);
}

describe('CE-W7: the contract record shows its bill-from', () => {
  it('CT-1 shows Bill from 2026-12-01', async () => {
    // [SCENARIO] CE-W7
    openRecord(ct1);
    await waitFor(() => expect(screen.getAllByRole('term').length).toBeGreaterThan(0));

    expect(shownValue('Bill from')).toBe('2026-12-01');
  });

  it('in Estonian: Arvelda alates 01.12.2026', async () => {
    openRecord(ct1, 'et');
    await waitFor(() => expect(screen.getAllByRole('term').length).toBeGreaterThan(0));

    expect(shownValue('Arvelda alates')).toBe('01.12.2026');
  });

  it('a contract without a bill-from shows Bill from as "—"', async () => {
    openRecord(ct2);
    await waitFor(() => expect(screen.getAllByRole('term').length).toBeGreaterThan(0));

    expect(shownValue('Bill from')).toBe('—');
  });
});

describe('CE-W8–CE-W9: Change contract prefills bill-from', () => {
  it('shows the stored bill-from; the simulation on opening and the save unchanged send it as stored', async () => {
    // [SCENARIO] CE-W8: the server does not check it again (ADR 0061), so an Edit never touching it is not refused.
    const { user, client } = edit(ct1);
    await screen.findByRole('heading', { name: 'Change contract' });
    await waitFor(() => expect(screen.getByLabelText(/^Bill from/)).toHaveValue('2026-12-01'));

    const simulated = await simulatedOnOpening(client);
    expect(simulated['billFrom']).toBe('2026-12-01');
    expect(simulated['expectedVersion']).toBe(3);

    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    const saved = await executed(client);
    expect(saved['billFrom']).toBe('2026-12-01');
    expect(saved['code']).toBe('CT-1');
  });

  it('emptied, bill-from is sent as null (clear), not left out (keep)', async () => {
    // [SCENARIO] CE-W9
    const { user, client } = edit(ct1);
    await screen.findByRole('heading', { name: 'Change contract' });
    const billFrom = screen.getByLabelText(/^Bill from/);
    await waitFor(() => expect(billFrom).toHaveValue('2026-12-01'));
    await simulatedOnOpening(client);

    await user.clear(billFrom);
    await user.tab();
    expect(screen.getByLabelText(/^Bill from/)).toHaveValue('');
    await settle();
    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    const saved = await executed(client);
    expect(Object.hasOwn(saved, 'billFrom'), 'emptied by the person: said, not dropped').toBe(true);
    expect(saved['billFrom']).toBeNull();
  });
});

describe('CE-W10: a contract without a bill-from', () => {
  it('Edit shows Bill from empty and leaves it out of the simulation and the save', async () => {
    // [SCENARIO] CE-W10: never null, which would clear (and be checked) though nothing was there.
    const { user, client } = edit(ct2);
    await screen.findByRole('heading', { name: 'Change contract' });
    expect(screen.getByLabelText(/^Bill from/)).toHaveValue('');

    const simulated = await simulatedOnOpening(client);
    expect(Object.hasOwn(simulated, 'billFrom'), `billFrom must be left out; the simulation sent ${JSON.stringify(simulated['billFrom'])}`).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Change contract' }));

    const saved = await executed(client);
    expect(Object.hasOwn(saved, 'billFrom'), `billFrom must be left out; the save sent ${JSON.stringify(saved['billFrom'])}`).toBe(false);
    expect(saved['code']).toBe('CT-2');
  });
});
