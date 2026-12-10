import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// Spec docs/specs/slice-4/ui-hints.md UH28 (#199 review): crm.update-opportunity's amount is money in the record's
// `currency` ([Money("currency")]). Both are optional: left empty, the stored value is kept. So on this form an empty
// currency means "the opportunity's currency, unchanged" - not the company's. Showing (or sending) EUR next to the
// amount of a USD opportunity would tell the person, and the server, the wrong thing.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const update: CommandMeta = (() => {
  const c = catalog.commands.find((x) => x.name === 'crm.update-opportunity');
  if (!c) throw new Error('the real metadata has no command crm.update-opportunity');
  return c;
})();

/** Change the amount of the USD opportunity "Website rebuild"; the currency is left as it is. */
function renderUpdate() {
  const client = fakeClient();
  const utils = renderIn(
    <FormRenderer
      command={update}
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      client={client}
      initialValues={{ opportunityId: { id: 'opp-usd', label: 'Website rebuild' }, amount: '12000' }}
    />,
    'en',
  );
  return { client, ...utils };
}

describe('UH28 an optional amount whose optional currency is empty shows no currency', () => {
  it('the metadata is as the spec says: amount optional money in "currency", currency optional (sanity)', () => {
    expect(update.fields.find((f) => f.name === 'amount')).toMatchObject({ type: 'money', currencyField: 'currency', required: false });
    expect(update.fields.find((f) => f.name === 'currency')).toMatchObject({ type: 'text', required: false });
  });

  it('the currency field is not pre-filled with the company currency', () => {
    renderUpdate();
    expect(screen.getByRole('textbox', { name: /^Currency/ })).toHaveValue('');
  });

  it('no "EUR" is shown next to the amount of the USD opportunity', () => {
    renderUpdate();
    expect(screen.getByRole('textbox', { name: /^Amount/ })).toBeInTheDocument();
    expect(screen.queryByText('EUR'), 'the company currency must not label an amount in the record\'s currency').toBeNull();
  });

  it('the change does not send the company currency, so the opportunity stays in USD', async () => {
    const { user, client } = renderUpdate();
    await user.click(screen.getByRole('button', { name: 'Change opportunity' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('crm.update-opportunity');
    expect(payload['currency'], 'EUR would change the currency of the opportunity').not.toBe('EUR');
    expect(String(payload['amount'])).toBe('12000');
  });
});
