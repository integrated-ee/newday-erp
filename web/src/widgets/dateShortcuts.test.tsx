import { useState } from 'react';
import { screen } from '@testing-library/react';
import type { Locale } from '../contracts/types';
import { renderIn } from '../test/render';
import { DateWidget } from './index';

// #222: the shared date widget resolves shortcuts when the field loses focus or on Enter, shows the full
// date at once, and hands the command an ISO DateOnly. `today` is the injected company date (2026-11-05
// here), never the test machine's clock. Unknown input keeps the error message, which now also lists the
// shortcuts, in English and Estonian.

function ControlledDate({ onChange, today }: { onChange: (v: string) => void; today: string }) {
  const [value, setValue] = useState('');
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

function setup(locale: Locale, today = '2026-11-05') {
  const onChange = vi.fn();
  const { user } = renderIn(<ControlledDate onChange={onChange} today={today} />, locale);
  const input = screen.getByLabelText(/^Posting date/);
  return { user, input, onChange };
}

/** A shortcut letter standing alone in a message (not the t inside "date" or "nt"). */
const standalone = (letter: string) => new RegExp(`(?<!\\p{L})${letter}(?!\\p{L})`, 'u');

describe('DateWidget shortcuts (#222)', () => {
  it('t + blur shows today in full (en: yyyy-mm-dd) and sends the ISO date', async () => {
    const { user, input, onChange } = setup('en');
    await user.click(input);
    await user.type(input, 't');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-05');
    expect(input).toHaveValue('2026-11-05');
    expect(input).not.toHaveAttribute('aria-invalid', 'true');
    expect(screen.queryByText(/Enter a date/)).not.toBeInTheDocument();
  });

  it('t + blur in Estonian (täna) shows dd.mm.yyyy and sends the ISO date', async () => {
    const { user, input, onChange } = setup('et');
    await user.click(input);
    await user.type(input, 't');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-05');
    expect(input).toHaveValue('05.11.2026');
  });

  it('t + Enter resolves at once, while the field keeps focus', async () => {
    const { user, input, onChange } = setup('en');
    await user.click(input);
    await user.type(input, 't{Enter}');
    expect(input).toHaveFocus();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-05');
    expect(input).toHaveValue('2026-11-05');
  });

  it('+1m from 31 Jan shows 28 Feb and sends 2026-02-28', async () => {
    const { user, input, onChange } = setup('et', '2026-01-31');
    await user.click(input);
    await user.type(input, '+1m');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-02-28');
    expect(input).toHaveValue('28.02.2026');
  });

  it('151126 + blur shows 15.11.2026', async () => {
    const { user, input, onChange } = setup('et');
    await user.click(input);
    await user.type(input, '151126');
    await user.tab();
    expect(onChange).toHaveBeenLastCalledWith('2026-11-15');
    expect(input).toHaveValue('15.11.2026');
  });

  it('unknown input keeps the error (en), which also lists the shortcuts; nothing is sent', async () => {
    const { user, input, onChange } = setup('en');
    await user.click(input);
    await user.type(input, 'tomorrow');
    await user.tab();
    const message = screen.getByText(/^Enter a date, e\.g\. 5\.11\.2026/).textContent ?? '';
    expect(message).toMatch(standalone('t'));
    for (const shortcut of ['+3', '-1', '+1w', '+1m']) expect(message).toContain(shortcut);
    expect(onChange).not.toHaveBeenCalled();
    expect(input).toHaveAttribute('aria-invalid', 'true');
  });

  it('unknown input keeps the error (et), which also lists the shortcuts', async () => {
    const { user, input, onChange } = setup('et');
    await user.click(input);
    await user.type(input, 'homme');
    await user.tab();
    const message = screen.getByText(/^Sisesta kuupäev, nt 5\.11\.2026/).textContent ?? '';
    expect(message).toMatch(standalone('t'));
    expect(message).toContain('+3');
    expect(message).toContain('-1');
    expect(onChange).not.toHaveBeenCalled();
  });
});
