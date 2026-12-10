import { useState } from 'react';
import { screen, waitFor } from '@testing-library/react';
import { deferred, describedByText } from '../test/fixtures';
import { renderIn } from '../test/render';
import { LookupWidget } from './index';
import type { LookupOption, LookupWidgetProps } from './types';

// Spec form-usability F6–F11 (#236): a Business Central user types the code (or its beginning) and presses
// Tab. Before this change Tab threw the text away without a message and Enter picked nothing; only
// ArrowDown + Enter or the mouse worked, which breaks keyboard entry of invoice lines (two pickers per line).

const groups: LookupOption[] = [
  { id: 'DOMESTIC', label: 'DOMESTIC', detail: 'Domestic customers' },
  { id: 'EU', label: 'EU', detail: 'EU customers' },
  { id: 'EXPORT', label: 'EXPORT', detail: 'Export customers' },
];
const DOMESTIC = groups[0]!;

/** Like the server: matches anywhere in the code or the description. */
const searchIn = (options: LookupOption[]) =>
  vi.fn(async (text: string) =>
    options.filter((o) => `${o.id} ${o.label} ${o.detail ?? ''}`.toLowerCase().includes(text.toLowerCase())),
  );

/** A controlled picker followed by another field, as in a form. */
function Picker(props: Partial<LookupWidgetProps> & { initial?: LookupOption | null; search: LookupWidgetProps['search'] }) {
  const { initial = null, onChange, ...rest } = props;
  const [value, setValue] = useState<LookupOption | null>(initial);
  return (
    <>
      <LookupWidget
        id="pg"
        label="Posting group"
        value={value}
        onChange={(v) => {
          setValue(v);
          onChange?.(v);
        }}
        {...rest}
      />
      <input aria-label="Next field" />
    </>
  );
}

const combo = () => screen.getByRole('combobox', { name: /^Posting group/ });

