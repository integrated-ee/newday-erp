import { useState } from 'react';
import { screen, waitFor, within } from '@testing-library/react';
import type { TypedError } from '../contracts/types';
import { describedByText } from '../test/fixtures';
import { renderIn } from '../test/render';
import { DateWidget, LookupWidget, MoneyWidget, NumberWidget, TextWidget } from './index';
import type { LookupOption } from './types';

// Field widgets from the Slice 1 catalog. Accessibility is part of the contract (visual language:
// keyboard first, WCAG 2.2 AA), so everything is found by role and label, as a screen reader
// would. Values are strings so decimals and dates stay exact.

const NBSP = ' ';
const CANONICAL = /^(-?\d+(\.\d+)?)?$/;

const nameRequired: TypedError = {
  code: 'customer.name-required',
  message: 'Name is required.',
  field: 'name',
  rule: null,
  suggestion: null,
};

function ControlledText({ onChange, onCommit, initial = '' }: { onChange?: (v: string) => void; onCommit?: () => void; initial?: string }) {
  const [value, setValue] = useState(initial);
  return (
    <TextWidget
      id="name"
      label="Name"
      value={value}
      onChange={(v) => {
        setValue(v);
        onChange?.(v);
      }}
      {...(onCommit ? { onCommit } : {})}
    />
  );
}

function ControlledNumber(props: { onChange: (v: string) => void; initial?: string; scale?: number; integer?: boolean; money?: boolean }) {
  const [value, setValue] = useState(props.initial ?? '');
  const change = (v: string) => {
    setValue(v);
    props.onChange(v);
  };
  const common = { id: 'amount', label: 'Amount', value, onChange: change };
  return props.money ? (
    <MoneyWidget {...common} currency="EUR" />
  ) : (
    <NumberWidget {...common} {...(props.scale !== undefined ? { scale: props.scale } : {})} {...(props.integer ? { integer: true } : {})} />
  );
}

function ControlledDate({ onChange, today, initial = '' }: { onChange: (v: string) => void; today: string; initial?: string }) {
  const [value, setValue] = useState(initial);
  return (
    <DateWidget
      id="postingDate"
      label="Posting date"
      value={value}
      today={today}
      onChange={(v) => {
        setValue(v);
        onChange(v);
      }}
    />
  );
}

describe('TextWidget', () => {
  it('the label is associated with the input and typing calls onChange', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledText onChange={onChange} />);
    const input = screen.getByRole('textbox', { name: /^Name/ });
    await user.type(input, 'Acme');
    expect(onChange).toHaveBeenLastCalledWith('Acme');
    expect(input).toHaveValue('Acme');
  });

  it('required sets aria-required', () => {
    renderIn(<TextWidget id="name" label="Name" required value="" onChange={vi.fn()} />);
    expect(screen.getByRole('textbox', { name: /^Name/ })).toHaveAttribute('aria-required', 'true');
  });

  it('not required: no aria-required="true"', () => {
    renderIn(<TextWidget id="reg" label="Registration number" value="" onChange={vi.fn()} />);
    expect(screen.getByRole('textbox', { name: /^Registration number/ })).not.toHaveAttribute('aria-required', 'true');
  });

  it('errors set aria-invalid and aria-describedby points at the message (U7)', () => {
    // A screen reader user must hear why the field is wrong when they land on it.
    renderIn(<TextWidget id="name" label="Name" value="" errors={[nameRequired]} onChange={vi.fn()} />);
    const input = screen.getByRole('textbox', { name: /^Name/ });
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(describedByText(input)).toContain('Name is required.');
  });

  it('without errors the input is not marked invalid', () => {
    renderIn(<TextWidget id="name" label="Name" value="" onChange={vi.fn()} />);
    expect(screen.getByRole('textbox', { name: /^Name/ })).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('blur after a change calls onCommit once; blur without a change does not', async () => {
    // Live simulate runs on commit, not per keystroke; an unchanged field must not trigger it.
    const onCommit = vi.fn();
    const { user } = renderIn(
      <>
        <ControlledText onCommit={onCommit} />
        <button type="button">elsewhere</button>
      </>,
    );
    const input = screen.getByRole('textbox', { name: /^Name/ });
    await user.click(input);
    await user.tab();
    expect(onCommit).not.toHaveBeenCalled();

    await user.click(input);
    await user.type(input, 'Acme');
    expect(onCommit).not.toHaveBeenCalled();
    await user.tab();
    expect(onCommit).toHaveBeenCalledTimes(1);
  });
});

