import { act, screen, waitFor } from '@testing-library/react';
import type { CommandResult } from '../contracts/types';
import { deferred, fakeClient, invoiceJournal, result, salesPostInvoice, simulated } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// Regression tests for the code review of the web shell PR: an input that does not parse must
// never be posted with the field's previous value, and a slow simulate must not land on a new entry.

const initial = {
  customerId: { id: 'c-1', label: 'Acme OÜ' },
  postingDate: '2026-11-05',
  currency: 'EUR',
  lines: [{ description: 'Consulting', quantity: '3', unitPrice: '100.00', vatCode: 'STD' }],
};

describe('FormRenderer review fixes', () => {
  it('does not post while a number field shows "Enter a number"; focus goes to that field', async () => {
    const client = fakeClient();
    const { user } = renderIn(<FormRenderer command={salesPostInvoice} client={client} companyId="co-1" width={1280} simulateDelay={0} initialValues={initial} />);
    const quantity = screen.getAllByLabelText(/Quantity/)[0]!;
    await user.clear(quantity);
    await user.type(quantity, '3,5,1');
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    expect(screen.getByText('Enter a number.')).toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
    expect(quantity).toHaveFocus();

    await user.clear(quantity);
    await user.type(quantity, '4');
    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const lines = client.execute.mock.calls[0]![1]['lines'] as Record<string, unknown>[];
    expect(lines[0]!['quantity']).toBe('4');
  });

  it('a simulate still running when the entry is committed does not show on the next entry', async () => {
    const client = fakeClient();
    const pending: ReturnType<typeof deferred<CommandResult>>[] = [];
    client.simulate.mockImplementation(() => {
      const d = deferred<CommandResult>();
      pending.push(d);
      return d.promise;
    });
    client.execute.mockResolvedValue(result({ status: 'committed', numbers: [{ series: 'SI', number: 'SI-1', preview: false }] }));
    const { user } = renderIn(<FormRenderer command={salesPostInvoice} client={client} companyId="co-1" width={1280} simulateDelay={0} initialValues={initial} />);

    const description = screen.getAllByLabelText(/Description/)[0]!;
    await user.type(description, ' work');
    await user.tab();
    await waitFor(() => expect(pending.length).toBeGreaterThan(0));

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));
    await user.click(await screen.findByRole('button', { name: 'Start a new one' }));
    await act(async () => {
      for (const d of pending) d.resolve(simulated(invoiceJournal, [{ series: 'SI', number: 'SI-0042', preview: true }]));
    });
    expect(screen.queryByText(/SI-0042/)).not.toBeInTheDocument();
  });
});
