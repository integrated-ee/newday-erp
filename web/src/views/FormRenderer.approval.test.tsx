import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { HttpApiClient } from '../api/http';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// #812 on the generic form and the invoice forms: when a policy rule holds a person's command for approval, the execute
// answer has `committed` false, the proposal and `policy.approvalId` (docs/specs/slice-4/policy-engine.md decision 5,
// PE57). The form must say "Waiting for approval" with a link to the approval, and must not act as if the record existed:
// no "Done", no `onDone` (the prop is "called after a committed execute"), no landing on the proposed record (spec
// ui-polish U50), and what the person entered stays in the form.
//
// The answers go through the real HttpApiClient and adapter (a stubbed fetch, the real contracts/ui-metadata.json), so
// the tests do not presume how CommandResult represents a held command. Each held case has a committed control on the
// same form that lands on the record, so "did not land" is not vacuous.
//
// The link "to the approval": approvals are listed in the home page's queue (`/#queue`, the key figure "Waiting for
// approval" links there; GET /queue items have the approval id as their id, PE58). A link counts when it goes to that
// queue or names the approval id.

const COMPANY = '0d000000-0000-4000-8000-0000000000c1';
const APPROVAL = '5a1e0000-0000-4000-8000-000000000812';

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));
const records = catalog.records ?? [];

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

interface WireEvent {
  stream: string;
  type: string;
  data: Record<string, unknown>;
}

/** The proposal (or the commit) of one command: its events and numbers, as the server's step carries them. */
interface Proposal {
  events: WireEvent[];
  numbers?: { series: string; sequence: number; value: string }[];
}

type Outcome = 'held' | 'committed';

function answer(name: string, commandId: string, proposal: Proposal, outcome: Outcome) {
  return {
    planId: '9a000000-0000-4000-8000-000000000812',
    mode: 'execute',
    committed: outcome === 'committed',
    duplicate: false,
    succeeded: true,
    steps: [{ command: name, commandId, succeeded: true, events: proposal.events, journalEntries: [], numbers: proposal.numbers ?? [], errors: [], records: [], warnings: [] }],
    errors: [],
    warnings: [],
    policy:
      outcome === 'held'
        ? { level: 'approval-required', rule: 'hold-for-review', policyVersion: 2, consequenceClass: false, approvalId: APPROVAL, noticeId: null, followUp: null }
        : null,
  };
}

/**
 * A client whose execute is the real HttpApiClient against a stubbed server: GET /contracts answers the real metadata,
 * POST /commands/{name} answers `outcome` with the proposal. Simulate and reads stay the fake client's.
 */
function serverClient(proposal: Proposal, outcome: Outcome) {
  const executed: { name: string; body: Record<string, unknown> }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    const path = new URL(url, 'http://localhost').pathname;
    if ((init.method ?? 'GET') === 'GET' && path === '/api/contracts') return new Response(uiMetadataText, { status: 200, headers: { 'Content-Type': 'application/json' } });
    const route = /^\/api\/commands\/([^/]+)$/.exec(path);
    if (init.method === 'POST' && route) {
      const name = decodeURIComponent(route[1]!);
      const body = JSON.parse(String(init.body)) as Record<string, unknown>;
      executed.push({ name, body });
      return new Response(JSON.stringify(answer(name, String(body['commandId']), proposal, outcome)), { status: 200, headers: { 'Content-Type': 'application/json' } });
    }
    return new Response(JSON.stringify({ code: 'test.unexpected', message: `${init.method ?? 'GET'} ${path}` }), { status: 500, headers: { 'Content-Type': 'application/json' } });
  });
  const http = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'dev:admin@dev', fetch: fetch as unknown as typeof globalThis.fetch });
  const client = fakeClient();
  client.execute.mockImplementation((name, payload, companyId) => http.execute(name, payload, companyId));
  return { client, executed };
}