describe('NumberWidget and MoneyWidget', () => {
  it('unfocused shows the value formatted for the locale', () => {
    renderIn(<NumberWidget id="a" label="Amount" value="1234.5" scale={2} onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Amount/)).toHaveValue('1,234.50');
  });

  it('Estonian groups with a no-break space and uses a decimal comma', () => {
    renderIn(<NumberWidget id="a" label="Summa" value="1234.5" scale={2} onChange={vi.fn()} />, 'et');
    expect(screen.getByLabelText(/^Summa/)).toHaveValue(`1${NBSP}234,50`);
  });

  it('typing "1 234,5" in Estonian and leaving calls onChange with the canonical "1234.5"', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledNumber onChange={onChange} scale={2} />, 'et');
    const input = screen.getByLabelText(/^Amount/);
    await user.click(input);
    await user.type(input, '1 234,5');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('1234.5');
    expect(onChange.mock.calls.every(([v]) => CANONICAL.test(v as string))).toBe(true);
    expect(input).toHaveValue(`1${NBSP}234,50`);
  });

  it('"abc" shows "Enter a number." and never reaches onChange', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledNumber onChange={onChange} />, 'en');
    const input = screen.getByLabelText(/^Amount/);
    await user.click(input);
    await user.type(input, 'abc');
    await user.tab();
    expect(screen.getByText('Enter a number.')).toBeInTheDocument();
    expect(input).toHaveValue('abc'); // keeps what the person typed so they can fix it
    expect(onChange.mock.calls.every(([v]) => CANONICAL.test(v as string))).toBe(true);
  });

  it('integer refuses decimals with "Enter a whole number."', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledNumber onChange={onChange} integer />, 'en');
    const input = screen.getByLabelText(/^Amount/);
    await user.click(input);
    await user.type(input, '1.5');
    await user.tab();
    expect(screen.getByText('Enter a whole number.')).toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalledWith('1.5');
  });

  it('money defaults to 2 decimals and shows the currency code once', () => {
    renderIn(<MoneyWidget id="p" label="Unit price" value="100.1" currency="EUR" onChange={vi.fn()} />, 'en');
    expect(screen.getByLabelText(/^Unit price/)).toHaveValue('100.10');
    expect(screen.getAllByText('EUR')).toHaveLength(1);
  });

  it('money input parses to an exact canonical value', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledNumber onChange={onChange} money />, 'et');
    const input = screen.getByLabelText(/^Amount/);
    await user.click(input);
    await user.type(input, '0,10');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('0.10');
    expect(input).toHaveValue('0,10');
  });
});

