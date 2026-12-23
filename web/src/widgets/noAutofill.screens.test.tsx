import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company } from '../api/client';
import type { PlanBody, PlanClient, PlanOutcome } from '../api/plans';
import type { SystemClient, SystemModules } from '../api/system';
import type { AuthUser } from '../auth/auth';
import type { DocumentsClient } from '../api/documents';
import type { AttachmentRow, CommandMeta, QueryMeta, RecordAction, RecordActionEach, RecordData } from '../contracts/types';
import { PlanningBoardPage } from '../manufacturing/PlanningBoardPage';
import { ShopFloorPage } from '../manufacturing/ShopFloorPage';
import { AttachmentsPanel } from '../records/DocumentSections';
import { EachAction } from '../records/EachAction';
import type { Session } from '../shell/session';
import { SystemModulesPage } from '../system/SystemModulesPage';
import { commandIdField, fakeClient, result } from '../test/fixtures';
import { invoiceList, invoiceRow, invoiceView, PUIT, searchCustomers } from '../test/filterPickerFixtures';
import { renderIn } from '../test/render';
import { READER_SCOPES, renderReports, reportsClient, sessionWith as reportsSession, userWith as reportsUser } from '../test/reportPages';
import { reconciliationClient, renderReconciliation } from '../test/vatReconciliationPage';
import { systemAnswer } from '../test/systemFixtures';
import { KMD_NOV_IDENTIFIER_MISSING_JSON } from '../test/vatReturnFixtures';
import { FILER_SCOPES, renderVat, sessionWith as vatSession, userWith as vatUser, vatClient } from '../test/vatReturnPages';
import { GridViewRenderer } from '../views/GridViewRenderer';
import type { ViewDefinition } from '../views/viewDefinition';

// docs/specs/ui-permissions.md U93-U99 (#217, reopened): U73-U77 put the password-manager ignore set on the command
// forms, the line grid, the pickers and the palette. The rule is "every field the web app renders": screens that render
// their own fields (list filter bars, report parameters, the shop floor terminal, the planning board, record-action and
// setup dialogs, the VAT period page) must carry it too, taken from the same shared place in src/widgets/ (U77). The
// ignore set:
//   autocomplete="off", data-lpignore="true", data-1p-ignore, data-bwignore, data-form-type="other".
// Hidden inputs and file inputs are not checked (U73; open question 16). The sign-in page is not the web app's (U78).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

/** Why a field does not carry the ignore set; null when it does. */
function missing(field: Element): string | null {
  const problems: string[] = [];
  if (field.getAttribute('autocomplete') !== 'off') problems.push(`autocomplete=${field.getAttribute('autocomplete')}`);
  if (field.getAttribute('data-lpignore') !== 'true') problems.push('data-lpignore');
  if (!field.hasAttribute('data-1p-ignore')) problems.push('data-1p-ignore');
  if (!field.hasAttribute('data-bwignore')) problems.push('data-bwignore');
  if (field.getAttribute('data-form-type') !== 'other') problems.push('data-form-type');
  return problems.length === 0 ? null : problems.join(', ');
}

/** The input, select and textarea elements a person can type into or pick from (hidden and file inputs aside). */
function fieldsIn(root: ParentNode): Element[] {
  return [...root.querySelectorAll('input, select, textarea')].filter((f) => !(f instanceof HTMLInputElement && (f.type === 'hidden' || f.type === 'file')));
}

function describeField(field: Element): string {
  const labelled = field.id ? document.querySelector(`label[for="${CSS.escape(field.id)}"]`)?.textContent?.trim() : undefined;
  const name = field.getAttribute('aria-label') ?? labelled ?? field.getAttribute('name') ?? field.id ?? '';
  return `<${field.tagName.toLowerCase()}${field.getAttribute('type') ? ` type=${field.getAttribute('type')}` : ''}> ${name}`;
}

/** Every field under root carries the ignore set; at least `atLeast` fields are there (so an empty screen cannot pass). */
function expectIgnored(root: ParentNode, where: string, atLeast = 1) {
  const fields = fieldsIn(root);
  expect(fields.length, `${where}: precondition, fields rendered`).toBeGreaterThanOrEqual(atLeast);
  const offenders = fields.map((f) => [describeField(f), missing(f)] as const).filter(([, why]) => why !== null);
  expect(offenders, `${where}: every field must carry the password-manager ignore set`).toEqual([]);
}

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

