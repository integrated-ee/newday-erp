import { useState } from 'react';
import { screen, waitFor, within } from '@testing-library/react';
import { renderIn } from '../test/render';
import { DateWidget, LookupWidget, NumberWidget } from './index';
import type { LookupOption } from './types';

// #120 rough edges 2-4. The posting group must read as a picker, not free text: a person cannot guess
// that "DOMESTIC" is the code to type. A quantity reads as typed ("3", not "3.000"). A date field shows
// the format the person is expected to type, in their language.

const groups: LookupOption[] = [
  { id: 'DOMESTIC', label: 'DOMESTIC', detail: 'Domestic customers' },
  { id: 'EU', label: 'EU', detail: 'EU customers' },
  { id: 'EXPORT', label: 'EXPORT', detail: 'Export customers' },
];
const searchGroups = () => vi.fn(async (text: string) => groups.filter((g) => g.label.toLowerCase().startsWith(text.toLowerCase())));

describe('LookupWidget: "Show options"', () => {
  it('a "Show options" button lists every option (search with "")', async () => {
    const search = searchGroups();
    const { user } = renderIn(<LookupWidget id="pg" label="Posting group" value={null} onChange={vi.fn()} search={search} />);
    await user.click(screen.getByRole('button', { name: 'Show options' }));
    await waitFor(() => expect(search).toHaveBeenCalledWith(''));
    const options = within(await screen.findByRole('listbox')).getAllByRole('option');
    expect(options).toHaveLength(3);
    expect(options[0]).toHaveTextContent('DOMESTIC');
    expect(options[0]).toHaveTextContent('Domestic customers');
    expect(options[1]).toHaveTextContent('EU');
    expect(options[2]).toHaveTextContent('EXPORT');
  });

  it('picking from the full list calls onChange with the option', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<LookupWidget id="pg" label="Posting group" value={null} onChange={onChange} search={searchGroups()} />);
    await user.click(screen.getByRole('button', { name: 'Show options' }));
    await user.click(await screen.findByRole('option', { name: /EXPORT/ }));
    expect(onChange).toHaveBeenCalledWith(groups[2]);
  });

  it('the button is for the pointer: not in the tab order (ArrowDown does the same from the keyboard)', async () => {
    const { user } = renderIn(
      <>
        <LookupWidget id="pg" label="Posting group" value={null} onChange={vi.fn()} search={searchGroups()} />
        <button type="button">After</button>
      </>,
    );
    expect(screen.getByRole('button', { name: 'Show options' })).toHaveAttribute('tabindex', '-1');
    await user.click(screen.getByRole('combobox', { name: /^Posting group/ }));
    await user.tab();
    expect(screen.getByRole('button', { name: 'After' })).toHaveFocus();
  });

  it('ArrowDown in an empty field lists every option', async () => {
    const search = searchGroups();
    const { user } = renderIn(<LookupWidget id="pg" label="Posting group" value={null} onChange={vi.fn()} search={search} />);
    await user.click(screen.getByRole('combobox', { name: /^Posting group/ }));
    await user.keyboard('{ArrowDown}');
    await waitFor(() => expect(search).toHaveBeenCalledWith(''));
    expect(within(await screen.findByRole('listbox')).getAllByRole('option')).toHaveLength(3);
  });

  it('Estonian: "Näita valikuid"', () => {
    renderIn(<LookupWidget id="pg" label="Konteerimisrühm" value={null} onChange={vi.fn()} search={searchGroups()} />, 'et');
    expect(screen.getByRole('button', { name: 'Näita valikuid' })).toBeInTheDocument();
  });
});

describe('NumberWidget without scale', () => {
  it('shows the value\'s own decimals without trailing zeros', () => {
    const { unmount } = renderIn(<NumberWidget id="q" label="Quantity" value="3.000" onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Quantity/)).toHaveValue('3');
    unmount();
    renderIn(<NumberWidget id="q" label="Quantity" value="2.50" onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Quantity/)).toHaveValue('2.5');
  });

  it('Estonian: "2.50" shows as "2,5"', () => {
    renderIn(<NumberWidget id="q" label="Kogus" value="2.50" onChange={vi.fn()} />, 'et');
    expect(screen.getByLabelText(/^Kogus/)).toHaveValue('2,5');
  });

  it('typing "3" shows "3" after leaving and reports "3"', async () => {
    function Controlled({ onChange }: { onChange: (v: string) => void }) {
      const [value, setValue] = useState('');
      return (
        <NumberWidget
          id="q"
          label="Quantity"
          value={value}
          onChange={(v) => {
            setValue(v);
            onChange(v);
          }}
        />
      );
    }
    const onChange = vi.fn();
    const { user } = renderIn(<Controlled onChange={onChange} />, 'en');
    const input = screen.getByLabelText(/^Quantity/);
    await user.click(input);
    await user.type(input, '3');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('3');
    expect(input).toHaveValue('3');
  });

  it('with a scale it still pads (money and fixed-scale amounts)', () => {
    renderIn(<NumberWidget id="q" label="Quantity" value="3" scale={3} onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Quantity/)).toHaveValue('3.000');
  });
});

describe('DateWidget placeholder', () => {
  it('Estonian "pp.kk.aaaa"', () => {
    renderIn(<DateWidget id="d" label="Kande kuupäev" value="" onChange={vi.fn()} />, 'et');
    expect(screen.getByLabelText(/^Kande kuupäev/)).toHaveAttribute('placeholder', 'pp.kk.aaaa');
  });

  it('English "yyyy-mm-dd"', () => {
    renderIn(<DateWidget id="d" label="Posting date" value="" onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Posting date/)).toHaveAttribute('placeholder', 'yyyy-mm-dd');
  });
});
