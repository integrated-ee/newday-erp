import { act, screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, Link, Outlet, RouterProvider, useLocation } from 'react-router';
import { serializeCommand } from '../api/serialize';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { CommandResult, ContractCatalog, RecordData, TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { fakeClient, refused, result } from '../test/fixtures';
import { DRAFT_ID, draftCatalog, draftInvoiceView, draftLine, draftListView, draftRecordData, ENTITY, POST, SAVE } from '../test/invoiceDraftFixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { RecordActionPage, ViewPage } from './pages';
import type { Session } from './session';

// docs/specs/sales-invoice-drafts.md section 6, DR70–DR79 and DR81–DR83 (#350), on the pages a person uses: the invoice
// form of the sidebar and Ctrl+K (ViewPage) and Open in the invoice form of a draft's record (RecordActionPage).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const company: Company = { id: 'c1', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };
const TODAY = '2026-12-22';
const customers: LookupOption[] = [{ id: 'cust-1', label: 'Test Customer One', detail: '10000001' }];
const NEW_ID = '00000000-0000-4000-8000-0000003500aa';
const plain = draftCatalog();
const withCustom = draftCatalog({ custom: true });

type Client = ReturnType<typeof fakeClient>;

const savedDraft = (id = NEW_ID): CommandResult =>
  result({ status: 'committed', events: [{ type: 'sales.invoice-draft-saved', stream: `sales.invoice-draft/c1:${id}`, data: { draftId: id } }] });

const postedInvoice = (): CommandResult =>
  result({
    status: 'committed',
    events: [
      { type: 'sales.invoice-posted', stream: 'sales.invoice/c1:SI-1', data: { no: 'SI-1' } },
      { type: 'sales.invoice-draft-posted', stream: `sales.invoice-draft/c1:${DRAFT_ID}`, data: { draftId: DRAFT_ID, invoiceNo: 'SI-1' } },
    ],
    numbers: [{ series: 'SI', number: 'SI-1', preview: false }],
    journalLines: [{ account: '1200', accountName: 'Receivables', description: 'SI-1', debit: '434.00', credit: '0.00', currency: 'EUR' }],
  });

function Shell() {
  const location = useLocation();
  return (
    <>
      <nav>
        <Link to="/elsewhere">Customers</Link>
      </nav>
      <output aria-label="Location">{location.pathname}</output>
      <Outlet />
    </>
  );
}

interface Given {
  path?: string;
  record?: RecordData;
  catalog?: ContractCatalog;
  permitted?: (name: string) => boolean;
  locale?: 'en' | 'et';
}

function open({ path = '/views/sales.invoice', record, catalog = plain, permitted = () => true, locale = 'en' }: Given = {}) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => (entity === 'customer' ? customers.filter((o) => o.label.toLowerCase().includes(text.toLowerCase())) : []));
  client.getRecord.mockResolvedValue(record ?? null);
  client.execute.mockImplementation(async (command) => (command === SAVE ? savedDraft(record?.entity === ENTITY ? DRAFT_ID : NEW_ID) : postedInvoice()));
  auth.user = { id: 'u1', name: 'Dev', email: 'dev@dev', tenant: 'dev', scopes: ['sales.post'], accessToken: 'dev:dev@dev' };
  session.value = {
    client,
    catalog,
    views: [draftInvoiceView, draftListView],
    companies: [company],
    company,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label.en ?? name,
    userScopes: ['sales.post'],
    permitted,
  };
  const router = createMemoryRouter(
    [
      {
        element: <Shell />,
        children: [
          { path: '/views/:id', element: <ViewPage /> },
          { path: '/elsewhere', element: <p>Elsewhere page</p> },
          { path: '/records/:entity/:id/do/:command', element: <RecordActionPage /> },
          { path: '/records/:entity/:id', element: <p>Record page</p> },
        ],
      },
    ],
    { initialEntries: [path] },
  );
  return { client, router, catalog, ...renderIn(<RouterProvider router={router} />, locale) };
}

