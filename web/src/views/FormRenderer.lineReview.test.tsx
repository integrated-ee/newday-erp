import { act, screen, waitFor, within } from '@testing-library/react';
import { deferred, describedByText, fakeClient, refused, result, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import type { LookupOption } from '../widgets/types';
import { FormRenderer } from './FormRenderer';

// Review of PR #257 (form usability): the fixes the code review asked for, each with the case that broke.
//   M1  a picker whose search has not answered must not let Post send the previous value
//   M2  a blank line is left out of simulate and Post alike; amounts by the event's lineNo
//   M3  a line's description wraps (textarea), Enter moves on and never adds a line break
//   M5  removing a line keeps the input problems of the later lines, moved up one

type Client = ReturnType<typeof fakeClient>;

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));
const nth = (label: RegExp, n: number) => screen.getAllByLabelText(label)[n]!;
const ACME: LookupOption = { id: 'c-acme', label: 'Acme OÜ' };
const BETA: LookupOption = { id: 'c-beta', label: 'Beta AS' };

function renderForm(client: Client, initialValues: Record<string, unknown>) {
  return renderIn(<FormRenderer command={salesPostInvoice} client={client} companyId="co-1" width={1440} currency="EUR" simulateDelay={0} initialValues={initialValues} />);
}

const line = (description: string, quantity = '1', unitPrice = '10') => ({ description, quantity, unitPrice, vatCode: 'STD' });
const blank = { description: '', quantity: '', unitPrice: '', vatCode: '' };

describe('M1: Post waits for a picker whose search has not answered', () => {
  it('Ctrl+Enter right after typing posts the typed customer, never the previous one', async () => {
    const client = fakeClient();
    const answer = deferred<LookupOption[]>();
    client.lookup.mockImplementation(() => answer.promise);
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting')] });
    const customer = screen.getByRole('combobox', { name: /^Customer/ });

    await user.clear(customer);
    await user.type(customer, 'Beta');
    await user.keyboard('{Control>}{Enter}{/Control}');
    await settle();
    expect(client.execute, 'nothing is sent while the typed code is being looked up').not.toHaveBeenCalled();

    answer.resolve([BETA]);
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]['customerId'], 'the typed customer, not Acme').toBe(BETA.id);
  });

  it('a typed code that then matches nothing is not posted: the field is marked and the old value is not sent', async () => {
    const client = fakeClient();
    const answer = deferred<LookupOption[]>();
    client.lookup.mockImplementation(() => answer.promise);
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting')] });
    const customer = screen.getByRole('combobox', { name: /^Customer/ });

    await user.clear(customer);
    await user.type(customer, 'zzz');
    await user.keyboard('{Control>}{Enter}{/Control}');
    answer.resolve([]);

    await waitFor(() => expect(customer).toHaveAttribute('aria-invalid', 'true'));
    await settle();
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('M2: a blank line is ignored, as in Business Central', () => {
  it('Post leaves a blank line out, marks nothing on it, and the server is still asked', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'period.not-open', message: 'No open period.', field: 'postingDate', rule: 'period-open' }));
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting'), blank] });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const sent = client.execute.mock.calls[0]![1]['lines'] as Record<string, unknown>[];
    expect(sent.map((l) => l['description'])).toEqual(['Consulting']);
    expect(nth(/^Description/, 1)).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('simulate and Post send the same lines', async () => {
    const client = fakeClient();
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [blank, line('Consulting')] });
    await user.click(nth(/^Quantity/, 1));
    await user.clear(nth(/^Quantity/, 1));
    await user.type(nth(/^Quantity/, 1), '2');
    await user.tab();
    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    const simulatedLines = client.simulate.mock.calls.at(-1)![1]['lines'];
    expect(client.execute.mock.calls[0]![1]['lines']).toEqual(simulatedLines);
  });

  it('a partly filled line is still marked', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'contract.invalid-payload', message: 'x', field: 'lines[1].quantity', rule: 'required' }));
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting'), { ...blank, description: 'Travel' }] });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    await waitFor(() => expect(nth(/^Quantity/, 1)).toHaveAttribute('aria-invalid', 'true'));
    expect(nth(/^Unit price/, 1)).toHaveAttribute('aria-invalid', 'true');
    expect(nth(/^Description/, 1)).not.toHaveAttribute('aria-invalid', 'true');
  });

  it("the server's line numbers are the lines it got: an error on its line 2 lands on the form's line 3 after a blank line 2", async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(refused({ code: 'invoice.quantity-invalid', message: 'The quantity must be more than zero.', field: 'lines[1].quantity', rule: 'quantity-positive' }));
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('One'), blank, line('Three', '0')] });

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    await waitFor(() => expect(nth(/^Quantity/, 2)).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(nth(/^Quantity/, 2))).toContain('more than zero');
    expect(nth(/^Quantity/, 1)).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('Enter in the last cell of a blank last line adds no other line', async () => {
    const client = fakeClient();
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting'), blank] });
    await user.click(nth(/^VAT code/, 1));
    await user.keyboard('{Enter}');
    await settle();
    expect(screen.getAllByLabelText(/^Description/)).toHaveLength(2);
  });

  it('line amounts are read by the event lineNo, not by position', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(
      result({
        status: 'simulated',
        events: [{ type: 'sales.invoice-posted', data: { lines: [{ lineNo: 2, amount: '20.00' }, { lineNo: 1, amount: '300.00' }] } }],
      }),
    );
    renderIn(
      <FormRenderer
        command={salesPostInvoice}
        client={client}
        companyId="co-1"
        width={1440}
        currency="EUR"
        simulateDelay={0}
        simulateOnOpen
        initialValues={{ customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting', '1', '300'), blank, line('Travel', '2', '10')] }}
      />,
    );
    const rows = within(nth(/^Description/, 0).closest('table')!).getAllByRole('row');
    const rowOf = (description: string) => rows.find((r) => within(r).queryByDisplayValue(description))!;
    await waitFor(() => expect(within(rowOf('Consulting')).getByText('300.00')).toBeInTheDocument());
    expect(within(rowOf('Travel')).getByText('20.00')).toBeInTheDocument();
  });

  it('an amount the wire sends without trailing zeros shows like the totals: 300 → 300.00, never rounded', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [{ type: 'sales.invoice-posted', data: { lines: [{ lineNo: 1, amount: '300' }, { lineNo: 2, amount: '0.125' }] } }] }));
    renderIn(
      <FormRenderer command={salesPostInvoice} client={client} companyId="co-1" width={1440} currency="EUR" simulateDelay={0} simulateOnOpen initialValues={{ customerId: ACME, postingDate: '2026-11-10', lines: [line('Consulting', '1', '300'), line('Odd', '1', '0.125')] }} />,
    );
    const table = nth(/^Description/, 0).closest('table')!;
    await waitFor(() => expect(within(table).getByText('300.00')).toBeInTheDocument());
    expect(within(table).getByText('0.125')).toBeInTheDocument();
  });
});

