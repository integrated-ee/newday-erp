import { act, screen, waitFor, within } from '@testing-library/react';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient, invoiceJournal, result, salesPostInvoice } from '../test/fixtures';
import { allRecords, creditMemoMeta, customerMeta, invoiceMeta, salesPostCreditMemo } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// #120: the designed invoice layout (U4) and the credit flow (U6), plus the rough edges from the first
// screenshots: the currency starts as the company's base currency, a quantity reads as typed, the
// preview heading carries no extra "Simulate" badge, totals come from the simulate result (the UI
// computes no business numbers, ADR 0004 §4), and a posted document links to its record.

type Client = ReturnType<typeof fakeClient>;

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { command: CommandMeta; client?: Client }, locale: Locale = 'en') {
  const client = props.client ?? fakeClient();
  const utils = renderIn(<FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} {...props} client={client} />, locale);
  return { client, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

/** Everything but the currency, ready to post. */
const invoiceValues = {
  customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' },
  postingDate: '2026-11-05',
  lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100.00', vatCode: 'STD' }],
};

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  totals: [
    { label: { en: 'Net', et: 'Neto' }, event: 'sales.invoice-posted', field: 'net' },
    { label: { en: 'VAT', et: 'KM' }, event: 'sales.invoice-posted', field: 'tax' },
    { label: { en: 'Total', et: 'Kokku' }, event: 'sales.invoice-posted', field: 'total' },
  ],
};

const post = (user: ReturnType<typeof renderIn>['user'], name = 'Post sales invoice') => user.click(screen.getByRole('button', { name }));
const preview = () => screen.getByRole('complementary', { name: /Simulation|Simulatsioon/ });

describe('FormRenderer: currency defaults to the base currency (#120 edge 1)', () => {
  it('the currency field of a line money field starts as the currency prop and is sent', async () => {
    const { user, client } = renderForm({ command: salesPostInvoice, initialValues: invoiceValues });
    expect(screen.getByRole('textbox', { name: /^Currency/ })).toHaveValue('EUR');
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['currency']).toBe('EUR');
  });

  it('the currency field of a top-level money field starts as the currency prop', async () => {
    const command: CommandMeta = {
      name: 'finance.post-adjustment',
      module: 'finance',
      label: { en: 'Post adjustment', et: 'Kinnita korrigeerimine' },
      simulate: false,
      fields: [
        { name: 'amount', type: 'money', required: true, currencyField: 'currency', label: { en: 'Amount', et: 'Summa' } },
        { name: 'currency', type: 'text', required: false, label: { en: 'Currency', et: 'Valuuta' } },
      ],
    };
    const { user, client } = renderForm({ command, currency: 'USD' });
    expect(screen.getByRole('textbox', { name: /^Currency/ })).toHaveValue('USD');
    await post(user, 'Post adjustment');
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['currency']).toBe('USD');
  });

  it('a given initial value wins over the base currency', async () => {
    const { user, client } = renderForm({ command: salesPostInvoice, initialValues: { ...invoiceValues, currency: 'SEK' } });
    expect(screen.getByRole('textbox', { name: /^Currency/ })).toHaveValue('SEK');
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['currency']).toBe('SEK');
  });
});

describe('FormRenderer: a quantity reads as typed (#120 edge 3)', () => {
  it('a decimal quantity with scale 3 typed as "3" shows "3" and is sent as "3"', async () => {
    const { user, client } = renderForm({ command: salesPostInvoice, initialValues: { ...invoiceValues, currency: 'EUR', lines: [{ ...invoiceValues.lines[0], quantity: '' }] } });
    const quantity = screen.getAllByLabelText(/Quantity/)[0]!;
    await user.click(quantity);
    await user.type(quantity, '3');
    await user.tab();
    expect(quantity).toHaveValue('3');
    await post(user);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const lines = client.execute.mock.calls[0]![1]['lines'] as Record<string, unknown>[];
    expect(lines[0]!['quantity']).toBe('3');
  });

  it('a prefilled "2.500" shows as "2.5"', () => {
    renderForm({ command: salesPostInvoice, initialValues: { ...invoiceValues, lines: [{ ...invoiceValues.lines[0], quantity: '2.500' }] } });
    expect(screen.getAllByLabelText(/Quantity/)[0]).toHaveValue('2.5');
  });

  it('money still pads to two decimals', () => {
    renderForm({ command: salesPostInvoice, initialValues: { ...invoiceValues, lines: [{ ...invoiceValues.lines[0], unitPrice: '100' }] } });
    expect(screen.getAllByLabelText(/Unit price/)[0]).toHaveValue('100.00');
  });
});