const openDraft = (record = draftRecordData(), more: Given = {}) => open({ path: `/records/${ENTITY}/${DRAFT_ID}/do/${POST}`, record, ...more });

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 50)));
const nth = (label: RegExp, n = 0) => screen.getAllByLabelText(label)[n]!;
const save = () => screen.findByRole('button', { name: 'Save draft' });
const off = (button: HTMLElement) => button.hasAttribute('disabled') || button.getAttribute('aria-disabled') === 'true';
const postButton = () => screen.getByRole('button', { name: 'Post sales invoice' });

/** What went over the wire for the n-th execute of a command. */
function sent(client: Client, command: string, catalog: ContractCatalog = plain, n = 0): Record<string, unknown> {
  const call = client.execute.mock.calls.filter(([name]) => name === command)[n];
  expect(call, `${command} must be sent`).toBeDefined();
  return JSON.parse(serializeCommand(catalog.commands.find((c) => c.name === command)!, call![1])) as Record<string, unknown>;
}

const lines = (body: Record<string, unknown>) => body['lines'] as Record<string, unknown>[];

type User = ReturnType<typeof open>['user'];

async function pickCustomer(user: User) {
  await user.type(await screen.findByRole('combobox', { name: /^Customer/ }), 'Test Customer One');
  await user.click(await screen.findByRole('option', { name: /Test Customer One/ }));
}

async function typeDescription(user: User, text = 'Consulting') {
  if (screen.queryAllByLabelText(/^Description/).length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
  await user.type(nth(/^Description/), text);
  await user.tab();
}

async function landedOnDraft(router: ReturnType<typeof open>['router'], id: string) {
  await waitFor(() => expect(router.state.location.pathname).toBe(`/records/${ENTITY}/${id}`));
  expect((router.state.location.state as { notice?: unknown } | null)?.notice).toEqual({ en: 'Saved', et: 'Salvestatud' });
  expect(screen.queryByRole('alertdialog'), 'a saved form is not asked about').not.toBeInTheDocument();
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date(`${TODAY}T10:00:00Z`));
});
afterEach(() => vi.useRealTimers());

