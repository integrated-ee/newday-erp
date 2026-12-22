import { screen, waitFor } from '@testing-library/react';
import type { CommandMeta } from '../contracts/types';
import { commandIdField, describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// #474 (from the review of PR #472): a required multi-picker (a count's `countedBy`: several people) left empty is
// not marked before sending, because the form treats [] as filled. On submit every empty required field is marked
// "Required." at once (F30, #240), so an empty required list must be too. The command is still sent (the server stays
// the judge); here the server only refuses another field, so the picker's mark can only come from the form.

const countCommand: CommandMeta = {
  name: 'stock.post-count',
  module: 'stock',
  label: { en: 'Post count', et: 'Kinnita inventuur' },
  simulate: true,
  scopes: [],
  fields: [
    commandIdField,
    { name: 'countNo', type: 'text', required: true, label: { en: 'Count no.', et: 'Inventuuri nr' } },
    { name: 'countedBy', type: 'reference', required: true, multiple: true, label: { en: 'Counted by', et: 'Loendajad' }, reference: { entity: 'person' } },
    { name: 'note', type: 'text', required: false, label: { en: 'Note', et: 'Märkus' } },
  ],
};

const MARI = { id: 'p-1', label: 'Mari Tamm' };

function setup() {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity: string) => (entity === 'person' ? [MARI] : []));
  // The server refuses the empty count no. only: the picker's "Required." must come from the form.
  client.execute.mockResolvedValue(refused({ code: 'contract.invalid-payload', message: 'countNo is required.', field: 'countNo', rule: 'required' }));
  const utils = renderIn(<FormRenderer command={countCommand} client={client} companyId="co-1" width={1280} simulateDelay={0} />);
  return { client, ...utils };
}

const countedBy = () => screen.getByRole('combobox', { name: /^Counted by/ });
const countNo = () => screen.getByRole('textbox', { name: /^Count no\./ });

describe('#474 a required multi-picker left empty', () => {
  it('is marked "Required." on submit with the other empty required fields', async () => {
    const { client, user } = setup();

    await user.click(screen.getByRole('button', { name: 'Post count' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(countNo(), 'the form marks empty required fields (F30)').toHaveAttribute('aria-invalid', 'true'));
    expect(countedBy(), 'an empty required list is empty').toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(countedBy())).toContain('Required.');
    expect(screen.getByRole('textbox', { name: /^Note/ }), 'optional fields are never marked').not.toHaveAttribute('aria-invalid', 'true');
  });

  it('control: it is shown as required before anything is sent', () => {
    setup();

    expect(countedBy()).toHaveAttribute('aria-required', 'true');
  });

  it('control: with a person picked it is not marked, while the empty count no. is', async () => {
    const { client, user } = setup();

    await user.type(countedBy(), 'Mari');
    await user.click(await screen.findByRole('option', { name: /Mari Tamm/ }));
    expect(screen.getByRole('button', { name: 'Remove Mari Tamm' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Post count' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(countNo()).toHaveAttribute('aria-invalid', 'true'));
    expect(countedBy()).not.toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(countedBy())).not.toContain('Required.');
  });
});