describe('FormRenderer: the preview heading (#120 edge 5)', () => {
  function noSimulateTag(word: string) {
    const tags = within(preview())
      .queryAllByText(word, { exact: true })
      .filter((el) => el.closest('button') === null);
    expect(tags).toHaveLength(0);
  }

  it('the heading is exactly "Simulation", with no "Simulate" badge', async () => {
    renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues });
    const heading = within(preview()).getByRole('heading', { name: 'Simulation' });
    expect(heading.textContent?.trim()).toBe('Simulation');
    noSimulateTag('Simulate');
  });

  it('Estonian: exactly "Simulatsioon", no "Simuleeri" badge', () => {
    renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: invoiceValues }, 'et');
    const heading = within(preview()).getByRole('heading', { name: 'Simulatsioon' });
    expect(heading.textContent?.trim()).toBe('Simulatsioon');
    noSimulateTag('Simuleeri');
  });
});

describe('FormRenderer: totals from the simulate result (U4)', () => {
  const simulatedInvoice = (events = [{ type: 'sales.invoice-posted', data: { net: '300.00', tax: '72.00', total: '372.00' } }]) =>
    result({ status: 'simulated', events, journalLines: [] });

  async function simulateOnce(client: Client, locale: Locale = 'en') {
    const utils = renderForm({ command: salesPostInvoice, view: invoiceView, initialValues: { ...invoiceValues, currency: 'EUR' }, client, simulateOnOpen: true }, locale);
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await settle();
    return utils;
  }

  it('shows "Totals": each label with the currency once and the amount from the event data', async () => {
    // The journal lines are empty here on purpose: the totals must come from the event, not be summed.
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    await simulateOnce(client);
    const aside = preview();
    expect(await within(aside).findByText('Totals')).toBeInTheDocument();
    expect(within(aside).getByText('Net (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('VAT (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('Total (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('300.00')).toBeInTheDocument();
    expect(within(aside).getByText('72.00')).toBeInTheDocument();
    expect(within(aside).getByText('372.00')).toBeInTheDocument();
  });

  it('reads the first event of the named type, ignoring other events', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(
      simulatedInvoice([
        { type: 'customer.balance-changed', data: { net: '1.00', tax: '2.00', total: '3.00' } },
        { type: 'sales.invoice-posted', data: { net: '300.00', tax: '72.00', total: '372.00' } },
        { type: 'sales.invoice-posted', data: { net: '9.00', tax: '9.00', total: '9.00' } },
      ]),
    );
    await simulateOnce(client);
    const aside = preview();
    expect(await within(aside).findByText('372.00')).toBeInTheDocument();
    expect(within(aside).queryByText('3.00')).not.toBeInTheDocument();
    expect(within(aside).queryByText('9.00')).not.toBeInTheDocument();
  });

  it('the totals are above the journal lines', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: simulatedInvoice().events, journalLines: invoiceJournal }));
    await simulateOnce(client);
    const aside = preview();
    const totals = await within(aside).findByText('Total (EUR)');
    const journal = within(aside).getByText('VAT 22%').closest('table')!;
    expect(totals.compareDocumentPosition(journal) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('no matching event: no totals (nothing is computed in the browser)', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: invoiceJournal }));
    await simulateOnce(client);
    expect(within(preview()).queryByText('Total (EUR)')).not.toBeInTheDocument();
  });

  it('Estonian: "Kokku (EUR)" and "372,00"', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulatedInvoice());
    await simulateOnce(client, 'et');
    const aside = preview();
    expect(await within(aside).findByText('Kokku (EUR)')).toBeInTheDocument();
    expect(within(aside).getByText('372,00')).toBeInTheDocument();
  });
});

