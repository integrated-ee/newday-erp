import { screen, waitFor, within } from '@testing-library/react';
import { customerList, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';

// docs/specs/slice-1-hardening.md H14 (#232): a list keeps loading while the server says more rows
// follow (X-Next-After), so customer 101 and the newest invoices are reachable. "Show more" is the
// simplest control the catalog already has (a button); it disappears after the last page.

const customers = (from: number, to: number) =>
  Array.from({ length: to - from + 1 }, (_, i) => {
    const n = String(from + i).padStart(3, '0');
    return { id: `cust-${n}`, name: `Customer ${n}` };
  });

const dataRows = () => within(screen.getByRole('table')).getAllByRole('row').filter((r) => within(r).queryAllByRole('cell').length > 0);

describe('GridViewRenderer: further pages (H14)', () => {
  it('shows the first 100 rows, then "Show more" loads page 2 with after = the cursor and appends it', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_name, _company, _filter, after) =>
      after === undefined ? { rows: customers(1, 100), nextAfter: 'cursor-100' } : { rows: customers(101, 101), nextAfter: null },
    );
    const { user } = renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');

    await screen.findByRole('cell', { name: 'Customer 100' });
    expect(dataRows()).toHaveLength(100);
    expect(screen.queryByRole('cell', { name: 'Customer 101' })).not.toBeInTheDocument();
    const first = client.queryPage.mock.calls[0]!;
    expect(first[0]).toBe('customer.list');
    expect(first[1]).toBe('co-1');
    expect(first[3]).toBeUndefined();

    await user.click(screen.getByRole('button', { name: 'Show more' }));

    expect(await screen.findByRole('cell', { name: 'Customer 101' })).toBeInTheDocument();
    expect(client.queryPage).toHaveBeenCalledTimes(2);
    const second = client.queryPage.mock.calls[1]!;
    expect(second[0]).toBe('customer.list');
    expect(second[3]).toBe('cursor-100');
    // Appended, in the server's order, nothing lost or repeated.
    const names = dataRows().map((r) => within(r).getAllByRole('cell').map((c) => c.textContent?.trim()));
    expect(names).toHaveLength(101);
    expect(names.flat().filter((t) => t?.startsWith('Customer '))).toEqual(customers(1, 101).map((c) => c.name));
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('a list that fits one page offers no "Show more"', async () => {
    const client = fakeClient();
    client.queryPage.mockResolvedValue({ rows: customers(1, 3), nextAfter: null });
    renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByRole('cell', { name: 'Customer 003' });
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('keeps the server\'s order (newest invoices first) and does not re-sort', async () => {
    const client = fakeClient();
    const rows = [
      { id: 'cust-b', name: 'Zeta OÜ' },
      { id: 'cust-a', name: 'Alfa OÜ' },
    ];
    client.queryPage.mockResolvedValue({ rows, nextAfter: null });
    renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByRole('cell', { name: 'Alfa OÜ' });
    const shown = dataRows().map((r) => (within(r).queryByRole('cell', { name: /OÜ$/ })?.textContent ?? '').trim());
    expect(shown).toEqual(['Zeta OÜ', 'Alfa OÜ']);
  });

  it('Estonian: "Näita rohkem"', async () => {
    const client = fakeClient();
    client.queryPage.mockResolvedValue({ rows: customers(1, 100), nextAfter: 'c' });
    renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'et');
    await screen.findByRole('cell', { name: 'Customer 100' });
    expect(screen.getByRole('button', { name: 'Näita rohkem' })).toBeInTheDocument();
  });

  it('"Show more" is not offered twice for the same page while it loads', async () => {
    const client = fakeClient();
    let release!: () => void;
    const gate = new Promise<void>((r) => (release = r));
    client.queryPage.mockImplementation(async (_n, _c, _f, after) => {
      if (after === undefined) return { rows: customers(1, 100), nextAfter: 'cursor-100' };
      await gate;
      return { rows: customers(101, 101), nextAfter: null };
    });
    const { user } = renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByRole('cell', { name: 'Customer 100' });
    const more = screen.getByRole('button', { name: 'Show more' });
    await user.click(more);
    if (screen.queryByRole('button', { name: 'Show more' })) {
      await user.click(screen.getByRole('button', { name: 'Show more' })).catch(() => undefined);
    }
    release();
    await screen.findByRole('cell', { name: 'Customer 101' });
    await waitFor(() => expect(dataRows()).toHaveLength(101));
    expect(client.queryPage.mock.calls.filter((c) => c[3] === 'cursor-100')).toHaveLength(1);
  });
});

describe('GridViewRenderer: a failed page, then a retry that works (review minor 7)', () => {
  it('clears the failure notice once "Show more" succeeds', async () => {
    const client = fakeClient();
    let attempts = 0;
    client.queryPage.mockImplementation(async (_n, _c, _f, after) => {
      if (after === undefined) return { rows: customers(1, 100), nextAfter: 'cursor-100' };
      attempts++;
      if (attempts === 1) throw new Error('network');
      return { rows: customers(101, 101), nextAfter: null };
    });
    const { user } = renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByRole('cell', { name: 'Customer 100' });

    await user.click(screen.getByRole('button', { name: 'Show more' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Show more' }));
    expect(await screen.findByRole('cell', { name: 'Customer 101' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
