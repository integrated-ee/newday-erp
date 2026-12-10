import { useState } from 'react';
import { screen, waitFor, within } from '@testing-library/react';
import { deferred, fakeClient } from '../test/fixtures';
import { MARI, searchCustomers } from '../test/filterPickerFixtures';
import { renderIn } from '../test/render';
import { ReferenceFilter } from './ReferenceFilter';
import type { LookupOption } from '../widgets/types';

// docs/specs/filter-pickers.md section 4 (#367): the picker of a reference filter in the list filter bar. A typeahead over
// the filter's lookup; the chosen option's id is the value; after a reload the name comes from the lookup (the option
// whose id equals the value); the name never leaves the box (FP50).

type Client = ReturnType<typeof fakeClient>;

function customerClient(): Client {
  const client = fakeClient();
  client.lookup.mockImplementation(async (_entity, text) => searchCustomers(text));
  return client;
}

/** The texts the lookup was asked with, in order (entity and company checked separately). */
const askedTexts = (client: Client) => client.lookup.mock.calls.map((call) => call[1]);

/** The bar keeps the value (the address does, in the app): a parent that holds it, as GridViewRenderer will. */
function Harness({ client, initial = '', onChange }: { client: Client; initial?: string; onChange: (id: string) => void }) {
  const [value, setValue] = useState(initial);
  return (
    <ReferenceFilter
      id="f-customerId"
      field="customerId"
      label="Customer"
      entity="customer"
      value={value}
      onChange={(id) => {
        onChange(id);
        setValue(id);
      }}
      client={client}
      companyId="co-1"
    />
  );
}

function render(initial = '', client = customerClient(), locale: 'en' | 'et' = 'en') {
  const onChange = vi.fn<(id: string) => void>();
  const utils = renderIn(<Harness client={client} initial={initial} onChange={onChange} />, locale);
  return { ...utils, client, onChange, box: () => screen.getByRole('combobox', { name: /^Customer/ }) };
}

describe('ReferenceFilter: typing and picking (FP31, FP32)', () => {
  it('starts empty and asks nothing until the person types', () => {
    const { box, client } = render();

    expect(box()).toHaveValue('');
    expect(client.lookup).not.toHaveBeenCalled();
  });

  it('typing asks the filter\'s lookup with the text, in the company, without filters; the options show label and detail', async () => {
    const { user, box, client } = render();

    await user.type(box(), 'akn');

    await waitFor(() => expect(askedTexts(client)).toContain('akn'));
    const call = client.lookup.mock.calls.find((c) => c[1] === 'akn')!;
    expect(call[0]).toBe('customer');
    expect(call[2]).toBe('co-1');
    expect(call[3] ?? {}).toEqual({});
    const option = await screen.findByRole('option', { name: /Aknad ja Uksed AS/ });
    expect(option).toHaveTextContent('C-0002 · 11223344');
  });

  it('picking reports the option\'s id, shows its name at once and does not ask the lookup for the name again', async () => {
    const { user, box, client, onChange } = render();

    await user.type(box(), 'akn');
    await user.click(await screen.findByRole('option', { name: /Aknad ja Uksed AS/ }));

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith('cust-2');
    expect(box()).toHaveValue('Aknad ja Uksed AS');
    // The parent now holds cust-2; the picker already knows its name (no resolving call with the id, no flicker to the id).
    await new Promise((r) => setTimeout(r, 50));
    expect(askedTexts(client)).not.toContain('cust-2');
    expect(box()).toHaveValue('Aknad ja Uksed AS');
  });
});