describe('FormRenderer: simulateOnOpen (U6)', () => {
  it('simulates once right after opening with the initial values, without leaving a field', async () => {
    // The credit memo opens prefilled from the invoice; the person must see the reversing lines
    // before typing anything.
    const client = fakeClient();
    renderForm({
      command: salesPostCreditMemo,
      client,
      simulateOnOpen: true,
      initialValues: { invoiceNo: 'SI-1', postingDate: '2026-11-05' },
    });
    await waitFor(() => expect(client.simulate).toHaveBeenCalledTimes(1));
    const [command, payload, companyId] = client.simulate.mock.calls[0]!;
    expect(command).toBe('sales.post-credit-memo');
    expect(companyId).toBe('co-1');
    expect(payload['invoiceNo']).toBe('SI-1');
    expect(payload['postingDate']).toBe('2026-11-05');
    await settle();
    expect(client.simulate).toHaveBeenCalledTimes(1);
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('FormRenderer: after a commit, a link to the record (U4, U6)', () => {
  const postedInvoice = result({
    status: 'committed',
    events: [{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-1', data: { no: 'SI-1' } }],
    numbers: [{ series: 'SI', number: 'SI-1', preview: false }],
  });
  const openLink = (name: string) => screen.queryByRole('link', { name }) ?? screen.queryByRole('button', { name });

  it('keeps "Done" and the number and adds "Open Sales invoice SI-1", which opens the record', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(postedInvoice);
    const onOpenRecord = vi.fn();
    const { user } = renderForm({ command: salesPostInvoice, client, initialValues: invoiceValues, records: allRecords, onOpenRecord });
    await post(user);
    expect(await screen.findByText('Done')).toBeInTheDocument();
    expect(document.querySelector('.result-number')).toHaveTextContent('SI-1');
    await waitFor(() => expect(openLink('Open Sales invoice SI-1')).not.toBeNull());
    await user.click(openLink('Open Sales invoice SI-1')!);
    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
  });

  it('the first event whose stream is a record type decides: a credit memo links to the credit memo', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(
      result({
        status: 'committed',
        events: [
          { type: 'sales.credit-memo-posted', stream: 'sales.credit-memo/SC-1', data: { no: 'SC-1', invoiceNo: 'SI-1' } },
          { type: 'sales.invoice-credited', stream: 'sales.invoice/SI-1', data: { invoiceNo: 'SI-1', creditMemoNo: 'SC-1' } },
        ],
        numbers: [{ series: 'SC', number: 'SC-1', preview: false }],
      }),
    );
    const onOpenRecord = vi.fn();
    const { user } = renderForm({
      command: salesPostCreditMemo,
      client,
      records: [invoiceMeta, creditMemoMeta],
      onOpenRecord,
      initialValues: { invoiceNo: 'SI-1', postingDate: '2026-11-05' },
    });
    await post(user, 'Post credit memo');
    await screen.findByText('Done');
    await waitFor(() => expect(openLink('Open Credit memo SC-1')).not.toBeNull());
    await user.click(openLink('Open Credit memo SC-1')!);
    expect(onOpenRecord).toHaveBeenCalledWith('sales-credit-memo', 'SC-1');
  });

  it('no link when no event stream belongs to a record type', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(postedInvoice);
    const { user } = renderForm({ command: salesPostInvoice, client, initialValues: invoiceValues, records: [customerMeta], onOpenRecord: vi.fn() });
    await post(user);
    await screen.findByText('Done');
    await settle();
    expect(screen.queryByRole('link', { name: /^Open / })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Open / })).not.toBeInTheDocument();
  });

  it('Estonian: "Ava Müügiarve SI-1"', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(postedInvoice);
    const { user } = renderForm(
      { command: salesPostInvoice, client, initialValues: invoiceValues, records: allRecords, onOpenRecord: vi.fn() },
      'et',
    );
    await post(user, 'Kinnita müügiarve');
    await screen.findByText('Tehtud');
    await waitFor(() => expect(openLink('Ava Müügiarve SI-1')).not.toBeNull());
  });
});
