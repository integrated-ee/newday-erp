import { screen, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { AuthUser } from '../auth/auth';
import type { CommandMeta, ContractCatalog, FieldMeta, QueryMeta, RecordMeta } from '../contracts/types';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewCreate, ViewDefinition } from '../views/viewDefinition';
import { ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/operations-web.md (#504) on the grid page: OW17 (a stock.on-hand row opens item/{itemNo} by the query's
// openField, never item/{row id}), OW17a (a row whose openField value is empty is no link; the others are), OW8 (a list
// with `create: false` shows no New, though its entity has item.create and the user may run it).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const text = (name: string, en: string): FieldMeta => ({ name, type: 'text', required: false, label: { en, et: en } });

const onHandQuery: QueryMeta & { openField: string } = {
  name: 'stock.on-hand',
  label: { en: 'Stock on hand', et: 'Laoseis' },
  entity: 'item',
  columns: [text('itemNo', 'Item'), text('locationCode', 'Location'), text('serialNo', 'Serial no.')],
  openField: 'itemNo',
};

const itemRecord: RecordMeta = { entity: 'item', label: { en: 'Item', et: 'Kaup' }, stream: 'inventory.item', titleField: 'no', fields: [text('no', 'No.')] };
const itemCreate: CommandMeta = { ...contractCatalog.commands[0]!, name: 'item.create', label: { en: 'Create item', et: 'Loo kaup' }, fields: [] };

const views: ViewDefinition[] = [
  { id: 'stock.on-hand', version: 1, kind: 'grid', title: { en: 'Stock on hand', et: 'Laoseis' }, query: 'stock.on-hand', create: false as unknown as ViewCreate },
];

function given() {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) =>
    name === 'stock.on-hand'
      ? {
          rows: [
            { id: 'c1:SCANNER:MAIN:A-02::S-1', itemNo: 'SCANNER', locationCode: 'MAIN', serialNo: 'S-1' },
            { id: 'c1:SCANNER:MAIN:A-02::S-2', itemNo: 'SCANNER', locationCode: 'MAIN', serialNo: 'S-2' },
            { id: 'c1:ORPHAN:MAIN:::', itemNo: '', locationCode: 'MAIN', serialNo: 'ORPHAN-ROW' },
          ],
          nextAfter: null,
        }
      : { rows: [], nextAfter: null },
  );
  const catalog: ContractCatalog = { ...contractCatalog, commands: [...contractCatalog.commands, itemCreate], queries: [...contractCatalog.queries, onHandQuery], records: [itemRecord] };
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: [], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views,
    companies: [],
    company: { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
  };
  return renderIn(
    <MemoryRouter initialEntries={['/views/stock.on-hand']}>
      <Routes>
        <Route path="/views/:id" element={<ViewPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

describe('OW17, OW17a the grid page opens a row by its openField', () => {
  it('both SCANNER rows link to /records/item/SCANNER, never to the row id', async () => {
    given();

    const links = await screen.findAllByRole('link', { name: /SCANNER/ });
    const rowLinks = links.filter((a) => a.closest('[role="grid"]') !== null);
    expect(rowLinks.length).toBeGreaterThanOrEqual(2);
    for (const link of rowLinks) {
      expect(link).toHaveAttribute('href', '/records/item/SCANNER');
    }
    expect(document.querySelector('a[href*="c1%3ASCANNER"], a[href*="c1:SCANNER"]')).toBeNull();
  });

  it('the row with an empty item is no link', async () => {
    given();
    await screen.findAllByRole('link', { name: /SCANNER/ });

    const cell = screen.getByText('ORPHAN-ROW');
    const row = cell.closest('tr') as HTMLElement;
    expect(within(row).queryAllByRole('link')).toHaveLength(0);
  });
});

describe('OW8 create: false', () => {
  it('no New on Stock on hand, though item.create exists and is permitted', async () => {
    given();

    expect(await screen.findByRole('heading', { level: 1, name: 'Stock on hand' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Create item' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /^New/ })).not.toBeInTheDocument();
  });
});
