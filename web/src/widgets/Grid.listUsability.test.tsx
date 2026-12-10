import { fireEvent, screen, within } from '@testing-library/react';
import { renderIn } from '../test/render';
import { Grid } from './Grid';
import type { GridColumn } from './types';

// docs/specs/slice-4/list-usability.md LU56, LU57 (#245) in the shared grid: the first cell of a row is a real link,
// so Ctrl+click and the middle button open the record in a new tab; the rows are one Tab stop with the arrow keys,
// Home, End and Enter. Today rows are `<tr onClick>` and every row is two Tab stops (the row and its amount button).

const rows = [
  { id: 'SI-3', number: 'SI-3', customerName: 'Saare Kala OÜ', total: '30.00' },
  { id: 'SI-2', number: 'SI-2', customerName: 'Aknad ja Uksed AS', total: '20.00' },
  { id: 'SI-1', number: 'SI-1', customerName: 'Põhja Puit OÜ', total: '10.00' },
];

const columns: GridColumn[] = [
  { key: 'number', label: 'Number', kind: 'text' },
  { key: 'customerName', label: 'Customer', kind: 'text' },
  // An explainable amount: a button inside the cell, as the list renderer makes it.
  { key: 'total', label: 'Total', kind: 'money', currency: 'EUR', render: (row) => <button type="button">{String(row.total)}</button> },
];

const href = (row: Record<string, unknown>) => `/records/sales-invoice/${encodeURIComponent(String(row.id))}`;

function renderGrid(options: { linked?: boolean } = {}) {
  const onRowActivate = vi.fn();
  const utils = renderIn(
    <>
      <button type="button">Before</button>
      <Grid
        caption="Sales invoices"
        columns={columns}
        rows={rows}
        rowKey={(row) => String(row.id)}
        onRowActivate={onRowActivate}
        {...(options.linked === false ? {} : { rowHref: href })}
      />
      <button type="button">After</button>
    </>,
  );
  const dataRows = within(screen.getByRole('grid')).getAllByRole('row').slice(1);
  return { ...utils, onRowActivate, dataRows };
}

afterEach(() => {
  vi.restoreAllMocks();
});

