import { screen } from '@testing-library/react';
import { useState } from 'react';
import { renderIn } from '../test/render';
import { MultiLookupWidget } from './MultiLookupWidget';
import type { LookupOption } from './types';

// #474 (from the review of PR #472): after removing a tag, keyboard focus is lost (it falls to the page). It must move
// to the next tag, or to the input when there is no next tag. "The next tag" is read as the tag that followed the
// removed one; its remove button is the tag's focusable part, so focus on that button (or on the tag holding it) counts.

const MARI: LookupOption = { id: 'p-1', label: 'Mari Tamm' };
const JAAN: LookupOption = { id: 'p-2', label: 'Jaan Kask' };
const LIIS: LookupOption = { id: 'p-3', label: 'Liis Mets' };

function Picker({ initial }: { initial: LookupOption[] }) {
  const [value, setValue] = useState<LookupOption[]>(initial);
  return (
    <>
      <MultiLookupWidget id="counted-by" label="Counted by" required value={value} onChange={setValue} search={async () => [MARI, JAAN, LIIS]} />
      <p data-testid="picked">{value.map((v) => v.label).join(', ')}</p>
    </>
  );
}

const remove = (label: string) => screen.getByRole('button', { name: `Remove ${label}` });
const picked = () => screen.getByTestId('picked').textContent;

/** Focus is on the tag of `label`: its remove button, or an element holding that button and no other tag's. */
function expectFocusOnTag(label: string, others: string[]) {
  const focused = document.activeElement;
  expect(focused, 'focus must not fall to the page').not.toBe(document.body);
  const button = remove(label);
  const onTag = focused === button || (focused !== null && focused.contains(button) && others.every((o) => !focused.contains(remove(o))));
  expect(onTag, `focus must be on the tag ${label}, not on ${focused?.outerHTML.slice(0, 120)}`).toBe(true);
}

describe('#474 MultiLookupWidget: focus after removing a tag', () => {
  it('removing the first of three tags with the keyboard moves focus to the next tag', async () => {
    const { user } = renderIn(<Picker initial={[MARI, JAAN, LIIS]} />);

    remove('Mari Tamm').focus();
    await user.keyboard('{Enter}');

    expect(picked()).toBe('Jaan Kask, Liis Mets');
    expectFocusOnTag('Jaan Kask', ['Liis Mets']);
  });

  it('removing a middle tag with a click moves focus to the tag after it', async () => {
    const { user } = renderIn(<Picker initial={[MARI, JAAN, LIIS]} />);

    await user.click(remove('Jaan Kask'));

    expect(picked()).toBe('Mari Tamm, Liis Mets');
    expectFocusOnTag('Liis Mets', ['Mari Tamm']);
  });

  it('removing the last tag moves focus to the input', async () => {
    const { user } = renderIn(<Picker initial={[MARI, JAAN, LIIS]} />);

    remove('Liis Mets').focus();
    await user.keyboard('{Enter}');

    expect(picked()).toBe('Mari Tamm, Jaan Kask');
    expect(document.activeElement).toBe(screen.getByRole('combobox', { name: /Counted by/ }));
  });

  it('removing the only tag moves focus to the input', async () => {
    const { user } = renderIn(<Picker initial={[MARI]} />);

    remove('Mari Tamm').focus();
    await user.keyboard('{Enter}');

    expect(picked()).toBe('');
    expect(document.activeElement).toBe(screen.getByRole('combobox', { name: /Counted by/ }));
  });
});
