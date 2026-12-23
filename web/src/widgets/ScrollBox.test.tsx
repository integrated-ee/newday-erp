import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { givenScrolling, givenSizes as sizes, stopScrolling } from '../test/scrolling';
import { ScrollBox } from './ScrollBox';

// #955: Safari's keyboard cannot reach a box that scrolls. While a box scrolls and has no control inside, it is a Tab stop
// with a role and a name. jsdom has no layout, so the sizes are given here; e2e/page-width.spec.ts checks the real pages.

/** Stands in for ResizeObserver: knows what is observed, and says that the sizes changed when told to. */
class Sizes {
  static all: Sizes[] = [];
  observed = new Set<Element>();
  disconnected = false;
  constructor(readonly changed: () => void) {
    Sizes.all.push(this);
  }
  observe(element: Element) {
    this.observed.add(element);
  }
  disconnect() {
    this.disconnected = true;
  }
}

/** The sizes are now others, and the observers that still observe `element` are told. */
function resize(element: Element, to: { content: number; box: number }) {
  sizes(to);
  act(() => Sizes.all.filter((o) => !o.disconnected && o.observed.has(element)).forEach((o) => o.changed()));
}

beforeEach(() => {
  Sizes.all = [];
  vi.stubGlobal('ResizeObserver', Sizes);
  givenScrolling('.grid-scroll');
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  stopScrolling();
});

const table = (cell: React.ReactNode, props: React.ComponentProps<'table'> = {}, caption?: string) => (
  <table {...props}>
    {caption !== undefined && <caption>{caption}</caption>}
    <tbody>
      <tr>
        <td>{cell}</td>
      </tr>
    </tbody>
  </table>
);

describe('a box that scrolls and has no control inside', () => {
  beforeEach(() => sizes({ content: 900, box: 300 }));

  it.each([
    ['its caption', table('1', {}, 'Accounts'), undefined],
    ['its label', table('1', { 'aria-label': 'Accounts' }), undefined],
    ['the label given', table('1'), 'Accounts'],
  ])('is a Tab stop, a region named by %s', (_from, content, label) => {
    render(<ScrollBox label={label}>{content}</ScrollBox>);

    expect(screen.getByRole('region', { name: 'Accounts' })).toHaveAttribute('tabindex', '0');
  });

  it('is named by the heading that names the table', () => {
    render(
      <>
        <h2 id="title">Accounts</h2>
        <ScrollBox>{table('1', { 'aria-labelledby': 'title' })}</ScrollBox>
      </>,
    );

    expect(screen.getByRole('region', { name: 'Accounts' })).toHaveAttribute('tabindex', '0');
  });

  it('has no use for a control that cannot take the focus', () => {
    render(
      <ScrollBox label="Accounts">
        {table(
          <>
            <button type="button" disabled>
              Save
            </button>
            <a href="/x" tabIndex={-1}>
              Link
            </a>
          </>,
        )}
      </ScrollBox>,
    );

    expect(screen.getByRole('region', { name: 'Accounts' })).toBeInTheDocument();
  });
});

const stops = () => document.querySelectorAll('.grid-scroll[tabindex], .grid-scroll[role]');

it.each([
  ['a link', <a href="/x">Link</a>],
  ['a button', <button type="button">Explain</button>],
  ['an input', <input aria-label="Amount" />],
])('a box with %s inside is no Tab stop of its own', (_what, control) => {
  sizes({ content: 900, box: 300 });
  render(<ScrollBox label="Accounts">{table(control)}</ScrollBox>);

  expect(stops()).toHaveLength(0);
});

it('a box that does not scroll is no Tab stop, and becomes one when the window gets too narrow', async () => {
  sizes({ content: 300, box: 300 });
  render(<ScrollBox label="Accounts">{table('1')}</ScrollBox>);
  expect(stops()).toHaveLength(0);

  resize(document.querySelector('.grid-scroll')!, { content: 300, box: 200 });

  expect(await screen.findByRole('region', { name: 'Accounts' })).toHaveAttribute('tabindex', '0');
});