describe('saving a new draft', () => {
  it('DR70: a half-filled invoice is saved without the posting date nobody entered, and the page is the draft', async () => {
    const { user, client, router } = open();
    await pickCustomer(user);
    await typeDescription(user);
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate(TODAY, 'en'));

    await user.click(await save());

    await landedOnDraft(router, NEW_ID);
    const body = sent(client, SAVE);
    expect(body['customerId']).toBe('cust-1');
    expect(body['postingDate'] ?? null, 'today was only a default').toBeNull();
    expect(lines(body)).toHaveLength(1);
    expect(lines(body)[0]).toMatchObject({ description: 'Consulting' });
    expect(lines(body)[0]!['quantity'] ?? null).toBeNull();
    expect(body['draftId'] ?? null).toBeNull();
    expect(body['draftVersion'] ?? null).toBeNull();
    expect(client.execute.mock.calls.map(([name]) => name), 'nothing is posted').toEqual([SAVE]);
  });

  it('DR71: a posting date the person typed is saved', async () => {
    const { user, client } = open();
    await pickCustomer(user);
    const date = screen.getByLabelText(/^Posting date/);
    await user.clear(date);
    await user.type(date, formatDate('2026-12-31', 'en'));
    await user.tab();
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    expect(sent(client, SAVE)['postingDate']).toBe('2026-12-31');
  });

  it('DR73a: today typed over the default counts as entered', async () => {
    const { user, client } = open();
    await pickCustomer(user);
    const date = screen.getByLabelText(/^Posting date/);
    await user.clear(date);
    await user.type(date, formatDate(TODAY, 'en'));
    await user.tab();
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    expect(sent(client, SAVE)['postingDate']).toBe(TODAY);
  });

  it('DR83: a new form shows the base currency and saves it', async () => {
    const { user, client } = open();
    await pickCustomer(user);
    expect(screen.getByLabelText(/^Currency/)).toHaveValue('EUR');
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    expect(sent(client, SAVE)['currency']).toBe('EUR');
  });

  it('DR77: without a customer only Customer is marked, and nothing is sent', async () => {
    const { user, client } = open();
    await screen.findByRole('combobox', { name: /^Customer/ });
    await typeDescription(user);

    await user.click(await save());

    await waitFor(() => expect(screen.getByRole('combobox', { name: /^Customer/ })).toHaveAttribute('aria-invalid', 'true'));
    await settle();
    expect(client.execute).not.toHaveBeenCalled();
    for (const field of [screen.getByLabelText(/^Posting date/), nth(/^Quantity/), nth(/^Unit price/), nth(/^Product posting group/)]) {
      expect(field, `${field.getAttribute('aria-label') ?? field.id} may stay empty in a draft`).not.toHaveAttribute('aria-invalid', 'true');
    }
  });

  it('unreadable input stops the save as it stops a posting', async () => {
    const { user, client } = open();
    await pickCustomer(user);
    await typeDescription(user);
    await user.type(nth(/^Quantity/), 'three');
    await user.tab();

    await user.click(await save());

    await settle();
    expect(client.execute).not.toHaveBeenCalled();
    expect(nth(/^Quantity/)).toHaveAttribute('aria-invalid', 'true');
    expect(nth(/^Quantity/)).toHaveValue('three');
  });

  it('Estonian: Salvesta mustand', async () => {
    open({ locale: 'et' });
    expect(await screen.findByRole('button', { name: 'Salvesta mustand' })).toBeInTheDocument();
  });
});

describe('unsaved input and a server that does not answer', () => {
  it('input not yet saved is asked about on leaving; after the save it is not', async () => {
    const { user, router } = open();
    await pickCustomer(user);
    await typeDescription(user);
    await user.click(screen.getByRole('link', { name: 'Customers' }));
    const dialog = await screen.findByRole('alertdialog', { name: /Leave without posting\?/ });
    await user.click(within(dialog).getByRole('button', { name: 'Stay' }));

    await user.click(await save());
    await landedOnDraft(router, NEW_ID);
    await user.click(screen.getByRole('link', { name: 'Customers' }));
    expect(await screen.findByText('Elsewhere page')).toBeInTheDocument();
  });

  it('no answer: the input stays, an error shows, and a second try is the same command (DR16)', async () => {
    const { user, client, router } = open();
    client.execute.mockRejectedValueOnce(new TypeError('Failed to fetch'));
    await pickCustomer(user);
    await typeDescription(user);

    await user.click(await save());

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/views/sales.invoice');
    expect(nth(/^Description/)).toHaveValue('Consulting');
    await user.click(await save());
    await landedOnDraft(router, NEW_ID);
    expect(sent(client, SAVE, plain, 1)['commandId'], 'a lost answer must not make two drafts').toBe(sent(client, SAVE)['commandId']);
  });

  it('DR74: the save has a command id of its own, not the posting\'s', async () => {
    const { user, client } = open();
    const error: TypedError = { code: 'customer.not-found', message: 'The customer does not exist.', field: 'customerId', rule: 'customer-exists', suggestion: null };
    client.execute.mockResolvedValue(refused(error));
    await pickCustomer(user);
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await settle();
    await user.click(postButton());
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    expect(sent(client, POST)['commandId']).not.toBe(sent(client, SAVE)['commandId']);
  });
});