describe('LookupWidget: a typed code is taken on Tab and Enter (#236)', () => {
  it('F6: "domestic" + Tab picks DOMESTIC (exact code, any case) and moves on to the next field', async () => {
    const onChange = vi.fn();
    const onCommit = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onChange={onChange} onCommit={onCommit} />);

    await user.click(combo());
    await user.type(combo(), 'domestic');
    await user.tab();

    await waitFor(() => expect(onChange, 'Tab must take the exact match').toHaveBeenCalledWith(DOMESTIC));
    expect(onChange, 'nothing else may be picked').toHaveBeenCalledTimes(1);
    expect(screen.getByRole('textbox', { name: 'Next field' }), 'the cursor moves on, as Tab does').toHaveFocus();
    expect(combo()).toHaveValue('DOMESTIC');
    expect(combo()).not.toHaveAttribute('aria-invalid', 'true');
    expect(onCommit, 'a pick is a change: the live simulation must run').toHaveBeenCalled();
  });

  it('F6: an exact code beats a longer code that starts with it: "eu" + Tab picks EU, not EU-SERVICES', async () => {
    const withLonger = [...groups, { id: 'EU-SERVICES', label: 'EU-SERVICES', detail: 'EU service customers' }];
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(withLonger)} onChange={onChange} />);
    await user.type(combo(), 'eu');
    await user.tab();
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(groups[1]));
    expect(onChange).toHaveBeenCalledTimes(1);
  });

  it('F7: "DOM" + Enter (nothing highlighted) picks the only option starting with it and closes the list', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onChange={onChange} />);

    await user.type(combo(), 'DOM');
    await screen.findByRole('listbox');
    await user.keyboard('{Enter}');

    await waitFor(() => expect(onChange).toHaveBeenCalledWith(DOMESTIC));
    await waitFor(() => expect(screen.queryByRole('listbox'), 'the list closes after the pick').not.toBeInTheDocument());
    expect(combo()).toHaveAttribute('aria-expanded', 'false');
  });

  it('F7: "ex" + Tab picks EXPORT by unique prefix, even though "ex" is not a whole code', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onChange={onChange} />);
    await user.type(combo(), 'ex');
    await user.tab();
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(groups[2]));
  });

  it('F6: typed faster than the search answers, Tab still takes the match once it arrives', async () => {
    // [SCENARIO] A fast typist presses Tab before the lookup request returns; the text must not be lost.
    const answer = deferred<LookupOption[]>();
    const search = vi.fn(() => answer.promise);
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={search} onChange={onChange} />);

    await user.type(combo(), 'domestic');
    await user.tab();
    answer.resolve([DOMESTIC]);

    await waitFor(() => expect(onChange).toHaveBeenCalledWith(DOMESTIC));
  });

  it('F8: "zzz" + Tab keeps the text and marks the field "No match"; the value does not change and the form may not post', async () => {
    const onChange = vi.fn();
    const onInputValidity = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onChange={onChange} onInputValidity={onInputValidity} />);

    await user.type(combo(), 'zzz');
    await user.tab();

    await waitFor(() => expect(combo()).toHaveAttribute('aria-invalid', 'true'));
    expect(combo(), 'the typed text must stay, not be cleared').toHaveValue('zzz');
    expect(describedByText(combo())).toContain('No match');
    expect(describedByText(combo())).toContain('zzz');
    expect(onChange, 'no option and no null may be reported').not.toHaveBeenCalled();
    expect(onInputValidity, 'the form must refuse to post a value the person did not pick').toHaveBeenLastCalledWith(false);
  });

  it('F8: Estonian "„zzz” ei leitud."', async () => {
    const { user } = renderIn(<Picker search={searchIn(groups)} label="Konteerimisrühm" />, 'et');
    const field = screen.getByRole('combobox', { name: /^Konteerimisrühm/ });
    await user.type(field, 'zzz');
    await user.tab();
    await waitFor(() => expect(field).toHaveAttribute('aria-invalid', 'true'));
    expect(describedByText(field)).toContain('ei leitud');
  });

  it('F8: after a no-match, picking a real option clears the mark and the form may post again', async () => {
    const onInputValidity = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onInputValidity={onInputValidity} />);
    await user.type(combo(), 'zzz');
    await user.tab();
    await waitFor(() => expect(combo()).toHaveAttribute('aria-invalid', 'true'));

    await user.clear(combo());
    await user.type(combo(), 'EU');
    await user.tab();

    await waitFor(() => expect(combo()).not.toHaveAttribute('aria-invalid', 'true'));
    expect(combo()).toHaveValue('EU');
    expect(onInputValidity).toHaveBeenLastCalledWith(true);
  });

  it('F9: Escape after typing over DOMESTIC shows DOMESTIC again and changes nothing', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} initial={DOMESTIC} onChange={onChange} />);
    expect(combo()).toHaveValue('DOMESTIC');

    await user.clear(combo());
    await user.type(combo(), 'EX');
    await screen.findByRole('listbox');
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('listbox')).not.toBeInTheDocument());
    expect(combo(), 'Escape restores the previous value').toHaveValue('DOMESTIC');
    expect(onChange).not.toHaveBeenCalled();
  });

  it('F10: a customer by the beginning of its name: "põhja" + Tab picks Põhja Puit OÜ', async () => {
    const customers: LookupOption[] = [
      { id: 'cust-1', label: 'Põhja Puit OÜ', detail: '10293847' },
      { id: 'cust-2', label: 'Lõuna Kivi AS', detail: '10555666' },
    ];
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(customers)} label="Customer" onChange={onChange} />);
    const field = screen.getByRole('combobox', { name: /^Customer/ });

    await user.type(field, 'põhja');
    await user.tab();

    await waitFor(() => expect(onChange).toHaveBeenCalledWith(customers[0]));
    expect(field).toHaveValue('Põhja Puit OÜ');
  });

  it('F11: typing does not highlight; ArrowDown + Enter still picks the highlighted option', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<Picker search={searchIn(groups)} onChange={onChange} />);
    await user.type(combo(), 'E');
    await screen.findByRole('listbox');
    await user.keyboard('{ArrowDown}{Enter}');
    await waitFor(() => expect(onChange).toHaveBeenCalledTimes(1));
    // "E" matches DOMESTIC (domEstic), EU and EXPORT by substring; the first listed is highlighted and taken.
    expect(onChange).toHaveBeenCalledWith(DOMESTIC);
  });
});