it('a box without a scroll style is no Tab stop, however wide its table is', () => {
  sizes({ content: 900, box: 300 });
  render(
    <ScrollBox className="table-scroll" label="Accounts">
      {table('1')}
    </ScrollBox>,
  );

  expect(document.querySelector('.table-scroll')).not.toHaveAttribute('tabindex');
});

const region = () => screen.queryByRole('region', { name: 'Accounts' });

it('a region is none once its table fits', () => {
  sizes({ content: 900, box: 300 });
  render(<ScrollBox label="Accounts">{table('1')}</ScrollBox>);
  expect(region()).toBeInTheDocument();

  resize(document.querySelector('table')!, { content: 300, box: 300 });

  expect(stops()).toHaveLength(0);
});

it('observes the box and its table, also a new table, until it goes', async () => {
  sizes({ content: 300, box: 300 });
  const { rerender, unmount } = render(
    <ScrollBox label="Accounts">
      <table key="a" />
    </ScrollBox>,
  );
  const [observer] = Sizes.all;
  expect([...observer!.observed]).toEqual([document.querySelector('.grid-scroll'), document.querySelector('table')]);

  rerender(
    <ScrollBox label="Accounts">
      <table key="b" />
    </ScrollBox>,
  );
  await waitFor(() => expect(observer!.observed).toContain(document.querySelector('table')));

  unmount();
  expect(Sizes.all.every((o) => o.disconnected)).toBe(true);
});

/** A cell that changes by itself: the box is not rendered again. */
let change = (_cell: React.ReactNode) => {};
function Cell({ first }: { first: React.ReactNode }) {
  const [cell, setCell] = useState(first);
  change = setCell;
  return cell;
}

describe('a cell that changes without the box', () => {
  beforeEach(() => sizes({ content: 900, box: 300 }));

  it('a button that appears makes the box no stop', async () => {
    render(<ScrollBox label="Accounts">{table(<Cell first="1" />)}</ScrollBox>);
    expect(region()).toBeInTheDocument();
    act(() => change(<button type="button">Explain</button>));
    await waitFor(() => expect(stops()).toHaveLength(0));
  });

  it('a button that is disabled makes the box a stop', async () => {
    render(<ScrollBox label="Accounts">{table(<Cell first={<button type="button">Explain</button>} />)}</ScrollBox>);
    expect(stops()).toHaveLength(0);
    act(() =>
      change(
        <button type="button" disabled>
          Explain
        </button>,
      ),
    );
    await waitFor(() => expect(region()).toHaveAttribute('tabindex', '0'));
  });

  it('new rows that are too wide make the box a stop', async () => {
    sizes({ content: 300, box: 300 });
    render(<ScrollBox label="Accounts">{table(<Cell first="1" />)}</ScrollBox>);
    expect(stops()).toHaveLength(0);
    sizes({ content: 900, box: 300 });
    act(() => change(<span>A much longer text</span>));
    await waitFor(() => expect(region()).toHaveAttribute('tabindex', '0'));
  });
});

describe('a box that has the focus', () => {
  const given = async () => {
    sizes({ content: 900, box: 300 });
    const user = userEvent.setup();
    render(
      <>
        <ScrollBox label="Accounts">{table(<Cell first="1" />)}</ScrollBox>
        <button type="button">After</button>
      </>,
    );
    await user.tab();
    expect(region()).toHaveFocus();
    return user;
  };

  it('keeps it when the table begins to fit, and is no stop once the person has left', async () => {
    const user = await given();

    resize(document.querySelector('table')!, { content: 300, box: 300 });

    expect(region()).toHaveFocus();
    await user.tab();
    expect(screen.getByRole('button', { name: 'After' })).toHaveFocus();
    expect(stops()).toHaveLength(0);
  });

  it('keeps it when a control arrives, and Tab goes to the control', async () => {
    const user = await given();

    await act(async () => change(<button type="button">Explain</button>));

    expect(region()).toHaveFocus();
    await user.tab();
    expect(screen.getByRole('button', { name: 'Explain' })).toHaveFocus();
    expect(stops()).toHaveLength(0);
  });
});
