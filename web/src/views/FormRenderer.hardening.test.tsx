import { screen, waitFor } from '@testing-library/react';
import { serializeCommand } from '../api/serialize';
import type { CommandResult } from '../contracts/types';
import { prefillFor } from '../records/recordModel';
import { deferred, fakeClient, refused, result } from '../test/fixtures';
import { customerMeta, customerRecord, customerUpdate } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// docs/specs/slice-1-hardening.md H11 (#231) and H15 (#233) on the customer's Edit form:
//  - emptying a field sends an explicit null for it, which the server reads as "clear" (H8, H9), and
//    "Done" appears only once the server has committed;
//  - the record's own reference is read-only, so an Edit of one customer can never be saved onto another.

const edit = customerMeta.actions!.find((a) => a.command === 'customer.update')!;
const prefill = () => prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-10');

function renderEdit(options: { lockedFields?: readonly string[]; client?: ReturnType<typeof fakeClient> } = {}) {
  const client = options.client ?? fakeClient();
  const utils = renderIn(
    <FormRenderer
      command={customerUpdate}
      client={client}
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      initialValues={prefill()}
      lockedFields={options.lockedFields ?? ['customerId']}
    />,
    'en',
  );
  return { client, ...utils };
}

/** What goes over the wire for the payload the form handed to execute. */
function wire(client: ReturnType<typeof fakeClient>): Record<string, unknown> {
  const payload = client.execute.mock.calls[0]![1];
  return JSON.parse(serializeCommand(customerUpdate, payload)) as Record<string, unknown>;
}

describe('H15: the Edit form cannot switch to another customer', () => {
  it('the Customer field is not a picker; it shows the customer\'s name read-only', async () => {
    // Other lookups (Posting group) stay pickers; locking the customer removes exactly its own options button.
    const unlocked = renderEdit({ lockedFields: [] });
    const togglesUnlocked = screen.queryAllByRole('button', { name: 'Show options' }).length;
    unlocked.unmount();
    renderEdit();
    expect(screen.queryByRole('combobox', { name: /^Customer/ })).not.toBeInTheDocument();
    // Look the Customer field up by its label: the Name input carries the same text, so a lookup by
    // the shown value alone could land on Name.
    const customer = screen.getByLabelText(/^Customer/);
    const shownText = customer instanceof HTMLInputElement ? customer.value : customer.textContent?.trim();
    expect(shownText, 'the Customer field shows the customer\'s name, not its id').toBe('Põhja Puit OÜ');
    if (customer instanceof HTMLInputElement || customer instanceof HTMLTextAreaElement || customer instanceof HTMLSelectElement) {
      const locked = customer instanceof HTMLSelectElement ? customer.disabled : customer.readOnly || customer.disabled;
      expect(locked, 'a Customer control must not be editable').toBe(true);
    } else {
      // jsdom has no isContentEditable: check the attribute on the element and its ancestors.
      expect(customer.closest('[contenteditable]:not([contenteditable="false"])'), 'shown Customer text must not be editable').toBeNull();
    }
    expect(customer).not.toHaveAttribute('role', 'combobox');
    expect(screen.queryAllByRole('button', { name: 'Show options' })).toHaveLength(togglesUnlocked - 1);
    // The Name input shows the same text and stays editable: only the reference is locked.
    const name = screen.getByLabelText(/^Name/);
    expect(name).toHaveValue('Põhja Puit OÜ');
    expect(name).not.toHaveAttribute('readonly');
    expect(name).toBeEnabled();
  });

  it('saving sends the record\'s own customer id', async () => {
    const { user, client } = renderEdit();
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(wire(client)['customerId']).toBe('cust-1');
  });

  it('a field that is not locked (the name) stays editable', () => {
    renderEdit();
    expect(screen.getByLabelText(/^Name/)).not.toHaveAttribute('readonly');
  });

  it('without lockedFields the generated form keeps its picker (a palette-opened form chooses the customer)', () => {
    renderEdit({ lockedFields: [] });
    expect(screen.getByRole('combobox', { name: /^Customer/ })).toBeInTheDocument();
  });
});

describe('H11: emptying a field clears it', () => {
  it('emptied VAT number and payment terms go over the wire as explicit nulls; untouched fields keep their values', async () => {
    const { user, client } = renderEdit();
    await user.clear(screen.getByLabelText(/^VAT number/));
    await user.clear(screen.getByLabelText(/^Payment terms \(days\)/));
    await user.tab();
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    expect(client.execute.mock.calls[0]![0]).toBe('customer.update');
    const body = wire(client);
    expect(Object.hasOwn(body, 'vatNumber'), 'the member must be present: left out means "keep" (H10)').toBe(true);
    expect(body['vatNumber']).toBeNull();
    expect(Object.hasOwn(body, 'paymentTermsDays')).toBe(true);
    expect(body['paymentTermsDays']).toBeNull();
    expect(body['registrationNumber']).toBe('12345678');
    expect(body['address']).toBe('Puidu 1, Tallinn');
    expect(body['name']).toBe('Põhja Puit OÜ');
    expect(body['expectedVersion']).toBe(customerRecord.version);
  });

  it('"Done" appears only after the server has committed', async () => {
    const client = fakeClient();
    const answer = deferred<CommandResult>();
    client.execute.mockReturnValue(answer.promise);
    const { user } = renderEdit({ client });
    await user.clear(screen.getByLabelText(/^VAT number/));
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(screen.queryByText('Done')).not.toBeInTheDocument();

    answer.resolve(result({ status: 'committed' }));
    expect(await screen.findByText('Done')).toBeInTheDocument();
  });

  it('a refusal never shows "Done"', async () => {
    const client = fakeClient();
    client.execute.mockResolvedValue(
      refused({ code: 'customer.version-conflict', message: 'The customer changed since you opened it.', field: 'expectedVersion', rule: null, suggestion: null }),
    );
    const { user } = renderEdit({ client });
    await user.clear(screen.getByLabelText(/^VAT number/));
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await screen.findByText(/The customer changed since you opened it\./);
    expect(screen.queryByText('Done')).not.toBeInTheDocument();
  });
});
