import { screen } from '@testing-library/react';
import { renderIn } from '../test/render';
import { ExplainableAmount } from './ExplainableAmount';

// U5: "a posted invoice -> click any amount -> explain panel". The amount itself is the button, so a
// person clicks the number they doubt; its accessible name says what will be explained, so a screen
// reader user hears "Explain Total: 372.00" rather than just "372.00" (visual language: keyboard
// first, plain words).

describe('ExplainableAmount', () => {
  it('is a button showing the formatted amount, named "Explain {label}: {amount}"', () => {
    renderIn(<ExplainableAmount value="372" label="Total" scale={2} onExplain={vi.fn()} />, 'en');
    const button = screen.getByRole('button', { name: 'Explain Total: 372.00' });
    expect(button).toHaveTextContent('372.00');
  });

  it('the currency is added to the accessible name only, not to the visible amount', () => {
    // Visual language: the currency is shown once per column, not in every cell.
    renderIn(<ExplainableAmount value="372.00" label="Balance" scale={2} currency="EUR" onExplain={vi.fn()} />, 'en');
    const button = screen.getByRole('button', { name: 'Explain Balance: 372.00 EUR' });
    expect(button.textContent?.trim()).toBe('372.00');
  });

  it('Estonian: "Selgita – {label}: {amount}" with a decimal comma', () => {
    renderIn(<ExplainableAmount value="372.5" label="Saldo" scale={2} onExplain={vi.fn()} />, 'et');
    const button = screen.getByRole('button', { name: 'Selgita – Saldo: 372,50' });
    expect(button).toHaveTextContent('372,50');
  });

  it('click and Enter call onExplain', async () => {
    const onExplain = vi.fn();
    const { user } = renderIn(<ExplainableAmount value="72.00" label="account 2410" scale={2} onExplain={onExplain} />, 'en');
    const button = screen.getByRole('button', { name: 'Explain account 2410: 72.00' });
    await user.click(button);
    expect(onExplain).toHaveBeenCalledTimes(1);
    button.focus();
    await user.keyboard('{Enter}');
    expect(onExplain).toHaveBeenCalledTimes(2);
  });

  it('shows a negative amount with its sign', () => {
    renderIn(<ExplainableAmount value="-72.00" label="Amount" scale={2} onExplain={vi.fn()} />, 'en');
    expect(screen.getByRole('button', { name: 'Explain Amount: -72.00' })).toHaveTextContent('-72.00');
  });

  it('an empty value shows nothing and offers no button', () => {
    const { container } = renderIn(<ExplainableAmount value="" label="Total" scale={2} onExplain={vi.fn()} />, 'en');
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(container.textContent?.trim()).toBe('');
  });
});
