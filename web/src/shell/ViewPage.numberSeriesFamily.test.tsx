import { screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { MockServer } from '../../mock/handlers';
import { adaptCatalog, adaptRecord, parseJsonExact } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog, Locale, RecordMeta } from '../contracts/types';
import { RuleProvidersContext } from '../i18n/serverText';
import { RecordView } from '../records/RecordView';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/reservation-due-date-numbering-rules.md (#626 amendment) on the mock (the dev:mock app's GET /contracts,
// GET /views, GET /queries and GET /records):
// - RDN107: Setup → Number series shows the column "Family" / "Pere" right after "Code"; SI.2026 and SI.2027 show SI and
//   SO.SHOP shows SO; bases are empty; the rows appear in the order the read gives (the web never reorders them).
// - RDN16 (the mock's world): the mock's MO-91 and MO-92 (RDN10 committed) show "Reserved by rule: Toy priority" under line
//   1's reserved quantity, titled from the mock metadata's rules[].providers; MO-85 shows none.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const EMAIL = 'admin@dev';

/** A GET of the mock as the browser makes it; metadata is read with JSON.parse, data with exact numbers. */
function get(server: MockServer, path: string, exact = false): unknown {
  const res = server.handle({ method: 'GET', url: path, headers: { authorization: `Bearer dev:${EMAIL}`, 'x-company-id': 'demo' }, body: '' });
  expect(res.status, `GET ${path}`).toBe(200);
  const text = typeof res.body === 'string' ? res.body : JSON.stringify(res.body ?? null);
  return exact ? parseJsonExact(text) : JSON.parse(text);
}

function rowsOf(body: unknown): Record<string, unknown>[] {
  return (Array.isArray(body) ? body : (body as { rows: Record<string, unknown>[] }).rows) ?? [];
}

// ==== RDN107 =================================================================================================================

/** RDN106's list as the read gives it, deliberately NOT in code order, so a web that sorts would show it differently. */
const READ_ORDER = [
  { id: 'SO.SHOP', code: 'SO.SHOP', family: 'SO', prefix: 'SO-SHOP-', width: 0, lastNumber: null, nextNumber: 'SO-SHOP-1' },
  { id: 'SI', code: 'SI', family: null, prefix: 'SI-', width: 0, lastNumber: null, nextNumber: 'SI-1' },
  { id: 'SI.2027', code: 'SI.2027', family: 'SI', prefix: 'SI-2027-', width: 0, lastNumber: null, nextNumber: 'SI-2027-1' },
  { id: 'SI.2026', code: 'SI.2026', family: 'SI', prefix: 'SI-2026-', width: 0, lastNumber: null, nextNumber: 'SI-2026-1' },
  { id: 'SO', code: 'SO', family: null, prefix: 'SO-', width: 0, lastNumber: null, nextNumber: 'SO-1' },
];

function openList(locale: Locale, rows: Record<string, unknown>[]) {
  const server = new MockServer();
  const catalog = adaptCatalog(get(server, '/contracts'));
  const views = get(server, '/views') as ViewDefinition[];
  const commands = (get(server, '/me/commands') as { commands: string[] }).commands;
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) => (name === 'number-series.list' ? { rows, nextAfter: null } : { rows: [], nextAfter: null }));
  auth.user = { id: 'u1', name: 'Dev', email: EMAIL, tenant: 'dev', scopes: ['setup.admin'], accessToken: `dev:${EMAIL}` };
  session.value = {
    client,
    catalog,
    views,
    companies: [],
    company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: ['setup.admin'],
    permitted: (name) => commands.includes(name),
  };
  const router = createMemoryRouter([{ path: '/views/:id', element: <ViewPage /> }], { initialEntries: ['/views/number-series.list'] });
  return renderIn(<RouterProvider router={router} />, locale);
}

/** The header texts of the list's grid and each data row's cell texts, in the order shown. */
function table(): { headers: string[]; rows: string[][] } {
  const grid = screen.getByRole('grid');
  const headers = within(grid)
    .getAllByRole('columnheader')
    .map((h) => h.textContent?.trim() ?? '');
  const rows = within(grid)
    .getAllByRole('row')
    .filter((r) => within(r).queryAllByRole('columnheader').length === 0)
    .map((r) => [...r.querySelectorAll('[role="gridcell"], [role="cell"], td')].map((c) => c.textContent?.trim() ?? ''));
  return { headers, rows };
}

