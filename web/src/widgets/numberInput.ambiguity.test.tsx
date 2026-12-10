import { useState } from 'react';
import { screen } from '@testing-library/react';
import { describedByText } from '../test/fixtures';
import { renderIn } from '../test/render';
import { NumberWidget } from './index';

// docs/specs/slice-1-hardening.md, decision 3 on H4: in the Estonian UI "1.500" is refused on the field as
// ambiguous (1,5 or 1500), mirroring "1,500" in English; "0.125" is not ambiguous.

function Controlled(props: { onChange: (v: string) => void; onValidity: (valid: boolean) => void }) {
  const [value, setValue] = useState('');
  return (
    <NumberWidget
      id="f"
      label="Quantity"
      value={value}
      onChange={(v) => {
        setValue(v);
        props.onChange(v);
      }}
      onInputValidity={props.onValidity}
    />
  );
}

async function typeAndLeave(text: string) {
  const onChange = vi.fn();
  const onValidity = vi.fn();
  const { user } = renderIn(<Controlled onChange={onChange} onValidity={onValidity} />, 'et');
  const input = screen.getByLabelText(/^Quantity/);
  await user.click(input);
  await user.type(input, text);
  await user.tab();
  return { input, onChange, onValidity };
}

describe('et: "1.500" is ambiguous', () => {
  it('is refused on the field, naming 1,5 and 1500; nothing reaches the form', async () => {
    const { input, onChange, onValidity } = await typeAndLeave('1.500');
    expect(onChange).not.toHaveBeenCalled();
    expect(onValidity).toHaveBeenLastCalledWith(false);
    expect(input).toHaveAttribute('aria-invalid', 'true');
    const message = describedByText(input);
    expect(message).toContain('1,5');
    expect(message).toContain('1500');
  });

  it('"0.125" is 0.125', async () => {
    const { onChange } = await typeAndLeave('0.125');
    expect(onChange).toHaveBeenLastCalledWith('0.125');
  });

  it('"1,500" is the decimal 1.500 (a comma is always decimal in et)', async () => {
    const { onChange } = await typeAndLeave('1,500');
    expect(onChange).toHaveBeenLastCalledWith('1.500');
  });
});

describe('review minor 6: the displayed text typed again is the value it shows', () => {
  it('en: a quantity of 1500 shows "1,500"; typing "1,500" again keeps 1500 without an error', async () => {
    function Shown(props: { onChange: (v: string) => void; onValidity: (valid: boolean) => void }) {
      const [value, setValue] = useState('1500');
      return (
        <NumberWidget
          id="g"
          label="Amount"
          value={value}
          onChange={(v) => {
            setValue(v);
            props.onChange(v);
          }}
          onInputValidity={props.onValidity}
        />
      );
    }
    const onChange = vi.fn();
    const onValidity = vi.fn();
    const { user } = renderIn(<Shown onChange={onChange} onValidity={onValidity} />, 'en');
    const input = screen.getByLabelText(/^Amount/);
    expect(input).toHaveValue('1,500');
    await user.clear(input);
    await user.type(input, '1,500');
    await user.tab();
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
    expect(onValidity).not.toHaveBeenCalledWith(false);
    expect(onChange).not.toHaveBeenCalled();
    expect(input).toHaveValue('1,500');
  });
});