describe('M3: a line description wraps instead of scrolling sideways', () => {
  it('is a one-row textarea; Enter moves to Quantity and adds no line break', async () => {
    const client = fakeClient();
    const { user } = renderForm(client, { lines: [blank] });
    const description = nth(/^Description/, 0);
    expect(description.tagName).toBe('TEXTAREA');
    expect(description).toHaveAttribute('rows', '1');

    await user.click(description);
    await user.keyboard('Consulting{Enter}');

    await waitFor(() => expect(nth(/^Quantity/, 0)).toHaveFocus());
    expect(description).toHaveValue('Consulting');
  });
});

describe('M5: removing a line keeps the later lines\' input problems', () => {
  it('"No match" on line 3, then Ctrl+Delete on line 2: line 2 (was 3) still blocks Post', async () => {
    const client = fakeClient();
    const { user } = renderForm(client, { customerId: ACME, postingDate: '2026-11-10', lines: [line('One'), line('Two'), line('Three')] });
    const vat3 = nth(/^VAT code/, 2);
    await user.clear(vat3);
    await user.type(vat3, 'zzz');
    await user.tab();
    await waitFor(() => expect(vat3).toHaveAttribute('aria-invalid', 'true'));

    await user.click(nth(/^Quantity/, 1));
    await user.keyboard('{Control>}{Delete}{/Control}');
    await waitFor(() => expect(screen.getAllByLabelText(/^Description/)).toHaveLength(2));
    expect(nth(/^VAT code/, 1)).toHaveValue('zzz');

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await settle();
    expect(client.execute, 'the unmatched code on the moved line must still block Post').not.toHaveBeenCalled();
    await waitFor(() => expect(nth(/^VAT code/, 1)).toHaveFocus());
  });
});
