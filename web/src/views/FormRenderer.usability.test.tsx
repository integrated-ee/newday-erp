import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, FieldMeta, Locale } from '../contracts/types';
import { formatDate } from '../format/date';
import { customerCreate, describedByText, fakeClient, refused, result, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/form-usability.md, the form itself:
//   F18–F20, F22  invoice header defaults and simulated dates (#238)
//   F24–F27       invoice lines from the keyboard, line amount (#239)
//   F29, F30      cursor in the first field; every required field marked at once (#240)

type Client = ReturnType<typeof fakeClient>;

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const realCatalog = adaptCatalog(parseJsonExact(uiMetadataText));
const realInvoice = realCatalog.commands.find((c) => c.name === 'sales.post-invoice')!;

/** The shipped invoice form's layout (header, lines) with the #238 default. */
const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  defaults: { postingDate: '$today' },
  sections: [
    {
      id: 'header',
      columns: 3,
      fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }, { field: 'documentDate' }, { field: 'dueDate' }, { field: 'supplyDate' }, { field: 'reference' }],
    },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: { 'lines[].unitPrice': { currencyField: 'currency' } },
};

const options: Record<string, LookupOption[]> = {
  customer: [{ id: 'cust-1', label: 'Põhja Puit OÜ', detail: '10293847' }],
  'product-posting-group': [
    { id: 'SERVICES', label: 'SERVICES', detail: 'Teenused' },
    { id: 'GOODS', label: 'GOODS', detail: 'Kaubad' },
  ],
  'tax-category': [
    { id: 'STANDARD', label: 'STANDARD', detail: 'Standardmäär' },
    { id: 'ZERO', label: 'ZERO', detail: 'Maksumäär 0%' },
  ],
};

function lookupClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) =>
    (options[entity] ?? []).filter((o) => `${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())),
  );
  return client;
}

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { command: CommandMeta; client?: Client }, locale: Locale = 'en') {
  const client = props.client ?? lookupClient();
  const utils = renderIn(<FormRenderer companyId="co-1" width={1440} currency="EUR" simulateDelay={0} {...props} client={client} />, locale);
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));
const nth = (label: RegExp, n: number) => screen.getAllByLabelText(label)[n]!;
const lineCount = () => screen.getAllByLabelText(/^Description/).length;

afterEach(() => vi.useRealTimers());

// --- F29: the cursor starts in the first editable field ------------------------------------

describe('F29: the cursor starts in the first editable field (#240)', () => {
  it('New customer: the cursor is in Name', async () => {
    renderForm({ command: customerCreate });
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveFocus());
  });

  it('New sales invoice: the cursor is in Customer, even with the posting date defaulted', async () => {
    renderForm({ command: realInvoice, view: invoiceView });
    await waitFor(() => expect(screen.getByRole('combobox', { name: /^Customer/ })).toHaveFocus());
  });

  it('Ctrl+Enter works at once, without clicking into the form first', async () => {
    // [SCENARIO] Before: the focus was on the page and Ctrl+Enter did nothing until a field was clicked.
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'contract.invalid-payload', message: 'postingGroup is required.', field: 'postingGroup', rule: 'required' }));
    const { user } = renderForm({ command: customerCreate, client });
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveFocus());
    await user.keyboard('{Control>}{Enter}{/Control}');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
  });
});

// --- F30: every required field at once -----------------------------------------------------

describe('F30: on submit every empty required field is marked at once (#240)', () => {
  it('New customer: Name and Posting group are both "Required."; the cursor goes to Name; the command is still sent', async () => {
    // [SCENARIO] The server refuses the missing posting group first (schema) and says nothing of the name
    // (domain rule, never reached). Before: one mark per attempt.
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'contract.invalid-payload', message: 'postingGroup is required.', field: 'postingGroup', rule: 'required' }));
    const { user } = renderForm({ command: customerCreate, client });

    await user.click(screen.getByRole('button', { name: 'Create customer' }));

    await waitFor(() => expect(client.execute, 'the server stays the judge: the command is still sent').toHaveBeenCalledTimes(1));
    const name = screen.getByRole('textbox', { name: /^Name/ });
    const group = screen.getByRole('combobox', { name: /^Posting group/ });
    await waitFor(() => expect(name, 'Name is required too, although the server did not say so yet').toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(name)).toContain('Required.');
    expect(group).toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(group)).toContain('Required.');
    expect(screen.getByRole('textbox', { name: /^Registration number/ }), 'optional fields are never marked').not.toHaveAttribute('aria-invalid', 'true');
    await waitFor(() => expect(name, 'the cursor goes to the first in form order').toHaveFocus());
  });

  it('An empty invoice: Customer, Posting date and every required cell of the line are marked at once, cursor in Customer', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'contract.invalid-payload', message: 'customerId is required.', field: 'customerId', rule: 'required' }));
    const { user } = renderForm({
      command: salesPostInvoice,
      client,
      initialValues: { lines: [{ description: '', quantity: '', unitPrice: '' }] },
    });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    const customer = screen.getByRole('combobox', { name: /^Customer/ });
    await waitFor(() => expect(customer).toHaveAttribute('aria-invalid', 'true'));
    for (const field of [screen.getByLabelText(/^Posting date/), nth(/^Description/, 0), nth(/^Quantity/, 0), nth(/^Unit price/, 0)]) {
      expect(field, `${field.getAttribute('aria-label') ?? field.id} must be marked`).toHaveAttribute('aria-invalid', 'true');
      expect(describedByText(field)).toContain('Required.');
    }
    expect(nth(/^VAT code/, 0), 'an optional line cell is not marked').not.toHaveAttribute('aria-invalid', 'true');
    await waitFor(() => expect(customer).toHaveFocus());
  });

  it('a server error on another field is shown too (merged, not replaced)', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'customer.vat-number-invalid', message: 'VAT number is not valid.', field: 'vatNumber', rule: 'vat-number' }));
    const { user } = renderForm({ command: customerCreate, client });
    await user.type(screen.getByRole('textbox', { name: /^VAT number/ }), 'XX1');
    await user.click(screen.getByRole('button', { name: 'Create customer' }));

    await waitFor(() => expect(screen.getByRole('textbox', { name: /^VAT number/ })).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(screen.getByRole('textbox', { name: /^VAT number/ }))).toContain('VAT number is not valid.');
    expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveAttribute('aria-invalid', 'true');
  });
});

// --- F18–F20: posting date defaults to today ----------------------------------------------

describe('F18–F20: the posting date starts as today (#238)', () => {
  it('F18: a view default "$today" fills Posting date with today', () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-10T12:00:00Z'));
    renderForm({ command: realInvoice, view: invoiceView });
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-10', 'en'));
  });

  it('F19: in the company\'s zone: 12:00 UTC on 10 Nov is already 11 Nov in Auckland', () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-10T12:00:00Z'));
    renderForm({ command: realInvoice, view: invoiceView, timeZone: 'Pacific/Auckland' });
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-11', 'en'));
  });

  it('F20: a prefilled posting date wins over the view default', () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-10T12:00:00Z'));
    renderForm({ command: realInvoice, view: invoiceView, initialValues: { postingDate: '2026-11-05' } });
    expect(screen.getByLabelText(/^Posting date/)).toHaveValue(formatDate('2026-11-05', 'en'));
  });

  it('F18: the default is sent with the command (it is a value, not a placeholder)', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date('2026-11-10T12:00:00Z'));
    const client = lookupClient();
    const { user } = renderForm({ command: realInvoice, view: invoiceView, client });
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['postingDate']).toBe('2026-11-10');
  });
});

// --- F22: due date and document date from the simulation ----------------------------------

describe('F22: the empty Document date and Due date show the simulated dates (#238)', () => {
  const date = (name: string, en: string, et: string): FieldMeta => ({ name, type: 'date', required: false, label: { en, et } });
  const withDates: CommandMeta = {
    ...salesPostInvoice,
    fields: [...salesPostInvoice.fields, date('documentDate', 'Document date', 'Dokumendi kuupäev'), date('dueDate', 'Due date', 'Maksetähtaeg')],
  };
  const complete = {
    customerId: { id: 'c-1', label: 'Põhja Puit OÜ' },
    postingDate: '2026-11-10',
    currency: 'EUR',
    lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100.00', vatCode: 'STD' }],
  };

  function simulatedDates(client: Client) {
    client.simulate.mockResolvedValue(
      result({
        status: 'simulated',
        events: [{ type: 'sales.invoice-posted', data: { documentDate: '2026-11-10', dueDate: '2026-11-24', vatDate: '2026-11-10' } }],
      }),
    );
  }

  it('shows 2026-11-24 in Due date and 2026-11-10 in Document date as placeholders', async () => {
    const client = fakeClient();
    simulatedDates(client);
    renderForm({ command: withDates, client, simulateOnOpen: true, initialValues: complete });
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();

    const due = screen.getByLabelText(/^Due date/);
    await waitFor(() => expect(due.getAttribute('placeholder') ?? '', 'the due date from the customer\'s payment terms').toContain(formatDate('2026-11-24', 'en')));
    expect(due, 'a placeholder, not a value').toHaveValue('');
    expect(screen.getByLabelText(/^Document date/).getAttribute('placeholder') ?? '').toContain(formatDate('2026-11-10', 'en'));
  });

  it('Estonian: the placeholder is 24.11.2026', async () => {
    const client = fakeClient();
    simulatedDates(client);
    renderForm({ command: withDates, client, simulateOnOpen: true, initialValues: complete }, 'et');
    await waitFor(() => expect(screen.getByLabelText(/^Maksetähtaeg/).getAttribute('placeholder') ?? '').toContain('24.11.2026'));
  });

  it('the simulated dates are not sent: the server decides them again at posting', async () => {
    const client = fakeClient();
    simulatedDates(client);
    const { user } = renderForm({ command: withDates, client, simulateOnOpen: true, initialValues: complete });
    await waitFor(() => expect(screen.getByLabelText(/^Due date/).getAttribute('placeholder') ?? '').toContain(formatDate('2026-11-24', 'en')));

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const payload = client.execute.mock.calls[0]![1];
    expect(payload['dueDate'] ?? null).toBeNull();
    expect(payload['documentDate'] ?? null).toBeNull();
  });
});

// --- F24–F27: lines from the keyboard, line amount ----------------------------------------

describe('F24: after Add line the cursor is in the new line (#239)', () => {
  it('Add line puts the cursor in line 2\'s Description', async () => {
    const { user } = renderForm({ command: salesPostInvoice, initialValues: { lines: [{ description: 'Consulting', quantity: '1', unitPrice: '10' }] } });
    expect(lineCount()).toBe(1);
    await user.click(screen.getByRole('button', { name: 'Add line' }));
    expect(lineCount()).toBe(2);
    await waitFor(() => expect(nth(/^Description/, 1), 'before: the focus stayed on the button').toHaveFocus());
  });
});

describe('F25: a read-only Amount per line, from the simulation (#239)', () => {
  const twoLines = {
    customerId: { id: 'c-1', label: 'Acme OÜ' },
    postingDate: '2026-11-05',
    currency: 'EUR',
    lines: [
      { description: 'Consulting', quantity: '1', unitPrice: '300.00', vatCode: 'STD' },
      { description: 'Travel', quantity: '2', unitPrice: '10.00', vatCode: 'STD' },
    ],
  };

  it('lines 1 and 2 show 300.00 and 20.00 in an Amount column that has no input', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(
      result({
        status: 'simulated',
        events: [
          {
            type: 'sales.invoice-posted',
            data: {
              lines: [
                { lineNo: 1, description: 'Consulting', quantity: '1', unitPrice: '300.00', amount: '300.00' },
                { lineNo: 2, description: 'Travel', quantity: '2', unitPrice: '10.00', amount: '20.00' },
              ],
            },
          },
        ],
      }),
    );
    renderForm({ command: salesPostInvoice, client, simulateOnOpen: true, initialValues: twoLines });
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());

    const table = nth(/^Description/, 0).closest('table')!;
    expect(within(table).getByRole('columnheader', { name: /^Amount/ })).toBeInTheDocument();
    const rows = within(table).getAllByRole('row');
    const rowOf = (description: string) => rows.find((r) => within(r).queryByDisplayValue(description))!;
    await waitFor(() => expect(within(rowOf('Consulting')).getByText('300.00')).toBeInTheDocument());
    expect(within(rowOf('Travel')).getByText('20.00')).toBeInTheDocument();
    expect(within(table).queryAllByRole('textbox', { name: /^Amount/ }), 'the amount is read-only').toHaveLength(0);
  });

  it('Estonian: the column is "Summa" and 20,00 uses a decimal comma', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(
      result({ status: 'simulated', events: [{ type: 'sales.invoice-posted', data: { lines: [{ lineNo: 1, amount: '300.00' }, { lineNo: 2, amount: '20.00' }] } }] }),
    );
    renderForm({ command: salesPostInvoice, client, simulateOnOpen: true, initialValues: twoLines }, 'et');
    const table = (await screen.findAllByLabelText(/^Kirjeldus/))[0]!.closest('table')!;
    expect(within(table).getByRole('columnheader', { name: /^Summa/ })).toBeInTheDocument();
    await waitFor(() => expect(within(table).getByText('20,00')).toBeInTheDocument());
  });

  it('before any simulation the amount is empty: the browser does not compute it', async () => {
    renderForm({ command: salesPostInvoice, initialValues: twoLines });
    const table = nth(/^Description/, 0).closest('table')!;
    expect(within(table).queryByText('300.00')).not.toBeInTheDocument();
    expect(within(table).queryByText('20.00')).not.toBeInTheDocument();
  });
});

describe('F26: Enter moves on through a line, and from the last cell starts a new line (#239)', () => {
  it('Description → Quantity → Unit price → Product posting group (typed code) → Tax category (typed code) → new line', async () => {
    // [SCENARIO] The BC habit: type, Enter, type, Enter. Pickers take the typed code on Enter (F7) and move on.
    const { user } = renderForm({
      command: realInvoice,
      view: invoiceView,
      initialValues: { customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' }, postingDate: '2026-11-10' },
    });
    const description = () => screen.getAllByLabelText(/^Description/);
    if (description().length === 0) await user.click(screen.getByRole('button', { name: 'Add line' }));
    expect(description()).toHaveLength(1);

    await user.click(description()[0]!);
    await user.keyboard('Consulting{Enter}');
    await waitFor(() => expect(nth(/^Quantity/, 0)).toHaveFocus());
    await user.keyboard('3{Enter}');
    await waitFor(() => expect(nth(/^Unit price/, 0)).toHaveFocus());
    await user.keyboard('100{Enter}');
    const group = screen.getAllByRole('combobox', { name: /^Product posting group/ })[0]!;
    await waitFor(() => expect(group).toHaveFocus());
    await user.keyboard('serv{Enter}');
    const tax = screen.getAllByRole('combobox', { name: /^Tax category/ })[0]!;
    await waitFor(() => expect(tax, 'Enter in a picker takes the code and moves on').toHaveFocus());
    expect(group).toHaveValue('SERVICES');
    await user.keyboard('STAN{Enter}');

    await waitFor(() => expect(description(), 'Enter in the last cell of the last line adds a line').toHaveLength(2));
    expect(tax).toHaveValue('STANDARD');
    await waitFor(() => expect(description()[1]).toHaveFocus());
    expect(nth(/^Quantity/, 0)).toHaveValue('3');
    expect(description()[0]).toHaveValue('Consulting');
  });

  it('Enter in a line does not post the invoice', async () => {
    const client = lookupClient();
    const { user } = renderForm({ command: salesPostInvoice, client, initialValues: { lines: [{ description: '', quantity: '', unitPrice: '' }] } });
    await user.click(nth(/^Description/, 0));
    await user.keyboard('Consulting{Enter}{Enter}{Enter}');
    await settle();
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('F27: Remove is out of the Tab order; Ctrl+Delete removes the line (#239)', () => {
  const threeLines = {
    lines: [
      { description: 'One', quantity: '1', unitPrice: '1' },
      { description: 'Two', quantity: '2', unitPrice: '2' },
      { description: 'Three', quantity: '3', unitPrice: '3' },
    ],
  };

  it('no Remove button is reached with Tab', () => {
    renderForm({ command: salesPostInvoice, initialValues: threeLines });
    const removes = screen.getAllByRole('button', { name: /^Remove line/ });
    expect(removes).toHaveLength(3);
    for (const button of removes) expect(button).toHaveAttribute('tabindex', '-1');
  });

  it('Ctrl+Delete in line 2 removes line 2 only', async () => {
    const { user } = renderForm({ command: salesPostInvoice, initialValues: threeLines });
    await user.click(nth(/^Quantity/, 1));
    await user.keyboard('{Control>}{Delete}{/Control}');
    await waitFor(() => expect(lineCount()).toBe(2));
    expect(screen.getAllByLabelText(/^Description/).map((el) => (el as HTMLInputElement).value)).toEqual(['One', 'Three']);
  });
});
