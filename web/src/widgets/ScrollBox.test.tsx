import { render, screen } from '@testing-library/react';
import { ScrollBox } from './ScrollBox';

// #955: Safari's keyboard cannot reach a box that scrolls. While a box scrolls and has no control inside, it is a Tab stop
// with a role and a name. jsdom has no layout, so the sizes are given here; e2e/page-width.spec.ts checks the real pages.

function sizes({ content, box }: { content: number; box: number }) {
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockReturnValue(content);
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockReturnValue(box);
}

let resized: (() => void)[] = [];

beforeEach(() => {
  resized = [];
  vi.stubGlobal(
    'ResizeObserver',
    class {
      constructor(callback: () => void) {
        resized.push(callback);
      }
      observe() {}
      disconnect() {}
    },
  );
  const style = document.createElement('style');
  style.textContent = '.grid-scroll { overflow-x: auto; overflow-y: auto; }';
  document.head.append(style);
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  document.head.querySelectorAll('style').forEach((s) => s.remove());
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

  sizes({ content: 300, box: 200 });
  resized.forEach((measure) => measure());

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