describe('opening a draft in the invoice form', () => {
  it('DR72: holds the content and today\'s posting date, and shows no errors yet', async () => {
    openDraft(draftRecordData({ lines: [draftLine('Consulting', null, '100.00')], reference: 'PO 7' }));

    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    expect(screen.getByRole('combobox', { name: /^Customer/ })).toHaveValue('Test Customer One');
    expect(nth(/^Unit price/)).toHaveValue('100.00');
    expect(nth(/^Quantity/)).toHaveValue('');
    expect(screen.getByLabelText(/^Reference/)).toHaveValue('PO 7');
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate(TODAY, 'en'));
    await settle();
    expect(document.querySelectorAll('[aria-invalid="true"]')).toHaveLength(0);
    expect(screen.queryByLabelText(/^Draft/), 'the draft id and version are never shown').not.toBeInTheDocument();
  });

  it('DR73: a saved posting date is kept', async () => {
    openDraft(draftRecordData({ postingDate: '2026-12-31' }));
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-12-31', 'en'));
  });

  it('DR74: Save draft is off until something changes, then sends the draft and its version', async () => {
    const { user, client, router } = openDraft(draftRecordData({}, 3));
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    expect(off(await save()), 'nothing has changed').toBe(true);

    await user.clear(nth(/^Quantity/));
    await user.type(nth(/^Quantity/), '4');
    await user.tab();
    await waitFor(async () => expect(off(await save())).toBe(false));
    await user.click(await save());

    await landedOnDraft(router, DRAFT_ID);
    const body = sent(client, SAVE);
    expect(body).toMatchObject({ draftId: DRAFT_ID, draftVersion: 3, customerId: 'cust-1' });
    expect(lines(body).map((l) => [l['description'], Number(l['quantity'])])).toEqual([['Consulting', 4], ['Travel', 1]]);
    expect(body['postingDate'] ?? null).toBeNull();
    expect(body['commandId']).not.toBe(DRAFT_ID);
  });

  it('DR74a: a save that changed nothing on the server still lands on the draft', async () => {
    const { user, client, router } = openDraft();
    client.execute.mockResolvedValue(result({ status: 'committed', events: [] }));
    await waitFor(() => expect(nth(/^Quantity/)).toHaveValue('3'));
    await user.clear(nth(/^Quantity/));
    await user.type(nth(/^Quantity/), '3.00');
    await user.tab();
    await waitFor(async () => expect(off(await save())).toBe(false));
    await user.click(await save());
    await landedOnDraft(router, DRAFT_ID);
  });

  it('DR75: Post sends the draft and its version and lands on the invoice', async () => {
    const { user, client, router } = openDraft();
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    await user.click(postButton());
    await waitFor(() => expect(router.state.location.pathname).toBe('/records/sales-invoice/SI-1'));
    expect(client.execute.mock.calls.map(([name]) => name)).toEqual([POST]);
    expect(sent(client, POST)).toMatchObject({ draftId: DRAFT_ID, draftVersion: 1, customerId: 'cust-1', postingDate: TODAY });
  });

  it.each([
    ['saves', SAVE],
    ['posts', POST],
  ])('DR76: when somebody else saved first, the one who %s sees the conflict and keeps the input', async (_what, command) => {
    const { user, client, router } = openDraft();
    const conflict: TypedError = {
      code: 'sales.invoice-draft-version-conflict',
      message: 'The draft is at version 2; reload it and try again.',
      field: 'draftVersion',
      rule: 'draft-version-current',
      args: { version: '2' },
      suggestion: null,
    };
    client.execute.mockResolvedValue(refused(conflict));
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    await user.clear(nth(/^Quantity/));
    await user.type(nth(/^Quantity/), '4');
    await user.tab();

    await user.click(command === SAVE ? await save() : postButton());

    expect(await screen.findByText(/The draft is at version 2; reload it and try again\./)).toBeVisible();
    expect(nth(/^Quantity/)).toHaveValue('4');
    expect(router.state.location.pathname).toBe(`/records/${ENTITY}/${DRAFT_ID}/do/${POST}`);
  });

  it('DR83: a draft without a currency shows none and sends none, posted or saved', async () => {
    const { user, client } = openDraft();
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    expect(screen.getByLabelText(/^Currency/)).toHaveValue('');
    await user.type(screen.getByLabelText(/^Reference/), 'PO 7');
    await user.tab();
    client.execute.mockResolvedValue(refused({ code: 'customer.blocked', message: 'The customer is blocked.', field: 'customerId', rule: 'customer-open', suggestion: null }));
    await user.click(postButton());
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await settle();
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    expect(sent(client, POST)['currency'] ?? null).toBeNull();
    expect(sent(client, SAVE)['currency'] ?? null).toBeNull();
  });

  it('DR81: custom values and line dimensions go with the posting', async () => {
    const record = draftRecordData({ custom: { region: 'north' }, lines: [draftLine('Consulting', '3', '100.00', { dimensions: [{ dimension: 'DEPARTMENT', value: 'SALES' }] })] });
    const { user, client } = openDraft(record, { catalog: withCustom });
    await waitFor(() => expect(screen.getByLabelText(/^Region/)).toHaveValue('north'));
    await user.click(postButton());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    const body = sent(client, POST, withCustom);
    expect(body['custom']).toEqual({ region: 'north' });
    expect(lines(body)[0]!['dimensions']).toEqual([{ dimension: 'DEPARTMENT', value: 'SALES' }]);
  });

  it('DR82: a custom field emptied in the form is cleared, one that was empty all along is left out', async () => {
    const { user, client } = openDraft(draftRecordData({ custom: { note: 'call first' } }), { catalog: withCustom });
    await waitFor(() => expect(screen.getByLabelText(/^Note/)).toHaveValue('call first'));
    await user.clear(screen.getByLabelText(/^Note/));
    await user.tab();
    await user.click(await save());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    expect(sent(client, SAVE, withCustom)['custom']).toEqual({ note: null });
  });
});

