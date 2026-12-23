import { screen, waitFor } from '@testing-library/react';
import { fakeClient, salesPostInvoice } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// Review of #934: removing a line with its trash button puts the cursor where Ctrl+Delete puts it (spec form-usability F27).
// The button goes with its line, so the focus fell back to the page.

const line = (description: string) => ({ description, quantity: '1', unitPrice: '1' });

function given(...descriptions: string[]) {
  return renderIn(
    <FormRenderer
      command={salesPostInvoice}
      client={fakeClient()}
      companyId="demo"
      simulateDelay={0}
      initialValues={{ lines: descriptions.map(line) }}
    />,
  );
}

const descriptions = () => screen.queryAllByLabelText(/^Description/) as HTMLInputElement[];

for (const [how, remove] of [
  ['the trash button', async (user: ReturnType<typeof given>['user'], n: number) => user.click(screen.getByRole('button', { name: `Remove line ${n}` }))],
  [
    'Ctrl+Delete',
    async (user: ReturnType<typeof given>['user'], n: number) => {
      await user.click(descriptions()[n - 1]!);
      await user.keyboard('{Control>}{Delete}{/Control}');
    },
  ],
] as const) {
  describe(`removing a line with ${how}`, () => {
    it('from the middle: the cursor is in the line that took its place', async () => {
      const { user } = given('One', 'Two', 'Three');
      await remove(user, 2);
      await waitFor(() => expect(descriptions().map((d) => d.value)).toEqual(['One', 'Three']));
      expect(descriptions()[1]).toHaveFocus();
    });

    it('the last one: the cursor is in the line above', async () => {
      const { user } = given('One', 'Two');
      await remove(user, 2);
      await waitFor(() => expect(descriptions().map((d) => d.value)).toEqual(['One']));
      expect(descriptions()[0]).toHaveFocus();
    });

    it('the only one: the focus is on Add line', async () => {
      const { user } = given('One');
      await remove(user, 1);
      await waitFor(() => expect(descriptions()).toHaveLength(0));
      expect(screen.getByRole('button', { name: 'Add line' })).toHaveFocus();
    });
  });
}