type Client = ReturnType<typeof fakeClient>;

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { command: CommandMeta; client: Client }, locale: Locale = 'en') {
  const onDone = vi.fn();
  const onLanding = vi.fn();
  const utils = renderIn(
    <MemoryRouter initialEntries={['/commands/x']}>
      <FormRenderer companyId={COMPANY} width={1280} currency="EUR" simulateDelay={0} records={records} onDone={onDone} onLanding={onLanding} {...props} />
    </MemoryRouter>,
    locale,
  );
  return { ...utils, onDone, onLanding };
}

/** The links that lead to the approval: the home page's queue, or any link naming the approval id. */
function approvalLinks(approvalId = APPROVAL): HTMLElement[] {
  return screen.queryAllByRole('link').filter((link) => {
    const href = link.getAttribute('href') ?? '';
    const url = new URL(href, 'http://localhost/');
    return href.includes(approvalId) || (url.origin === 'http://localhost' && url.pathname === '/' && url.hash.startsWith('#queue'));
  });
}

const textbox = (name: RegExp) => screen.getByRole('textbox', { name });

// --- the generic form ------------------------------------------------------------------------------------------------

const currencyCreated: Proposal = { events: [{ stream: `finance.currency/${COMPANY}:USD`, type: 'currency.created', data: { code: 'USD', name: 'US dollar', decimals: 2 } }] };

async function createUsd(user: ReturnType<typeof renderIn>['user'], label = 'Create currency', code = /^Code/, name = /^Name/) {
  await user.type(textbox(code), 'USD');
  await user.type(textbox(name), 'US dollar');
  await user.click(screen.getByRole('button', { name: label }));
}

describe('#812 the generic form (currency.create)', () => {
  it('control: committed, the form lands on the new currency', async () => {
    const { client, executed } = serverClient(currencyCreated, 'committed');
    const { user, onLanding } = renderForm({ command: command('currency.create'), client });

    await createUsd(user);

    await waitFor(() => expect(onLanding).toHaveBeenCalledWith(expect.objectContaining({ path: '/records/currency/USD' })));
    expect(executed.map((e) => e.name)).toEqual(['currency.create']);
  });

  it('held for approval: says "Waiting for approval" with a link to the approval, and nothing as if it was done', async () => {
    const { client, executed } = serverClient(currencyCreated, 'held');
    const { user, onDone, onLanding } = renderForm({ command: command('currency.create'), client });

    await createUsd(user);

    expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length, 'a link to the approval (the queue, or naming the approval id)').toBeGreaterThan(0);
    expect(executed).toHaveLength(1);
    expect(screen.queryByText('Done'), 'nothing is done yet').not.toBeInTheDocument();
    expect(onDone, 'onDone is for a committed execute').not.toHaveBeenCalled();
    expect(onLanding, 'USD does not exist: the form must not land on it').not.toHaveBeenCalled();
  });

  it('held for approval: the form keeps what was entered', async () => {
    const { client } = serverClient(currencyCreated, 'held');
    const { user } = renderForm({ command: command('currency.create'), client });

    await createUsd(user);
    await screen.findAllByText(/Waiting for approval/);

    expect(textbox(/^Code/)).toHaveValue('USD');
    expect(textbox(/^Name/)).toHaveValue('US dollar');
  });

  it('held for approval, in Estonian: says it waits for approval, not "Tehtud"', async () => {
    const { client } = serverClient(currencyCreated, 'held');
    const { user, onLanding } = renderForm({ command: command('currency.create'), client }, 'et');

    await createUsd(user, 'Loo valuuta', /^Kood/, /^Nimi/);

    expect((await screen.findAllByText(/Ootab (kinnitamist|heakskiitu)/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length).toBeGreaterThan(0);
    expect(screen.queryByText('Tehtud')).not.toBeInTheDocument();
    expect(screen.queryByText(/Waiting for approval/), 'no English on the Estonian screen').not.toBeInTheDocument();
    expect(onLanding).not.toHaveBeenCalled();
  });
});

// --- the invoice pages -----------------------------------------------------------------------------------------------

/** The designed sales invoice's layout (as the other real-contract form tests use it). */
const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }] },
    { id: 'lines', columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: { 'lines[].unitPrice': { currencyField: 'currency' } },
};