describe('Grid: rows are links (LU56)', () => {
  it('makes the first cell of each row a link to the record, and no other cell', () => {
    const { dataRows } = renderGrid();

    expect(within(dataRows[0]!).getByRole('link', { name: 'SI-3' })).toHaveAttribute('href', '/records/sales-invoice/SI-3');
    expect(within(dataRows[2]!).getByRole('link', { name: 'SI-1' })).toHaveAttribute('href', '/records/sales-invoice/SI-1');
    dataRows.forEach((row) => expect(within(row).getAllByRole('link')).toHaveLength(1));
    // The link is in the first cell, not wrapped around the row.
    const firstCell = within(dataRows[1]!).getAllByRole('gridcell')[0]!;
    expect(within(firstCell).getByRole('link', { name: 'SI-2' })).toBeInTheDocument();
  });

  it('a plain click on the link opens the record in the app once and keeps the browser from loading the page', () => {
    const { dataRows, onRowActivate } = renderGrid();
    const link = within(dataRows[1]!).getByRole('link', { name: 'SI-2' });

    const notPrevented = fireEvent.click(link, { button: 0 });

    expect(notPrevented).toBe(false);
    expect(onRowActivate).toHaveBeenCalledTimes(1);
    expect(onRowActivate).toHaveBeenCalledWith(rows[1]);
  });

  it.each([
    ['Ctrl', { ctrlKey: true }],
    ['Cmd', { metaKey: true }],
    ['Shift', { shiftKey: true }],
  ])('%s+click on the link is left to the browser (a new tab) and does not also open the record in the app', (_name, modifiers) => {
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    const { dataRows, onRowActivate } = renderGrid();
    const link = within(dataRows[1]!).getByRole('link', { name: 'SI-2' });

    const notPrevented = fireEvent.click(link, { button: 0, ...modifiers });

    expect(notPrevented).toBe(true);
    expect(onRowActivate).not.toHaveBeenCalled();
    // The browser opens the tab from the href; the grid must not open a second one.
    expect(open).not.toHaveBeenCalled();
  });

  it('a middle click on the link is left to the browser and does not open the record in the app', () => {
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    const { dataRows, onRowActivate } = renderGrid();
    const link = within(dataRows[0]!).getByRole('link', { name: 'SI-3' });

    fireEvent.mouseDown(link, { button: 1 });
    fireEvent.mouseUp(link, { button: 1 });
    const notPrevented = fireEvent(link, new MouseEvent('auxclick', { bubbles: true, cancelable: true, button: 1 }));

    expect(notPrevented).toBe(true);
    expect(onRowActivate).not.toHaveBeenCalled();
    expect(open).not.toHaveBeenCalled();
  });

  it('Ctrl+click or a middle click elsewhere on the row opens the record\'s address in a new tab, not in the app', () => {
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    const { dataRows, onRowActivate } = renderGrid();
    const customerCell = within(dataRows[2]!).getByRole('gridcell', { name: 'Põhja Puit OÜ' });

    fireEvent.click(customerCell, { button: 0, ctrlKey: true });
    fireEvent(within(dataRows[1]!).getByRole('gridcell', { name: 'Aknad ja Uksed AS' }), new MouseEvent('auxclick', { bubbles: true, cancelable: true, button: 1 }));

    expect(onRowActivate).not.toHaveBeenCalled();
    expect(open).toHaveBeenCalledTimes(2);
    expect(open.mock.calls[0]![0]).toBe('/records/sales-invoice/SI-1');
    expect(open.mock.calls[0]![1]).toBe('_blank');
    expect(open.mock.calls[1]![0]).toBe('/records/sales-invoice/SI-2');
  });

  it('a plain click elsewhere on the row still opens the record in the app', () => {
    const { dataRows, onRowActivate } = renderGrid();

    fireEvent.click(within(dataRows[2]!).getByRole('gridcell', { name: 'Põhja Puit OÜ' }), { button: 0 });

    expect(onRowActivate).toHaveBeenCalledWith(rows[2]);
  });

  it('without an address the rows have no links', () => {
    const { dataRows } = renderGrid({ linked: false });

    dataRows.forEach((row) => expect(within(row).queryByRole('link')).not.toBeInTheDocument());
  });
});

describe('Grid: one Tab stop, arrow keys between rows (LU57)', () => {
  const tabIndexes = (dataRows: HTMLElement[]) => dataRows.map((r) => r.getAttribute('tabindex'));

  it('only one row is a Tab stop; the links and buttons inside rows are not', () => {
    const { dataRows } = renderGrid();

    expect(tabIndexes(dataRows)).toEqual(['0', '-1', '-1']);
    dataRows.forEach((row) => {
      within(row).getAllByRole('link').forEach((link) => expect(link).toHaveAttribute('tabindex', '-1'));
      within(row).getAllByRole('button').forEach((button) => expect(button).toHaveAttribute('tabindex', '-1'));
    });
  });

  it('Tab enters the list at the first row and the next Tab leaves it', async () => {
    const { user, dataRows } = renderGrid();
    screen.getByRole('button', { name: 'Before' }).focus();

    await user.tab();
    expect(dataRows[0]).toHaveFocus();

    await user.tab();
    expect(screen.getByRole('button', { name: 'After' })).toHaveFocus();
  });

  it('↓ and ↑ move between rows and stop at the ends; Home and End go to the first and last row', async () => {
    const { user, dataRows } = renderGrid();
    screen.getByRole('button', { name: 'Before' }).focus();
    await user.tab();

    await user.keyboard('{ArrowDown}');
    expect(dataRows[1]).toHaveFocus();
    expect(tabIndexes(dataRows)).toEqual(['-1', '0', '-1']);

    await user.keyboard('{ArrowDown}{ArrowDown}{ArrowDown}');
    expect(dataRows[2]).toHaveFocus();

    await user.keyboard('{ArrowUp}');
    expect(dataRows[1]).toHaveFocus();

    await user.keyboard('{Home}');
    expect(dataRows[0]).toHaveFocus();
    await user.keyboard('{ArrowUp}');
    expect(dataRows[0]).toHaveFocus();

    await user.keyboard('{End}');
    expect(dataRows[2]).toHaveFocus();
  });

  it('Enter opens the focused row', async () => {
    const { user, dataRows, onRowActivate } = renderGrid();
    screen.getByRole('button', { name: 'Before' }).focus();
    await user.tab();
    await user.keyboard('{ArrowDown}');
    expect(dataRows[1]).toHaveFocus();

    await user.keyboard('{Enter}');

    expect(onRowActivate).toHaveBeenCalledTimes(1);
    expect(onRowActivate).toHaveBeenCalledWith(rows[1]);
  });

  it('coming back with Shift+Tab returns to the row last focused', async () => {
    const { user, dataRows } = renderGrid();
    screen.getByRole('button', { name: 'Before' }).focus();
    await user.tab();
    await user.keyboard('{End}');
    await user.tab();
    expect(screen.getByRole('button', { name: 'After' })).toHaveFocus();

    await user.tab({ shift: true });

    expect(dataRows[2]).toHaveFocus();
  });

  it('arrow keys do not scroll the page while a row has focus', () => {
    const { dataRows } = renderGrid();
    dataRows[0]!.focus();

    const notPrevented = fireEvent.keyDown(dataRows[0]!, { key: 'ArrowDown' });

    expect(notPrevented).toBe(false);
    expect(dataRows[1]).toHaveFocus();
  });
});