describe('DR78: from a quote through a draft to the posting', () => {
  const QUOTE = '00000000-0000-4000-8000-0000003500e1';
  const quote: RecordData = {
    id: QUOTE,
    entity: 'sales-quote',
    stream: `sales.quote/c1:${QUOTE}`,
    version: 3,
    values: {
      id: QUOTE,
      number: 'SQ-1',
      title: 'SQ-1',
      status: 'accepted',
      customer: { id: 'cust-1', label: 'Test Customer One' },
      currency: 'EUR',
      reference: 'RFQ-7',
      notInvoiceable: null,
      lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
    },
  };

  it('Save draft on Create invoice keeps the quote', async () => {
    const { user, client, router } = open({ path: `/records/sales-quote/${QUOTE}/do/${POST}`, record: quote });
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    await user.click(await save());
    await landedOnDraft(router, NEW_ID);
    expect(sent(client, SAVE)).toMatchObject({ quoteId: QUOTE, customerId: 'cust-1', reference: 'RFQ-7' });
  });

  it('the draft opened and posted names the quote', async () => {
    const { user, client } = openDraft(draftRecordData({ quoteId: QUOTE }));
    await waitFor(() => expect(nth(/^Description/)).toHaveValue('Consulting'));
    await user.click(postButton());
    await waitFor(() => expect(client.execute).toHaveBeenCalled());
    expect(sent(client, POST)).toMatchObject({ quoteId: QUOTE, draftId: DRAFT_ID });
  });
});

describe('DR79: without the draft command', () => {
  it('a session that may not save drafts has no button, and still gets the designed form', async () => {
    open({ permitted: (name) => name !== SAVE });
    expect(await screen.findByRole('heading', { level: 1, name: 'New sales invoice' })).toBeInTheDocument();
    expect(await screen.findByText('Invoice lines'), 'the designed section, not the generated form').toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save draft' })).not.toBeInTheDocument();
    expect(postButton()).toBeInTheDocument();
  });

  it('the control: the same session with the command has the button', async () => {
    open();
    expect(await save()).toBeInTheDocument();
    expect(screen.getByText('Invoice lines')).toBeInTheDocument();
  });
});
