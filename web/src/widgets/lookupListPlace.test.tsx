import { fireEvent, screen } from '@testing-library/react';
import { renderIn } from '../test/render';
import { LookupWidget } from './index';

// Spec docs/specs/form-usability.md F49 (#1072), written with the implementation: where the list of a picker stands. jsdom has
// no layout, so the field and its list have the places given here, and the list moves by the margin the widget gives it.
// `e2e/wide-lines.spec.ts` measures the real ones.

const WINDOW = 1000;
/** The left edge of the lines and of the box they scroll in; there the list stands without a margin. */
const LINES = 100;
let field = { left: 0, width: 0 };
let listWidth = 0;

beforeEach(() => {
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(WINDOW);
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    if (this.matches('.table-scroll')) return { left: LINES } as DOMRect;
    const { marginLeft, minWidth } = this.style;
    return (this.matches('.lookup-list') ? { left: LINES + parseFloat(marginLeft), width: Math.max(listWidth, parseFloat(minWidth)) } : field) as DOMRect;
  });
});
afterEach(() => vi.restoreAllMocks());

const search = async () => [{ id: 'STANDARD', label: 'STANDARD' }];
const picker = (box: string) => (
  <div className={box}>
    <LookupWidget id="tax" label="Tax category" value={null} onChange={() => {}} search={search} />
  </div>
);

/** Opens the list of a picker; gives its left edge and its width whenever it is asked. */
async function openList(box = '') {
  const { user, rerender } = renderIn(picker(box));
  await user.click(screen.getByRole('button', { name: 'Show options' }));
  await screen.findByRole('option');
  const place = () => {
    const { left, width } = screen.getByRole('listbox').getBoundingClientRect();
    return { left, width };
  };
  return { place, drawAgain: () => rerender(picker(box)) };
}

it.each([
  ['at the left edge of its picker', { left: 300, width: 104 }, 250, { left: 300, width: 250 }],
  ['at least as wide as its picker', { left: 300, width: 280 }, 250, { left: 300, width: 280 }],
  ['further left, when it would leave the window', { left: 880, width: 104 }, 250, { left: 742, width: 250 }],
  ['at the edge of the window, when its picker is outside of it', { left: -60, width: 104 }, 250, { left: 8, width: 250 }],
  ['at the edge of the window, when it is wider than that', { left: 300, width: 104 }, 1100, { left: 8, width: 1100 }],
])('the list stands %s', async (_, at, width, expected) => {
  field = at;
  listWidth = width;
  expect((await openList()).place()).toEqual(expected);
});

it('the list stays at the edge of the lines, when its picker is scrolled out of them to the left', async () => {
  field = { left: -60, width: 104 };
  listWidth = 250;
  expect((await openList('table-scroll')).place()).toEqual({ left: LINES, width: 250 });
});

it('the list goes along with its picker when something scrolls, the window changes or the form is drawn again', async () => {
  field = { left: 300, width: 104 };
  listWidth = 250;
  const { place, drawAgain } = await openList();
  field = { left: 220, width: 104 };
  fireEvent.scroll(screen.getByRole('combobox').parentElement!);
  expect(place()).toEqual({ left: 220, width: 250 });
  field = { left: 500, width: 140 };
  fireEvent(window, new Event('resize'));
  expect(place()).toEqual({ left: 500, width: 250 });
  field = { left: 540, width: 140 };
  drawAgain();
  expect(place()).toEqual({ left: 540, width: 250 });
});