afterEach(() => {
  auth.user = null;
  session.value = null;
});

// ---- U93 the list filter bar -----------------------------------------------------------------------------------------

const entryList: QueryMeta = {
  name: 'bank-entry.list',
  label: { en: 'Bank entries', et: 'Pangakanded' },
  entity: 'bank-entry',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'bookingDate', type: 'date', required: true, label: { en: 'Booking date', et: 'Kande kuupäev' } },
    { name: 'amount', type: 'money', required: true, label: { en: 'Amount', et: 'Summa' } },
    { name: 'counterpartyName', type: 'text', required: false, label: { en: 'Counterparty', et: 'Vastaspool' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'unmatched', label: { en: 'Unmatched', et: 'Sobitamata' } },
        { value: 'posted', label: { en: 'Posted to account', et: 'Kirjendatud kontole' } },
      ],
    },
  ],
  filters: ['status'],
  ranges: ['bookingDate', 'amount'],
  search: ['counterpartyName'],
  sortable: ['bookingDate', 'amount'],
  defaultSort: '-bookingDate',
};

const entryView: ViewDefinition = {
  id: 'bank-entry.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Bank entries', et: 'Pangakanded' },
  query: 'bank-entry.list',
  columns: [{ field: 'bookingDate' }, { field: 'amount' }, { field: 'counterpartyName' }, { field: 'status' }],
  filters: [{ field: 'status' }, { field: 'bookingDate' }, { field: 'amount' }],
};

describe('U93: the list filter bar', () => {
  it('search box, Status select, both dates of the range and the customer picker with its list open', async () => {
    const client = fakeClient();
    client.lookup.mockImplementation(async (_entity, text) => searchCustomers(text));
    client.queryPage.mockResolvedValue({ rows: [invoiceRow('SI-1', PUIT)], nextAfter: null });
    const { container, user } = renderIn(<GridViewRenderer query={invoiceList} view={invoiceView} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} />);
    await screen.findByText('SI-1');

    // Preconditions: the bar has the fields this scenario is about.
    const search = screen.getByRole('searchbox');
    const status = screen.getByRole('combobox', { name: 'Status' });
    const customer = screen.getByRole('combobox', { name: /^Customer$/ });
    expect(missing(search), 'the search box').toBeNull();
    expect(missing(status), 'the Status filter').toBeNull();

    await user.type(customer, 'põh');
    await screen.findByRole('option', { name: /Põhja Puit/ });
    expect(missing(customer), 'the customer picker').toBeNull();
    expectIgnored(container, 'the invoice list filter bar', 5);
  });

  it('the amount range: both number boxes, and the booking date range', async () => {
    const client = fakeClient();
    client.queryPage.mockResolvedValue({ rows: [{ id: 'e-4', bookingDate: '2026-11-30', amount: '-2.50', currency: 'EUR', counterpartyName: null, status: 'posted' }], nextAfter: null });
    const { container } = renderIn(<GridViewRenderer query={entryList} view={entryView} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} />);
    await screen.findByText('-2.50');

    const amount = screen.getByRole('group', { name: 'Amount' });
    expect(missing(within(amount).getByLabelText('From')), 'Amount From').toBeNull();
    expect(missing(within(amount).getByLabelText('To')), 'Amount To').toBeNull();
    const booking = screen.getByRole('group', { name: 'Booking date' });
    expectIgnored(booking, 'the booking date range', 2);
    expectIgnored(container, 'the bank entry filter bar', 6);
  });
});

// ---- U94 report parameters -------------------------------------------------------------------------------------------

describe('U94: the report pages', () => {
  function given() {
    const client = reportsClient();
    auth.user = reportsUser(READER_SCOPES);
    session.value = reportsSession(client);
    return client;
  }

  it('a statement report: From and To', async () => {
    given();
    const { container } = renderReports(['/reports/run/TB?from=2026-03-01&to=2026-03-31']);
    await screen.findByRole('heading', { level: 1 });
    await waitFor(() => expect(fieldsIn(container).length).toBeGreaterThanOrEqual(2));
    expectIgnored(container, 'statement report TB', 2);
  });

  it('the G/L detail: From, To and Accounts', async () => {
    given();
    const { container } = renderReports(['/reports/gl-detail?from=2026-03-01&to=2026-04-30&accounts=1000..1999']);
    await screen.findByRole('heading', { name: '1000 Bank' });
    expectIgnored(container, 'G/L detail', 3);
  });

  it('aged receivables: As of and Buckets', async () => {
    given();
    const { container } = renderReports(['/reports/aged/receivables?asOf=2026-11-30']);
    await screen.findByRole('table', { name: 'Aged receivables' });
    expectIgnored(container, 'aged receivables', 2);
  });

  it('the VAT reconciliation: Return, From and To', async () => {
    given();
    session.value = reportsSession(reconciliationClient());
    const { container } = renderReconciliation();
    await screen.findByRole('table', { name: 'VAT reconciliation' });
    expectIgnored(container, 'VAT reconciliation', 3);
  });
});