describe('ReferenceFilter: the name after a reload (FP33, FP34)', () => {
  it('asks the lookup once with the id and shows the option whose id EQUALS it, not the first that starts with it', async () => {
    const { box, client } = render('cust-2');

    await waitFor(() => expect(box()).toHaveValue('Aknad ja Uksed AS'));
    expect(client.lookup.mock.calls.filter((c) => c[1] === 'cust-2')).toHaveLength(1);
    expect(client.lookup.mock.calls[0]?.slice(0, 3)).toEqual(['customer', 'cust-2', 'co-1']);
    // searchCustomers('cust-2') answers "Akna Aed OÜ" (cust-20) first.
    expect(searchCustomers('cust-2')[0]?.id).toBe('cust-20');
  });

  it('follows a new value from the parent (Back in the browser) and empties when the filter goes', async () => {
    const client = customerClient();
    const { rerender } = renderIn(
      <ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value="cust-2" onChange={vi.fn()} client={client} companyId="co-1" />,
    );
    const boxOf = () => screen.getByRole('combobox', { name: /^Customer/ });
    await waitFor(() => expect(boxOf()).toHaveValue('Aknad ja Uksed AS'));

    rerender(<ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value="cust-1" onChange={vi.fn()} client={client} companyId="co-1" />);
    await waitFor(() => expect(boxOf()).toHaveValue('Põhja Puit OÜ'));
    expect(askedTexts(client)).toContain('cust-1');

    rerender(<ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value="" onChange={vi.fn()} client={client} companyId="co-1" />);
    await waitFor(() => expect(boxOf()).toHaveValue(''));
  });

  it('an id the lookup does not offer shows the id itself, with no error', async () => {
    const { box, client } = render('cust-404');

    await waitFor(() => expect(askedTexts(client)).toContain('cust-404'));
    await waitFor(() => expect(box()).toHaveValue('cust-404'));
    expect(screen.queryByRole('alert')).toBeNull();
    expect(box()).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('shows nothing of an earlier answer when the value changed meanwhile', async () => {
    const client = fakeClient();
    const slow = deferred<LookupOption[]>();
    client.lookup.mockImplementation(async (_e, text) => (text === 'cust-2' ? slow.promise : searchCustomers(text)));
    const { rerender } = renderIn(
      <ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value="cust-2" onChange={vi.fn()} client={client} companyId="co-1" />,
    );
    rerender(<ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value="cust-1" onChange={vi.fn()} client={client} companyId="co-1" />);
    const boxOf = () => screen.getByRole('combobox', { name: /^Customer/ });
    await waitFor(() => expect(boxOf()).toHaveValue('Põhja Puit OÜ'));

    slow.resolve(searchCustomers('cust-2'));
    await new Promise((r) => setTimeout(r, 20));
    expect(boxOf()).toHaveValue('Põhja Puit OÜ');
  });

  it('a pick while the reloaded name is still asked wins; the late name is dropped and asked again when the value comes back', async () => {
    // Opened with ?customerId=cust-2 (Y): Y's name is pending. The person picks Põhja Puit (X); the page writes cust-1.
    // Y's answer then arrives and must not show. Back returns the address to cust-2: the box asks again and shows Y's
    // name, never X's.
    const client = fakeClient();
    const first = deferred<LookupOption[]>();
    let askedForY = 0;
    client.lookup.mockImplementation(async (_e, text) => {
      if (text === 'cust-2') {
        askedForY++;
        return askedForY === 1 ? first.promise : searchCustomers(text);
      }
      return searchCustomers(text);
    });
    const onChange = vi.fn<(id: string) => void>();
    const filter = (value: string) => (
      <ReferenceFilter id="f" field="customerId" label="Customer" entity="customer" value={value} onChange={onChange} client={client} companyId="co-1" />
    );
    const { user, rerender } = renderIn(filter('cust-2'));
    const boxOf = () => screen.getByRole('combobox', { name: /^Customer/ });
    await waitFor(() => expect(askedForY).toBe(1));

    await user.clear(boxOf());
    await user.type(boxOf(), 'põhja');
    await user.click(await screen.findByRole('option', { name: /Põhja Puit OÜ/ }));
    expect(onChange).toHaveBeenLastCalledWith('cust-1');
    rerender(filter('cust-1'));
    expect(boxOf()).toHaveValue('Põhja Puit OÜ');

    first.resolve(searchCustomers('cust-2'));
    await new Promise((r) => setTimeout(r, 20));
    expect(boxOf()).toHaveValue('Põhja Puit OÜ');

    rerender(filter('cust-2'));
    await waitFor(() => expect(boxOf()).toHaveValue('Aknad ja Uksed AS'));
    expect(askedForY).toBe(2);
    expect(onChange).toHaveBeenCalledTimes(1);
  });
});

describe('ReferenceFilter: clearing (FP35)', () => {
  it('emptying the box and leaving it reports an empty value', async () => {
    const { user, box, onChange } = render('cust-2');
    await waitFor(() => expect(box()).toHaveValue('Aknad ja Uksed AS'));

    await user.clear(box());
    await user.tab();

    await waitFor(() => expect(onChange).toHaveBeenLastCalledWith(''));
    expect(box()).toHaveValue('');
  });
});

describe('ReferenceFilter: keyboard, no match, no options (FP37-FP39)', () => {
  it('type, ArrowDown, Enter picks the first option; Escape then keeps the choice', async () => {
    const { user, box, onChange } = render();

    await user.click(box());
    await user.keyboard('pu');
    await screen.findByRole('option', { name: /Põhja Puit OÜ/ });
    await user.keyboard('{ArrowDown}{Enter}');
    expect(onChange).toHaveBeenCalledWith('cust-1');

    await user.keyboard('x{Escape}');
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(box()).toHaveValue('Põhja Puit OÜ');
  });

  it('a text that matches nothing is marked and chosen nowhere; a full name is taken on Tab', async () => {
    const { user, box, onChange } = render();

    await user.type(box(), 'zzz');
    await user.tab();
    expect(await screen.findByText('No match for “zzz”.')).toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalled();

    await user.clear(box());
    await user.type(box(), 'aknad ja uksed as');
    await user.tab();
    await waitFor(() => expect(onChange).toHaveBeenCalledWith('cust-2'));
  });

  it('a search without options says No matches.', async () => {
    const { user, box } = render();

    await user.type(box(), 'qqq');

    const list = await screen.findByRole('listbox');
    await waitFor(() => expect(within(list).getByText('No matches.')).toBeInTheDocument());
    expect(within(list).queryAllByRole('option')).toHaveLength(0);
  });

  it('Estonian: the label as given and Vasteid pole.', async () => {
    const client = customerClient();
    const { user } = renderIn(
      <ReferenceFilter id="f" field="customerId" label="Klient" entity="customer" value="" onChange={vi.fn()} client={client} companyId="co-1" />,
      'et',
    );
    const box = screen.getByRole('combobox', { name: /^Klient/ });

    await user.type(box, 'qqq');

    expect(await screen.findByText('Vasteid pole.')).toBeInTheDocument();
  });
});

describe('ReferenceFilter: personal data (FP50)', () => {
  it('reports only the id of a person it picks, and writes neither her name nor the typed text anywhere else', async () => {
    const spies = (['log', 'info', 'warn', 'error', 'debug'] as const).map((level) => vi.spyOn(console, level).mockImplementation(() => {}));
    window.localStorage.clear();
    window.sessionStorage.clear();
    try {
      const { user, box, onChange } = render();

      await user.type(box(), 'maas');
      await user.click(await screen.findByRole('option', { name: /Mari Maasikas/ }));

      expect(onChange.mock.calls).toEqual([[MARI.id]]);
      expect(box()).toHaveValue('Mari Maasikas');
      const logged = JSON.stringify(spies.flatMap((s) => s.mock.calls));
      expect(logged).not.toMatch(/maas/i);
      const stored = JSON.stringify({ ...window.localStorage }) + JSON.stringify({ ...window.sessionStorage });
      expect(stored).not.toMatch(/maas/i);
    } finally {
      spies.forEach((s) => s.mockRestore());
    }
  });
});