describe('DateWidget', () => {
  it('"5.11.2026" + blur calls onChange with ISO', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledDate onChange={onChange} today="2026-11-05" />, 'en');
    const input = screen.getByLabelText(/^Posting date/);
    await user.click(input);
    await user.type(input, '5.11.2026');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-05');
  });

  it('completes a bare day from today', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledDate onChange={onChange} today="2026-11-20" />, 'et');
    const input = screen.getByLabelText(/^Posting date/);
    await user.click(input);
    await user.type(input, '5');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-05');
    expect(input).toHaveValue('05.11.2026');
  });

  it('unfocused shows dd.mm.yyyy in Estonian', () => {
    renderIn(<DateWidget id="d" label="Kuupäev" value="2026-11-05" onChange={vi.fn()} />, 'et');
    expect(screen.getByLabelText(/^Kuupäev/)).toHaveValue('05.11.2026');
  });

  it('an impossible date shows "Enter a date, e.g. 5.11.2026" (#222 adds the shortcuts after it) and is not sent', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<ControlledDate onChange={onChange} today="2026-11-05" />, 'en');
    const input = screen.getByLabelText(/^Posting date/);
    await user.click(input);
    await user.type(input, '31.02.2026');
    await user.tab();
    expect(screen.getByText(/^Enter a date, e\.g\. 5\.11\.2026/)).toBeInTheDocument();
    expect(onChange.mock.calls.every(([v]) => v === '' || /^\d{4}-\d{2}-\d{2}$/.test(v as string))).toBe(true);
    expect(onChange).not.toHaveBeenCalledWith('2026-03-03');
  });
});

describe('LookupWidget', () => {
  const options: LookupOption[] = [
    { id: 'c-1', label: 'Acme OÜ', detail: '12345678' },
    { id: 'c-2', label: 'Acorn AS', detail: '87654321' },
    { id: 'c-3', label: 'Beta AS' },
  ];
  const search = () =>
    vi.fn(async (text: string) => options.filter((o) => o.label.toLowerCase().startsWith(text.toLowerCase())));

  it('is a combobox that searches asynchronously and lists options in a listbox', async () => {
    const searchFn = search();
    const { user } = renderIn(<LookupWidget id="customer" label="Customer" value={null} onChange={vi.fn()} search={searchFn} />);
    const combo = screen.getByRole('combobox', { name: /^Customer/ });
    expect(combo).toHaveAttribute('aria-expanded', 'false');

    await user.type(combo, 'Ac');
    await waitFor(() => expect(searchFn).toHaveBeenLastCalledWith('Ac'));
    const listbox = await screen.findByRole('listbox');
    const found = within(listbox).getAllByRole('option');
    expect(found).toHaveLength(2);
    expect(found[0]).toHaveTextContent('Acme OÜ');
    expect(found[1]).toHaveTextContent('Acorn AS');
    expect(combo).toHaveAttribute('aria-expanded', 'true');
  });

  it('ArrowDown + Enter picks the first option', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<LookupWidget id="customer" label="Customer" value={null} onChange={onChange} search={search()} />);
    const combo = screen.getByRole('combobox', { name: /^Customer/ });
    await user.type(combo, 'Ac');
    await screen.findByRole('listbox');
    await user.keyboard('{ArrowDown}{Enter}');
    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith(options[0]);
  });

  it('ArrowDown twice + Enter picks the second option', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<LookupWidget id="customer" label="Customer" value={null} onChange={onChange} search={search()} />);
    await user.type(screen.getByRole('combobox', { name: /^Customer/ }), 'Ac');
    await screen.findByRole('listbox');
    await user.keyboard('{ArrowDown}{ArrowDown}{Enter}');
    expect(onChange).toHaveBeenCalledWith(options[1]);
  });

  it('clicking an option picks it', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<LookupWidget id="customer" label="Customer" value={null} onChange={onChange} search={search()} />);
    await user.type(screen.getByRole('combobox', { name: /^Customer/ }), 'Ac');
    await user.click(await screen.findByRole('option', { name: /Acorn AS/ }));
    expect(onChange).toHaveBeenCalledWith(options[1]);
  });

  it('Escape closes the listbox without changing the value', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<LookupWidget id="customer" label="Customer" value={null} onChange={onChange} search={search()} />);
    const combo = screen.getByRole('combobox', { name: /^Customer/ });
    await user.type(combo, 'Ac');
    await screen.findByRole('listbox');
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('listbox')).not.toBeInTheDocument());
    expect(combo).toHaveAttribute('aria-expanded', 'false');
    expect(onChange).not.toHaveBeenCalled();
  });
});
