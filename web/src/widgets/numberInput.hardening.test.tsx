import { useState } from 'react';
import { screen } from '@testing-library/react';
import type { Locale } from '../contracts/types';
import { describedByText } from '../test/fixtures';
import { renderIn } from '../test/render';
import { MoneyWidget, NumberWidget } from './index';

// docs/specs/slice-1-hardening.md §1 (#234), on the widgets a person types into: a unit price of
// "0,125" in the English UI is 0.125, a quantity of "1,500" is refused as ambiguous with both readings
// offered, and a value the app itself displayed is never refused when the field is left unchanged.

function Controlled(props: { onChange: (v: string) => void; onValidity?: (valid: boolean) => void; initial?: string; money?: boolean; scale?: number }) {
  const [value, setValue] = useState(props.initial ?? '');
  const common = {
    id: 'f',
    label: props.money ? 'Unit price' : 'Quantity',
    value,
    onChange: (v: string) => {
      setValue(v);
      props.onChange(v);
    },
    ...(props.onValidity ? { onInputValidity: props.onValidity } : {}),
  };
  return props.money ? (
    <MoneyWidget {...common} currency="EUR" />
  ) : (
    <NumberWidget {...common} {...(props.scale !== undefined ? { scale: props.scale } : {})} />
  );
}

async function typeAndLeave(text: string, locale: Locale, options: { money?: boolean; initial?: string } = {}) {
  const onChange = vi.fn();
  const onValidity = vi.fn();
  const { user } = renderIn(<Controlled onChange={onChange} onValidity={onValidity} {...options} />, locale);
  const input = screen.getByLabelText(options.money ? /^Unit price/ : /^Quantity/);
  await user.click(input);
  await user.clear(input);
  await user.type(input, text);
  await user.tab();
  return { input, onChange, onValidity, user };
}

describe('H1: "0,125" in the English UI', () => {
  it('a unit price "0,125" is 0.125 and shows as "0.125", not 125.00', async () => {
    const { input, onChange } = await typeAndLeave('0,125', 'en', { money: true });
    expect(onChange).toHaveBeenLastCalledWith('0.125');
    expect(onChange).not.toHaveBeenCalledWith('125');
    expect(input).toHaveValue('0.125');
  });

  it('a quantity "1,5" is 1.5', async () => {
    const { onChange } = await typeAndLeave('1,5', 'en');
    expect(onChange).toHaveBeenLastCalledWith('1.5');
  });
});

describe('H4: an ambiguous quantity is refused on the field', () => {
  it.each([
    ['1,500', '1.5', '1500'],
    ['12,345', '12.345', '12345'],
  ])('en: %j is refused; the message names both readings %s and %s; the value never reaches the form', async (text, small, large) => {
    const { input, onChange, onValidity } = await typeAndLeave(text, 'en');
    expect(onChange).not.toHaveBeenCalled();
    expect(onValidity).toHaveBeenLastCalledWith(false);
    expect(input).toHaveAttribute('aria-invalid', 'true');
    expect(input).toHaveValue(text); // keeps what the person typed so they can fix it
    const message = describedByText(input);
    expect(message).toContain(small);
    expect(message).toContain(large);
    // Not the generic syntax message: the person typed a number, just not an unambiguous one.
    expect(message).not.toContain('Enter a number.');
  });

  it('after the refusal, typing "1.5" is accepted and the error goes away', async () => {
    const { input, onChange, onValidity, user } = await typeAndLeave('1,500', 'en');
    await user.click(input);
    await user.clear(input);
    await user.type(input, '1.5');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('1.5');
    expect(onValidity).toHaveBeenLastCalledWith(true);
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
  });

  it('et: "1,500" is the decimal 1.5 (Estonian groups with spaces)', async () => {
    const { input, onChange } = await typeAndLeave('1,500', 'et');
    expect(onChange).toHaveBeenLastCalledWith('1.500');
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
  });
});

describe('H3: both separators, the last is the decimal one', () => {
  it.each<[Locale, string]>([
    ['en', '1,500.25'],
    ['en', '1.500,25'],
    ['et', '1.500,25'],
    ['et', '1 500,25'],
  ])('%s: %j is 1500.25', async (locale, text) => {
    const { onChange } = await typeAndLeave(text, locale, { money: true });
    expect(onChange).toHaveBeenLastCalledWith('1500.25');
  });
});

describe('H7: a value the app displayed is never refused when left unchanged', () => {
  it('en: a quantity of 1500 shows as "1,500"; focusing and leaving it keeps 1500 without an error', async () => {
    const onChange = vi.fn();
    const onValidity = vi.fn();
    const { user } = renderIn(<Controlled onChange={onChange} onValidity={onValidity} initial="1500" />, 'en');
    const input = screen.getByLabelText(/^Quantity/);
    expect(input).toHaveValue('1,500');
    await user.click(input);
    await user.tab();
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
    expect(onValidity).not.toHaveBeenCalledWith(false);
    expect(onChange.mock.calls.every(([v]) => v === '1500')).toBe(true);
    expect(input).toHaveValue('1,500');
  });

  it('en: a price of 1500.00 shows as "1,500.00" and stays 1500.00', async () => {
    const onChange = vi.fn();
    const { user } = renderIn(<Controlled onChange={onChange} initial="1500.00" money />, 'en');
    const input = screen.getByLabelText(/^Unit price/);
    expect(input).toHaveValue('1,500.00');
    await user.click(input);
    await user.tab();
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
    expect(onChange.mock.calls.every(([v]) => v === '1500.00')).toBe(true);
  });
});