describe('Grid: ARIA grid semantics (LU66, LU67)', () => {
  it('a list whose rows open something is a grid of rows, column headers and grid cells', () => {
    const { dataRows } = renderGrid();
    const grid = screen.getByRole('grid');

    expect(within(grid).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Number', 'Customer', 'Total (EUR)']);
    expect(dataRows).toHaveLength(3);
    dataRows.forEach((row) => expect(within(row).getAllByRole('gridcell')).toHaveLength(3));
  });

  it('a read-only grid (rows open nothing) stays a plain table', () => {
    renderIn(<Grid caption="Lines" columns={columns} rows={rows} rowKey={(row) => String(row.id)} />);

    expect(screen.getByRole('table')).toBeInTheDocument();
    expect(screen.queryByRole('grid')).not.toBeInTheDocument();
  });

  it('the active row is kept by key in React state: a new row above it does not steal the Tab stop', async () => {
    // A roving tabindex written into the DOM leaves the re-rendered first row at tabindex 0 next to the active one.
    const onRowActivate = vi.fn();
    const props = { caption: 'Sales invoices', columns, rowKey: (row: Record<string, unknown>) => String(row.id), onRowActivate, rowHref: href };
    const { user, rerender } = renderIn(<Grid {...props} rows={rows} />);
    const first = () => within(screen.getByRole('grid')).getAllByRole('row').slice(1);
    first()[0]!.focus();
    await user.keyboard('{ArrowDown}');
    expect(first()[1]).toHaveFocus();

    rerender(<Grid {...props} rows={[{ id: 'SI-4', number: 'SI-4', customerName: 'Uus OÜ', total: '40.00' }, ...rows]} />);

    const now = first();
    expect(now.map((r) => r.getAttribute('tabindex'))).toEqual(['-1', '-1', '0', '-1']);
    expect(within(now[2]!).getByRole('link', { name: 'SI-2' })).toBeInTheDocument();
  });

  it('Enter on a row with an address but no open handler (a related list) follows the row\'s link', async () => {
    const { user } = renderIn(<Grid caption="Credit memos" columns={columns} rows={rows} rowKey={(row) => String(row.id)} rowHref={href} />);
    const dataRows = within(screen.getByRole('grid')).getAllByRole('row').slice(1);
    const link = within(dataRows[1]!).getByRole('link', { name: 'SI-2' });
    const clicks: string[] = [];
    link.addEventListener('click', (e) => {
      clicks.push((e.currentTarget as HTMLAnchorElement).getAttribute('href') ?? '');
      e.preventDefault();
    });
    expect(dataRows[0]).toHaveAttribute('tabindex', '0');

    dataRows[0]!.focus();
    await user.keyboard('{ArrowDown}{Enter}');

    expect(clicks).toEqual(['/records/sales-invoice/SI-2']);
  });
});
