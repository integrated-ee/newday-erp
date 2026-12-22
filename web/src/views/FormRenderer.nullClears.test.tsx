import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, RecordAction } from '../contracts/types';
import { prefillFor } from '../records/recordModel';
import { fakeClient } from '../test/fixtures';
import { customerMeta, customerRecord } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// Review B1 of #255: customer.update's optional members clear on null, so a form must never send null for a
// field it did not show. On the REAL generated metadata (nullClears from x-null-clears): a form opened blank
// (Ctrl+K "Change customer", the standalone view) leaves untouched optional fields out; the record's Edit,
// prefilled, sends an emptied field as null.

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));
const customerUpdate: CommandMeta = catalog.commands.find((c) => c.name === 'customer.update')!;
const edit: RecordAction = customerMeta.actions!.find((a) => a.command === 'customer.update')!;

function wire(client: ReturnType<typeof fakeClient>): Record<string, unknown> {
  return JSON.parse(serializeCommand(customerUpdate, client.execute.mock.calls[0]![1])) as Record<string, unknown>;
}

describe('customer.update optional members (review B1)', () => {
  it('the generated metadata marks the clearable members, and only them', () => {
    const clearable = customerUpdate.fields.filter((f) => f.nullClears).map((f) => f.name).sort();
    // The contact details and structured address of spec slice-4/parties (#248) clear on null too, with the second address
    // line and the region of spec invoice-logo-and-address (#503); so does naturalPerson
    // (spec slice-4/personal-data decision 1 and PD71: left out keeps it, null clears it so it is derived again). Name,
    // posting group, VAT treatment, blocked and expectedVersion keep their value on null, so they are not clearable.
    expect(clearable).toEqual(
      ['address', 'city', 'contactName', 'countryCode', 'email', 'languageCode', 'naturalPerson', 'paymentTermsDays', 'phone', 'postalCode', 'region', 'registrationNumber', 'street2', 'vatNumber'],
    );
  });

  it('vendor.update marks naturalPerson as cleared by null too (spec personal-data PD71)', () => {
    const vendorUpdate = catalog.commands.find((c) => c.name === 'vendor.update')!;
    expect(vendorUpdate.fields.find((f) => f.name === 'naturalPerson')?.nullClears).toBe(true);
    expect(customerUpdate.fields.find((f) => f.name === 'name')?.nullClears).toBeFalsy();
  });

  it('a form opened blank: changing only the name leaves VAT number, registration number, address and payment terms out', async () => {
    const client = fakeClient();
    const { user } = renderIn(
      <FormRenderer
        command={customerUpdate}
        client={client}
        companyId="co-1"
        width={1280}
        currency="EUR"
        simulateDelay={0}
        initialValues={{ customerId: { id: 'cust-1', label: 'Põhja Puit OÜ' } }}
      />,
      'en',
    );
    await user.type(screen.getByLabelText(/^Name/), 'Põhja Puit AS');
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    const body = wire(client);
    expect(body['name']).toBe('Põhja Puit AS');
    for (const member of ['vatNumber', 'registrationNumber', 'address', 'paymentTermsDays']) {
      expect(Object.hasOwn(body, member), `${member} untouched must be left out (keep), never null (clear)`).toBe(false);
    }
  });

  it('the Edit form, prefilled: an emptied VAT number goes out as null; untouched values as they are', async () => {
    const client = fakeClient();
    const { user } = renderIn(
      <FormRenderer
        command={customerUpdate}
        client={client}
        companyId="co-1"
        width={1280}
        currency="EUR"
        simulateDelay={0}
        initialValues={prefillFor(edit, customerUpdate, customerMeta, customerRecord, '2026-11-10')}
        lockedFields={['customerId']}
      />,
      'en',
    );
    await user.clear(screen.getByLabelText(/^VAT number/));
    await user.click(screen.getByRole('button', { name: 'Change customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));

    const body = wire(client);
    expect(Object.hasOwn(body, 'vatNumber')).toBe(true);
    expect(body['vatNumber']).toBeNull();
    expect(body['registrationNumber']).toBe('12345678');
    expect(body['customerId']).toBe('cust-1');
  });
});