describe('RDN107: Setup → Number series shows each series\' family after its code', () => {
  it('the mock serves the view with family after code and rows with family (precondition of RDN107 on the mock)', () => {
    const server = new MockServer();
    const views = get(server, '/views') as ViewDefinition[];
    const view = views.find((v) => v.id === 'number-series.list') as (ViewDefinition & { columns?: { field: string }[] }) | undefined;
    expect(view?.columns?.map((c) => c.field)).toEqual(['code', 'family', 'prefix', 'width', 'lastNumber', 'nextNumber']);

    const rows = rowsOf(get(server, '/queries/number-series.list'));
    expect(rows.map((r) => r.code)).toEqual(['SC', 'SI', 'SI.2026', 'SI.2027', 'SO', 'SO.SHOP']);
    expect(rows.map((r) => r.family)).toEqual([null, null, 'SI', 'SI', null, 'SO']);
    expect((get(server, '/records/number-series/SI.2026') as { values?: { family?: unknown } }).values?.family).toBe('SI');

    const catalog = adaptCatalog(get(server, '/contracts'));
    const family = catalog.queries.find((q) => q.name === 'number-series.list')?.columns.find((c) => c.name === 'family');
    expect(family?.label).toEqual({ en: 'Family', et: 'Pere' });
  });

  it.each([
    ['en', 'Code', 'Family'],
    ['et', 'Kood', 'Pere'],
  ] as const)('%s: the column %s is followed by %s; members show their base, bases are empty', async (locale, code, family) => {
    const server = new MockServer();
    openList(locale, rowsOf(get(server, '/queries/number-series.list', true)));

    await screen.findByRole('grid');
    await waitFor(() => expect(table().rows.length).toBeGreaterThanOrEqual(6));
    const { headers, rows } = table();
    const at = headers.findIndex((h) => h.startsWith(code));
    expect(at, `the headers ${JSON.stringify(headers)} must have ${code}`).toBeGreaterThanOrEqual(0);
    expect(headers[at + 1]).toMatch(new RegExp(`^${family}`));

    const familyOf = (series: string) => rows.find((r) => r[at] === series)?.[at + 1];
    expect(familyOf('SI.2026')).toBe('SI');
    expect(familyOf('SI.2027')).toBe('SI');
    expect(familyOf('SO.SHOP')).toBe('SO');
    for (const base of ['SC', 'SI', 'SO']) expect(['', '—']).toContain(familyOf(base));
  });

  it('the rows appear in the order the read gives; the web never reorders them', async () => {
    openList('en', READ_ORDER);

    await screen.findByRole('grid');
    await waitFor(() => expect(table().rows.length).toBe(READ_ORDER.length));
    const { headers, rows } = table();
    const at = headers.findIndex((h) => h.startsWith('Code'));
    expect(rows.map((r) => r[at])).toEqual(['SO.SHOP', 'SI', 'SI.2027', 'SI.2026', 'SO']);
    expect(rows.map((r) => r[at + 1]).map((f) => (f === '—' ? '' : f))).toEqual(['SO', '', 'SI', 'SI', '']);
  });
});

// ==== RDN16 on the mock ======================================================================================================

function mockCatalog(server: MockServer): ContractCatalog {
  return adaptCatalog(get(server, '/contracts'));
}

async function showOrder(no: string, locale: Locale = 'en') {
  const server = new MockServer();
  const catalog = mockCatalog(server);
  const meta = (catalog.records ?? []).find((r) => r.entity === 'production-order') as RecordMeta;
  const client = fakeClient();
  client.getRecord.mockImplementation(async (_entity, id) => adaptRecord(get(server, `/records/production-order/${id}`, true)));
  renderIn(
    <RuleProvidersContext.Provider value={catalog.ruleProviders ?? []}>
      <RecordView
        meta={meta}
        id={no}
        client={client}
        companyId="demo"
        records={catalog.records ?? []}
        queries={catalog.queries}
        commands={catalog.commands}
        currency="EUR"
        commandLabel={(c) => c}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-12-10"
      />
    </RuleProvidersContext.Provider>,
    locale,
  );
  await screen.findByRole('heading', { level: 1, name: no });
}

function line1ReservedCell(reserved: string): HTMLElement {
  const section = screen.getByRole('region', { name: /^(Components|Komponendid)$/ });
  const headers = within(section)
    .getAllByRole('columnheader')
    .map((h) => h.textContent?.trim() ?? '');
  const at = headers.findIndex((h) => h.startsWith(reserved));
  expect(at).toBeGreaterThanOrEqual(0);
  const row = within(section)
    .getAllByRole('row')
    .find((r) => r.querySelectorAll('[role="gridcell"], [role="cell"], td')[0]?.textContent?.trim() === '1');
  expect(row, 'line 1 is a row').toBeDefined();
  return [...row!.querySelectorAll<HTMLElement>('[role="gridcell"], [role="cell"], td')][at]!;
}

describe('RDN16 on the mock: MO-91 and MO-92 of RDN10 show Reserved by rule: Toy priority', () => {
  it('the mock serves MO-91 and MO-92 with line 1 reservedByRule toy.priority, MO-85 with null, and lists the toy on its slot', () => {
    const server = new MockServer();
    const line1 = (no: string) => {
      const body = get(server, `/records/production-order/${no}`) as { values?: { components?: Record<string, unknown>[] } };
      return body.values?.components?.find((c) => c.lineNo === 1);
    };
    expect(line1('MO-91')).toMatchObject({ reserved: 0, shortage: 30, reservedByRule: 'toy.priority' });
    expect(line1('MO-92')).toMatchObject({ reserved: 30, shortage: 0, reservedByRule: 'toy.priority' });
    expect(line1('MO-85')).toMatchObject({ reservedByRule: null });
    expect(mockCatalog(server).ruleProviders).toEqual(
      expect.arrayContaining([
        expect.objectContaining({ slot: 'manufacturing.reserve-material', name: 'toy.priority', label: expect.objectContaining({ en: 'Toy priority' }) }),
        expect.objectContaining({ slot: 'finance.due-date', name: 'toy.month-end', label: expect.objectContaining({ en: 'Toy month end' }) }),
      ]),
    );
  });

  it.each([
    ['MO-91', 'en', 'Reserved', 'Reserved by rule: Toy priority'],
    ['MO-92', 'en', 'Reserved', 'Reserved by rule: Toy priority'],
    ['MO-91', 'et', 'Reserveeritud', 'Reserveeris reegel: Toy priority'],
    ['MO-92', 'et', 'Reserveeritud', 'Reserveeris reegel: Toy priority'],
  ] as const)('%s in %s', async (no, locale, reserved, marker) => {
    await showOrder(no, locale);
    expect(line1ReservedCell(reserved).textContent).toContain(marker);
  });

  it('MO-85 (no rule) shows no marker', async () => {
    await showOrder('MO-85');
    expect(document.body.textContent).not.toMatch(/Reserved by rule/);
  });
});