const invoiceValues = {
  customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
  postingDate: '2026-11-05',
  currency: 'EUR',
  lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES', taxCategory: 'STANDARD' }],
};

const invoicePosted: Proposal = {
  events: [{ stream: `sales.invoice/${COMPANY}:SI-1`, type: 'sales.invoice-posted', data: { number: 'SI-1', net: 300.0, tax: 72.0, total: 372.0 } }],
  numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }],
};

describe('#812 the sales invoice form', () => {
  it('control: committed, posting lands on SI-1', async () => {
    const { client } = serverClient(invoicePosted, 'committed');
    const { user, onLanding } = renderForm({ command: command('sales.post-invoice'), view: invoiceView, initialValues: invoiceValues, client });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    await waitFor(() => expect(onLanding).toHaveBeenCalledWith(expect.objectContaining({ path: '/records/sales-invoice/SI-1' })));
  });

  it('held for approval: waits with a link to the approval; no landing on SI-1, no onDone, the lines stay', async () => {
    const { client, executed } = serverClient(invoicePosted, 'held');
    const { user, onDone, onLanding } = renderForm({ command: command('sales.post-invoice'), view: invoiceView, initialValues: invoiceValues, client });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length).toBeGreaterThan(0);
    expect(executed.map((e) => e.name)).toEqual(['sales.post-invoice']);
    expect(onLanding, 'SI-1 was not posted: the page must not go to it').not.toHaveBeenCalled();
    expect(onDone).not.toHaveBeenCalled();
    expect(screen.queryByText('Done')).not.toBeInTheDocument();
    expect(screen.getAllByLabelText(/^Description/)[0]).toHaveValue('Consulting');
  });
});

describe('#812 an invoice record action: Credit (sales.post-credit-memo from SI-1)', () => {
  const creditPosted: Proposal = {
    events: [
      { stream: `sales.credit-memo/${COMPANY}:SC-1`, type: 'sales.credit-memo-posted', data: { number: 'SC-1', invoiceNo: 'SI-1' } },
      { stream: `sales.invoice/${COMPANY}:SI-1`, type: 'sales.invoice-credited', data: { number: 'SI-1', creditMemoNo: 'SC-1' } },
    ],
    numbers: [{ series: 'SC', sequence: 1, value: 'SC-1' }],
  };
  const credit = () => command('sales.post-credit-memo');
  const props = () => ({
    command: credit(),
    // The credit memo needs a reason (requiresReason, reasonField `reason`).
    initialValues: { invoiceNo: { id: 'SI-1', label: 'SI-1' }, postingDate: '2026-11-20', reason: 'The customer returned the goods.' },
    lockedFields: ['invoiceNo'],
    landingOrigin: { entity: 'sales-invoice', id: 'SI-1' },
  });

  it('control: committed, the credit memo lands on a record', async () => {
    const { client } = serverClient(creditPosted, 'committed');
    const { user, onLanding } = renderForm({ ...props(), client });

    await user.click(screen.getByRole('button', { name: credit().label.en }));

    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
  });

  it('held for approval: waits with a link to the approval; lands nowhere and calls no onDone', async () => {
    const { client } = serverClient(creditPosted, 'held');
    const { user, onDone, onLanding } = renderForm({ ...props(), client });

    await user.click(screen.getByRole('button', { name: credit().label.en }));

    expect((await screen.findAllByText(/Waiting for approval/)).length).toBeGreaterThan(0);
    expect(approvalLinks().length).toBeGreaterThan(0);
    expect(onLanding).not.toHaveBeenCalled();
    expect(onDone).not.toHaveBeenCalled();
  });
});