// ---- U95 the shop floor terminal / U96 the planning board ------------------------------------------------------------

const order = (no: string, item: string, extra: Record<string, unknown> = {}): RecordData => ({
  id: no,
  entity: 'production-order',
  stream: `manufacturing.production-order/demo:${no}`,
  version: 1,
  values: {
    no,
    status: 'released',
    itemNo: item,
    description: item,
    locationCode: 'PLANT',
    quantity: 10,
    outputQuantity: 4,
    startDate: '2026-11-02',
    dueDate: '2026-11-05',
    components: [{ lineNo: 1, itemNo: 'BOARD', locationCode: 'PLANT', expectedQuantity: 40, consumedQuantity: 16, openQuantity: 24, reserved: 24, shortage: 0, unplanned: false }],
    operations: [{ operationNo: 10, workCenterCode: 'CNC', expectedHours: 3, actualHours: 1, crewSize: 1, subcontractPrice: null }],
    outputs: [{ lineNo: 1, itemNo: item, role: 'main', plannedQuantity: 10, outputQuantity: 4 }],
    warnings: [],
    canChange: 'true',
    ...extra,
  },
});

const ORDER_ROW = { id: 'MO-1', orderNo: 'MO-1', itemNo: 'TABLE', description: 'Table', locationCode: 'PLANT', status: 'released', startDate: '2026-11-02', dueDate: '2026-11-05', quantity: 10, outputQuantity: 4 };

function manufacturingSession(permitted: readonly string[]) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async (name) => {
    if (name === 'production.order-list') return { rows: [ORDER_ROW], nextAfter: null };
    if (name === 'work-center.list') return { rows: [{ id: 'CNC', code: 'CNC', name: 'CNC Milling', kind: 'internal', blocked: false }], nextAfter: null };
    return { rows: [], nextAfter: null };
  });
  client.getRecord.mockImplementation(async (_entity, id) => (id === 'MO-1' ? order('MO-1', 'TABLE') : null));
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  session.value = {
    client,
    catalog: { version: '1', commands: [], queries: [] },
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: (name) => permitted.includes(name),
    operationPermitted: () => true,
  };
  return client;
}

