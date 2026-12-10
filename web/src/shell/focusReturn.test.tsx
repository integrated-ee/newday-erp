import { useState } from 'react';
import { screen, waitFor } from '@testing-library/react';
import type { ExplainTarget } from '../contracts/types';
import { ExplainableAmount } from '../records/ExplainableAmount';
import { ExplainPanel } from '../records/ExplainPanel';
import { PrincipalProvider } from '../records/principals';
import { fakeClient } from '../test/fixtures';
import { allRecords, balanceExplanation, balanceTarget, commandLabel } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { CommandPalette, type PaletteAction } from './CommandPalette';

// Spec form-usability F31, F32 (#240): after closing the palette or the explain panel the focus was on the
// page body, so the person had to click back into the field they were typing in.

describe('F31: closing the palette with Escape gives the focus back', () => {
  const actions: PaletteAction[] = [{ id: 'nav.home', kind: 'navigation', label: { en: 'Home', et: 'Avaleht' }, run: vi.fn() }];

  /** A field in a form; Ctrl+K opens the palette as the app frame does (no trigger button). */
  function Page() {
    const [open, setOpen] = useState(false);
    return (
      <>
        <label>
          Description
          <input
            onKeyDown={(e) => {
              if (e.ctrlKey && e.key.toLowerCase() === 'k') {
                e.preventDefault();
                setOpen(true);
              }
            }}
          />
        </label>
        <CommandPalette open={open} onOpenChange={setOpen} actions={actions} />
      </>
    );
  }

  it('the cursor is back in the field it was in before Ctrl+K', async () => {
    const { user } = renderIn(<Page />);
    const field = screen.getByRole('textbox', { name: 'Description' });
    await user.click(field);
    await user.type(field, 'Consult');

    await user.keyboard('{Control>}k{/Control}');
    await screen.findByRole('dialog');
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(field, 'not the page body').toHaveFocus());
    expect(field).toHaveValue('Consult');
  });
});

describe('F32: closing the explain panel gives the focus back to the amount', () => {
  const client = fakeClient();
  client.explain.mockResolvedValue(balanceExplanation);

  function Record() {
    const [target, setTarget] = useState<ExplainTarget | null>(null);
    return (
      <PrincipalProvider resolve={async () => null}>
        <ExplainableAmount value="372.00" label="Balance" scale={2} onExplain={() => setTarget(balanceTarget)} />
        <button type="button">Something else</button>
        {target && (
          <ExplainPanel
            target={target}
            title="Balance — Põhja Puit OÜ"
            client={client}
            companyId="co-1"
            records={allRecords}
            commandLabel={commandLabel}
            onOpenRecord={vi.fn()}
            onClose={() => setTarget(null)}
          />
        )}
      </PrincipalProvider>
    );
  }

  it.each([['Escape'], ['Close']])('after %s the focus is on "Explain Balance: 372.00"', async (how) => {
    const { user } = renderIn(<Record />);
    const amount = screen.getByRole('button', { name: 'Explain Balance: 372.00' });
    await user.click(amount);
    await screen.findByRole('dialog');

    if (how === 'Escape') await user.keyboard('{Escape}');
    else await user.click(screen.getByRole('button', { name: 'Close' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(amount).toHaveFocus());
  });
});
