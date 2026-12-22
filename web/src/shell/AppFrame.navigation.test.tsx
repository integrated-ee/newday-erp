import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { Link, MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { AuthUser } from '../auth/auth';
import type { Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { ViewDefinition, ViewNavSection } from '../views/viewDefinition';
import { AppFrame } from './AppFrame';
import type { Session } from './session';

// docs/specs/reports-and-navigation-ui.md RN65-RN71 (#365): the sidebar in sections. Home first, then the nine
// sections (seven, plus Inventory and Manufacturing from operations-web.md OW2, OW4, OW5, #504) as fold-out headings (buttons with aria-expanded), the current page's section open, the state remembered
// per browser (localStorage `newday.nav.sections`), only what the person may see, by keyboard, and the same in the
// phone menu. The views are the shipped table of the spec, registered here in a scrambled order on purpose.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const S = (id: string, en: string, et: string, order: number): ViewNavSection => ({ id, title: { en, et }, order });
const SALES = S('sales', 'Sales', 'Müük', 10);
const PURCHASES = S('purchases', 'Purchases', 'Ost', 20);
const INVENTORY = S('inventory', 'Inventory', 'Ladu', 25);
const MANUFACTURING = S('manufacturing', 'Manufacturing', 'Tootmine', 27);
const FINANCE = S('finance', 'Finance', 'Finants', 30);
const PROJECTS = S('projects', 'Projects and services', 'Projektid ja teenused', 40);
const CRM = S('crm', 'CRM', 'Kliendisuhted', 50);
const BANKING = S('banking', 'Banking and inbox', 'Pank ja sisendkaust', 60);
const SETUP = S('setup', 'Setup', 'Seadistus', 90);

function grid(id: string, en: string, et: string, section: ViewNavSection, navOrder: number, scope?: string): ViewDefinition {
  return { id, version: 1, kind: 'grid', title: { en, et }, query: id, section, navOrder, ...(scope ? { scope } : {}) };
}

const VIEWS: ViewDefinition[] = [
  grid('number-series.list', 'Number series', 'Numbriseeriad', SETUP, 70, 'setup.admin'),
  grid('contact.list', 'Contacts', 'Kontaktid', CRM, 10),
  grid('sales.invoice-list', 'Sales invoices', 'Müügiarved', SALES, 30),
  grid('currency.list', 'Currencies', 'Valuutad', FINANCE, 50),
  grid('inbox.items', 'Inbox', 'Sisendkaust', BANKING, 10),
  grid('vendor.list', 'Vendors', 'Hankijad', PURCHASES, 10),
  grid('customer.list', 'Customers', 'Kliendid', SALES, 10),
  { id: 'reporting.reports', version: 1, kind: 'page', title: { en: 'Reports', et: 'Aruanded' }, page: 'reports', section: FINANCE, navOrder: 40, scope: 'reporting.read' },
  grid('project.list', 'Projects', 'Projektid', PROJECTS, 10),
  grid('account.list', 'Chart of accounts', 'Kontoplaan', FINANCE, 10),
  grid('identity.people', 'People', 'Inimesed', SETUP, 90, 'identity.admin'),
  grid('bom.list', 'BOMs', 'Kooslused', MANUFACTURING, 40, 'manufacturing.setup'),
  grid('stock.on-hand', 'Stock on hand', 'Laoseis', INVENTORY, 40),
  grid('cost-version.list', 'Cost versions', 'Kuluversioonid', INVENTORY, 70, 'standard-cost.manage'),
  grid('item.list', 'Items', 'Kaubad', INVENTORY, 10),
  grid('work-center.list', 'Work centers', 'Töökeskused', MANUFACTURING, 70, 'manufacturing.setup'),
  grid('sales.credit-memo-list', 'Sales credit memos', 'Müügi kreeditarved', SALES, 40),
  grid('purchase.invoice-list', 'Purchase invoices', 'Ostuarved', PURCHASES, 20),
  grid('open-item.list', 'Open items', 'Avatud kanded', FINANCE, 30),
  grid('sales.quote-list', 'Quotes', 'Pakkumised', SALES, 20),
  grid('customer-posting-group.list', 'Customer posting groups', 'Kliendi konteerimisgrupid', SETUP, 10, 'setup.admin'),
  { id: 'sales.invoice', version: 1, kind: 'form', title: { en: 'New sales invoice', et: 'Uus müügiarve' }, command: 'sales.post-invoice' },
];

const ADMIN = ['setup.admin', 'identity.admin', 'reporting.read', 'customer.write', 'sales.post', 'inventory.setup', 'manufacturing.setup', 'standard-cost.manage'];
const ACCOUNTANT = ['customer.write', 'sales.post', 'reporting.read'];
const SECTION_NAMES = ['Sales', 'Purchases', 'Inventory', 'Manufacturing', 'Finance', 'Projects and services', 'CRM', 'Banking and inbox', 'Setup'];
const STORAGE_KEY = 'newday.nav.sections';

function Page() {
  return <Link to="/views/vendor.list">Open vendors</Link>;
}

function renderFrame(path: string, scopes: readonly string[] = ADMIN, locale: Locale = 'en', views: ViewDefinition[] = VIEWS) {
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: [...scopes], accessToken: 'dev:admin@dev' };
  session.value = {
    client: fakeClient(),
    catalog,
    views,
    companies: [{ id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' }],
    company: { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' },
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: scopes,
    permitted: () => true,
  };
  return renderIn(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route element={<AppFrame />}>
          <Route path="/" element={<Page />} />
          <Route path="/views/:id" element={<Page />} />
          <Route path="/records/:entity/:id" element={<Page />} />
          <Route path="/reports/*" element={<Page />} />
        </Route>
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

/** The sidebar (the navigation outside the phone menu). */
const sidebar = () => screen.getAllByRole('navigation', { name: 'Main', hidden: true }).find((n) => n.closest('[role="dialog"]') === null)!;

const headings = (nav: HTMLElement) => within(nav).getAllByRole('button', { hidden: true });

const expanded = (nav: HTMLElement) =>
  Object.fromEntries(headings(nav).map((b) => [b.textContent?.trim(), b.getAttribute('aria-expanded')]));

const linksOf = (nav: HTMLElement) => within(nav).queryAllByRole('link').map((a) => a.textContent?.trim());

beforeEach(() => {
  localStorage.clear();
});

describe('RN65 sections, the current one open', () => {
  it('Home first, then the nine headings in their order; only the current page section is open', async () => {
    renderFrame('/views/sales.invoice-list');
    const nav = sidebar();

    expect(linksOf(nav)[0]).toBe('Home');
    expect(headings(nav).map((b) => b.textContent?.trim())).toEqual(SECTION_NAMES);
    expect(expanded(nav)).toEqual({
      Sales: 'true',
      Purchases: 'false',
      Inventory: 'false',
      Manufacturing: 'false',
      Finance: 'false',
      'Projects and services': 'false',
      CRM: 'false',
      'Banking and inbox': 'false',
      Setup: 'false',
    });
    expect(linksOf(nav)).toEqual(['Home', 'Customers', 'Quotes', 'Sales invoices', 'Sales credit memos']);
    expect(within(nav).getByRole('link', { name: 'Sales invoices' })).toHaveAttribute('aria-current', 'page');
  });

  it('every heading controls its own list', async () => {
    renderFrame('/views/sales.invoice-list');
    const nav = sidebar();

    const sales = within(nav).getByRole('button', { name: 'Sales' });
    const controlled = document.getElementById(sales.getAttribute('aria-controls') ?? '');
    expect(controlled).not.toBeNull();
    expect(within(controlled!).getAllByRole('link').map((a) => a.textContent?.trim())).toEqual(['Customers', 'Quotes', 'Sales invoices', 'Sales credit memos']);
    const ids = headings(nav).map((b) => b.getAttribute('aria-controls'));
    expect(new Set(ids).size).toBe(ids.length);
  });

  it('at Home every section is closed', async () => {
    renderFrame('/');
    const nav = sidebar();

    expect(Object.values(expanded(nav))).toEqual(SECTION_NAMES.map(() => 'false'));
    expect(linksOf(nav)).toEqual(['Home']);
  });

  it('a record opens the section of its list', async () => {
    renderFrame('/records/vendor/V');
    const nav = sidebar();

    expect(expanded(nav).Purchases).toBe('true');
    expect(expanded(nav).Sales).toBe('false');
    expect(within(nav).getByRole('link', { name: 'Vendors' })).toHaveAttribute('aria-current', 'page');
  });

  it.each([
    '/reports/run/TB?from=2026-03-01&to=2026-03-31',
    '/reports/vat-reconciliation?returnCode=KMD&from=2026-11-01&to=2026-12-31',
  ])('a report page (%s) opens Finance with Reports current, linking to /reports', async (path) => {
    renderFrame(path);
    const nav = sidebar();

    expect(expanded(nav).Finance).toBe('true');
    const reports = within(nav).getByRole('link', { name: 'Reports' });
    expect(reports).toHaveAttribute('href', '/reports');
    expect(reports).toHaveAttribute('aria-current', 'page');
    expect(linksOf(nav)).toEqual(['Home', 'Chart of accounts', 'Open items', 'Reports', 'Currencies']);
  });
});

describe('RN66 opening and closing', () => {
  it('a heading toggles its section; going to a page in a closed section opens it too', async () => {
    const { user } = renderFrame('/views/sales.invoice-list');
    const nav = sidebar();

    await user.click(within(nav).getByRole('button', { name: 'Finance' }));
    expect(expanded(nav)).toMatchObject({ Sales: 'true', Finance: 'true', Purchases: 'false' });
    expect(within(nav).getByRole('link', { name: 'Chart of accounts' })).toBeInTheDocument();

    await user.click(screen.getByRole('link', { name: 'Open vendors' }));
    await waitFor(() => expect(expanded(nav).Purchases).toBe('true'));
    expect(expanded(nav)).toMatchObject({ Sales: 'true', Finance: 'true' });

    await user.click(within(nav).getByRole('button', { name: 'Sales' }));
    expect(expanded(nav).Sales).toBe('false');
    expect(within(nav).queryByRole('link', { name: 'Customers' })).not.toBeInTheDocument();
  });
});

describe('RN67 remembered per browser', () => {
  it('what the person opened and closed survives a reload; the current page section is opened as well', async () => {
    const first = renderFrame('/views/sales.invoice-list');
    await first.user.click(within(sidebar()).getByRole('button', { name: 'Finance' }));
    await first.user.click(within(sidebar()).getByRole('button', { name: 'Sales' }));
    expect(localStorage.getItem(STORAGE_KEY)).not.toBeNull();
    first.unmount();

    const home = renderFrame('/');
    expect(expanded(sidebar())).toMatchObject({ Finance: 'true', Sales: 'false', Purchases: 'false' });
    home.unmount();

    renderFrame('/views/sales.invoice-list');
    expect(expanded(sidebar())).toMatchObject({ Finance: 'true', Sales: 'true', Purchases: 'false' });
  });

  it.each([['not json'], ['["finance"]'], ['{"finance":"yes"}'], ['null']])('a stored %s is ignored', async (stored) => {
    localStorage.setItem(STORAGE_KEY, stored);

    renderFrame('/');

    expect(Object.values(expanded(sidebar()))).toEqual(SECTION_NAMES.map(() => 'false'));
  });
});

describe('RN68 only what the person may see', () => {
  it('the accountant has no Setup and no Manufacturing at all; Finance holds the chart of accounts, open items, reports and currencies', async () => {
    const { user } = renderFrame('/', ACCOUNTANT);
    const nav = sidebar();

    // OW4: every Manufacturing entry needs manufacturing.setup, so the heading goes.
    expect(headings(nav).map((b) => b.textContent?.trim())).toEqual(SECTION_NAMES.filter((s) => s !== 'Setup' && s !== 'Manufacturing'));
    await user.click(within(nav).getByRole('button', { name: 'Finance' }));
    expect(linksOf(nav)).toEqual(['Home', 'Chart of accounts', 'Open items', 'Reports', 'Currencies']);
  });

  it('without reporting.read there is no Reports link', async () => {
    const { user } = renderFrame('/', ['customer.write', 'sales.post']);
    const nav = sidebar();

    await user.click(within(nav).getByRole('button', { name: 'Finance' }));

    expect(linksOf(nav)).toEqual(['Home', 'Chart of accounts', 'Open items', 'Currencies']);
  });

  it('a section none of whose entries the person may see is not shown', async () => {
    const scopedInbox = VIEWS.map((v) => (v.id === 'inbox.items' ? { ...v, scope: 'inbox.write' } : v));

    renderFrame('/', ADMIN, 'en', scopedInbox);

    expect(headings(sidebar()).map((b) => b.textContent?.trim())).toEqual(SECTION_NAMES.filter((s) => s !== 'Banking and inbox'));
  });
});

describe('RN69 keyboard', () => {
  it('Tab goes from Home through the headings of closed sections; Enter opens, Space closes, the focus stays', async () => {
    const { user } = renderFrame('/');
    const nav = sidebar();
    within(nav).getByRole('link', { name: 'Home' }).focus();

    for (const name of SECTION_NAMES) {
      await user.tab();
      expect(within(nav).getByRole('button', { name })).toHaveFocus();
    }

    const finance = within(nav).getByRole('button', { name: 'Finance' });
    finance.focus();
    await user.keyboard('{Enter}');
    expect(finance).toHaveAttribute('aria-expanded', 'true');
    expect(finance).toHaveFocus();
    await user.tab();
    expect(within(nav).getByRole('link', { name: 'Chart of accounts' })).toHaveFocus();

    finance.focus();
    await user.keyboard(' ');
    expect(finance).toHaveAttribute('aria-expanded', 'false');
    expect(finance).toHaveFocus();
  });
});

describe('RN70 the phone menu', () => {
  it('has the same headings in the same state; a toggle there is shared and remembered; a link closes it', async () => {
    const { user } = renderFrame('/views/sales.invoice-list');

    await user.click(screen.getByRole('button', { name: 'Menu' }));
    const dialog = await screen.findByRole('dialog');
    const drawer = within(dialog).getByRole('navigation', { name: 'Main' });

    expect(headings(drawer).map((b) => b.textContent?.trim())).toEqual(SECTION_NAMES);
    expect(expanded(drawer)).toEqual(expanded(sidebar()));

    await user.click(within(drawer).getByRole('button', { name: 'Finance' }));
    expect(expanded(drawer).Finance).toBe('true');
    expect(expanded(sidebar()).Finance).toBe('true');
    expect(JSON.parse(localStorage.getItem(STORAGE_KEY) ?? '{}')).toMatchObject({ finance: true });

    await user.click(within(drawer).getByRole('link', { name: 'Chart of accounts' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('RN71 Estonian', () => {
  it('the headings, Home and Reports in Estonian', async () => {
    const { user } = renderFrame('/', ADMIN, 'et');
    const nav = screen.getAllByRole('navigation', { name: 'Põhimenüü' }).find((n) => n.closest('[role="dialog"]') === null)!;

    expect(within(nav).getByRole('link', { name: 'Avaleht' })).toBeInTheDocument();
    expect(headings(nav).map((b) => b.textContent?.trim())).toEqual(['Müük', 'Ost', 'Ladu', 'Tootmine', 'Finants', 'Projektid ja teenused', 'Kliendisuhted', 'Pank ja sisendkaust', 'Seadistus']);

    await user.click(within(nav).getByRole('button', { name: 'Finants' }));
    expect(within(nav).getByRole('link', { name: 'Aruanded' })).toHaveAttribute('href', '/reports');
  });
});

// docs/specs/operations-web.md (#504) OW2, OW4 on the rendered sidebar.
describe('OW2, OW4 Inventory and Manufacturing in the sidebar', () => {
  it('OW2: /views/item.list opens Inventory with Items current; the others closed', async () => {
    renderFrame('/views/item.list');
    const nav = sidebar();

    expect(expanded(nav)).toMatchObject({ Inventory: 'true', Manufacturing: 'false', Sales: 'false', Finance: 'false' });
    expect(within(nav).getByRole('link', { name: 'Items' })).toHaveAttribute('aria-current', 'page');
    expect(linksOf(nav)).toEqual(['Home', 'Items', 'Stock on hand', 'Cost versions']);
  });

  it('OW2: a BOM opens Manufacturing with BOMs, then Work centers', async () => {
    renderFrame('/views/bom.list');
    const nav = sidebar();

    expect(expanded(nav)).toMatchObject({ Manufacturing: 'true', Inventory: 'false' });
    expect(linksOf(nav)).toEqual(['Home', 'BOMs', 'Work centers']);
  });

  it('OW4: the accountant sees Inventory without Cost versions', async () => {
    const { user } = renderFrame('/', ACCOUNTANT);
    const nav = sidebar();

    await user.click(within(nav).getByRole('button', { name: 'Inventory' }));

    expect(linksOf(nav)).toEqual(['Home', 'Items', 'Stock on hand']);
    expect(within(nav).queryByRole('button', { name: 'Manufacturing' })).not.toBeInTheDocument();
  });
});