describe('U95: the shop floor terminal', () => {
  it('the order search, Hours, and every Quantity, Lot and Serials field on each tab', async () => {
    manufacturingSession(['production.post-time', 'production.post-consumption', 'production.post-output']);
    const { container, user } = renderIn(
      <MemoryRouter initialEntries={['/manufacturing/shop-floor']}>
        <Routes>
          <Route path="/manufacturing/shop-floor" element={<ShopFloorPage />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByRole('heading', { level: 2, name: /MO-1 — TABLE/ });

    expect(missing(screen.getByRole('searchbox', { name: 'Scan or search order' })), 'the order search').toBeNull();

    const tabs = screen.getAllByRole('tab');
    expect(tabs.length, 'precondition: the Time, Consumption and Output tabs').toBeGreaterThanOrEqual(3);
    for (const tab of tabs) {
      await user.click(tab);
      const name = tab.textContent ?? '';
      expectIgnored(container, `shop floor, tab ${name}`, 2);
    }
    // The fields the people on the floor type into, named so a renamed or dropped field fails here, not silently.
    await user.click(screen.getByRole('tab', { name: 'Output' }));
    expect(missing(screen.getByRole('textbox', { name: 'Quantity' })), 'Output Quantity').toBeNull();
    expect(missing(screen.getByRole('textbox', { name: 'Lot' })), 'Output Lot').toBeNull();
  });
});

describe('U96: the planning board', () => {
  it('its Orders and Group by selects', async () => {
    manufacturingSession(['production.change-order']);
    const { container } = renderIn(
      <MemoryRouter initialEntries={['/manufacturing/planning-board']}>
        <Routes>
          <Route path="/manufacturing/planning-board" element={<PlanningBoardPage />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByText('CNC');

    expect(missing(screen.getByLabelText('Orders')), 'the Orders filter').toBeNull();
    expect(missing(screen.getByLabelText('Group by')), 'Group by').toBeNull();
    expectIgnored(container, 'planning board', 2);
  });
});

// ---- U97 a record action's dialog -------------------------------------------------------------------------------------

describe('U97: a record action that asks for a posting date (Activate all)', () => {
  const each: RecordActionEach = {
    query: 'standard-cost.version-items',
    filters: { versionCode: '$self', costingMethod: 'standard', active: 'false' },
    rowPrefill: { itemNo: '$row.itemNo', versionCode: '$self' },
    asked: ['postingDate'],
  };
  const action: RecordAction & { each: RecordActionEach } = { command: 'standard-cost.activate', label: { en: 'Activate all', et: 'Aktiveeri kõik' }, prefill: {}, each };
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
  const outcome: PlanOutcome = { succeeded: true, committed: true, steps: [], errors: [], warnings: [] };
  const plans: PlanClient = { simulatePlan: vi.fn(async (_plan: PlanBody) => outcome), executePlan: vi.fn(async () => outcome) };

  it('the dialog\'s Posting date', async () => {
    const client = fakeClient();
    client.queryPage.mockResolvedValue({ rows: [], nextAfter: null });
    const { user } = renderIn(
      <EachAction
        action={action}
        command={activate}
        label="Activate all"
        record={record}
        client={client}
        plans={plans}
        companyId="c1"
        planMaxSteps={250}
        today="2026-11-20"
        commandLabel={(name) => name}
        onCommitted={vi.fn()}
      />,
    );
    await user.click(screen.getByRole('button', { name: 'Activate all' }));
    const dialog = await screen.findByRole('dialog');

    expect(missing(within(dialog).getByLabelText(/Posting date/)), 'Posting date').toBeNull();
    expectIgnored(dialog, 'Activate all dialog', 1);
  });
});

describe('U97: a record dialog that asks a reason (Remove attachment)', () => {
  it('the reason field', async () => {
    const row: AttachmentRow = {
      id: 'att-2',
      record: 'sales.invoice/SI-1',
      fileName: 'contract.pdf',
      mediaType: 'application/pdf',
      length: 800,
      sha256: 'd'.repeat(64),
      source: 'upload',
      addedBy: 'villem',
      addedAt: '2026-11-06T09:15:00Z',
    };
    const client = fakeClient();
    client.query.mockResolvedValue([row as unknown as Record<string, unknown>]);
    const documents: DocumentsClient = {
      getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => null),
      downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob([])),
    };
    const { user } = renderIn(<AttachmentsPanel stream="sales.invoice/SI-1" client={client} documents={documents} companyId="c1" canRemove />);
    await user.click(await screen.findByRole('button', { name: 'Remove contract.pdf' }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove attachment' });

    expect(missing(within(dialog).getByLabelText(/Reason/)), 'Reason').toBeNull();
    expectIgnored(dialog, 'Remove attachment dialog', 1);
  });
});

// ---- U98 a setup dialog -----------------------------------------------------------------------------------------------

describe('U98: changing a decision rule (Setup → System and modules)', () => {
  it('every field of the change dialog', async () => {
    const t = (en: string, et: string) => ({ en, et });
    const raw = systemAnswer({ country: 'EE', ee: 11, eu: 1 });
    const answer = {
      ...raw,
      company: {
        ...raw.company!,
        rules: [
          {
            slot: 'toy.discount',
            module: 'toy.pricing',
            title: t('Customer discount', 'Kliendi allahindlus'),
            description: t('The discount a quote gives the customer.', 'Allahindlus, mille pakkumine kliendile annab.'),
            provider: 'toy.flat-five',
            bindingVersion: 1,
            providerMissing: false,
            providers: [
              { name: 'toy.loyalty', module: 'toy.loyalty', title: t('Loyalty discount', 'Püsikliendi allahindlus'), description: t('The loyalty percent.', 'Püsikliendi protsent.') },
              { name: 'toy.flat-five', module: 'toy.flat', title: t('Flat 5 %', 'Kindel 5 %'), description: t('Always 5 percent.', 'Alati 5 protsenti.') },
            ],
          },
        ],
      },
    } as unknown as SystemModules;
    const client = Object.assign(fakeClient(), { getSystemModules: vi.fn<SystemClient['getSystemModules']>(async () => answer) });
    const scopes = ['setup.admin', 'customer.write'];
    auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes, accessToken: 'dev:admin@dev' };
    session.value = {
      client,
      catalog: reportsSession(reportsClient()).catalog,
      views: [],
      companies: [DEMO],
      company: DEMO,
      switchCompany: () => {},
      commandLabel: (name) => name,
      userScopes: scopes,
      permitted: () => true,
      operationPermitted: () => true,
    };
    renderIn(
      <MemoryRouter initialEntries={['/setup/system']}>
        <Routes>
          <Route path="/setup/system" element={<SystemModulesPage />} />
        </Routes>
      </MemoryRouter>,
    );
    const rules = await screen.findByRole('table', { name: 'Decision rules' });
    fireEvent.click(within(rules).getByRole('button', { name: 'Change' }));
    const dialog = await screen.findByRole('dialog');

    expect(missing(within(dialog).getByDisplayValue('toy.discount')), 'the slot').toBeNull();
    expectIgnored(dialog, 'the decision rule dialog', 2);
  });
});

// ---- U99 the VAT period page ------------------------------------------------------------------------------------------

describe('U99: the VAT period page', () => {
  it('its fields, the warning confirmation checkbox included', async () => {
    const client = vatClient(KMD_NOV_IDENTIFIER_MISSING_JSON);
    auth.user = vatUser(FILER_SCOPES);
    session.value = vatSession(client, FILER_SCOPES, []);
    const { container } = renderVat(['/vat-returns/KMD/2026-11-01']);
    await screen.findByRole('table', { name: 'Boxes' });

    expect(missing(screen.getByRole('checkbox', { name: 'File without these parties in the annex' })), 'the confirmation checkbox').toBeNull();
    expectIgnored(container, 'VAT period page', 2);
  });
});

// ---- U100 every field in the sources ---------------------------------------------------------------------------------

describe('U100: every field element in the web sources spreads the shared ignore set', () => {
  const src = resolve(process.cwd(), 'src');
  const sources = (dir: string): string[] =>
    readdirSync(dir).flatMap((entry) => {
      const path = join(dir, entry);
      if (statSync(path).isDirectory()) return sources(path);
      return /\.tsx$/.test(entry) && !/\.test\.tsx$/.test(entry) ? [path] : [];
    });

  /** The opening tag that starts at `start`: up to the first `>` outside JSX braces. */
  function openingTag(text: string, start: number): string {
    let depth = 0;
    for (let i = start; i < text.length; i++) {
      const c = text[i];
      if (c === '{') depth++;
      else if (c === '}') depth--;
      else if (c === '>' && depth === 0) return text.slice(start, i + 1);
    }
    return text.slice(start);
  }

  it('each <input>, <select> and <textarea> spreads NO_AUTOFILL (directly or through an object built from it), or is a file or hidden input', () => {
    const offenders: string[] = [];
    let checked = 0;
    for (const path of sources(src)) {
      const text = readFileSync(path, 'utf-8');
      // Objects in the same file that carry the set, e.g. `const common = { ..., ...NO_AUTOFILL }`.
      const carriers = [...text.matchAll(/const (\w+)\s*=\s*\{[^;]*?\.\.\.NO_AUTOFILL\b/gs)].map((m) => m[1]);
      for (const match of text.matchAll(/<(input|select|textarea)\b/g)) {
        const tag = openingTag(text, match.index);
        checked++;
        if (/\{\.\.\.NO_AUTOFILL\}/.test(tag)) continue;
        if (carriers.some((name) => new RegExp(`\\{\\.\\.\\.${name}\\}`).test(tag))) continue;
        if (/\btype="(file|hidden)"/.test(tag)) continue;
        const line = text.slice(0, match.index).split('\n').length;
        offenders.push(`${relative(src, path).replaceAll('\\', '/')}:${line} <${match[1]}>`);
      }
    }
    expect(checked, 'precondition: the scan found field elements').toBeGreaterThan(20);
    expect(offenders).toEqual([]);
  });
});
