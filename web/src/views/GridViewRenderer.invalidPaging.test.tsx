import { screen, waitFor, within } from '@testing-library/react';
import { ApiError } from '../api/http';
import { customerList, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';

// docs/specs/list-usability-2.md LV59 (re-review m4 of #364): a list's next page can be refused with 400
// query.invalid-paging when the row its cursor points after has left the list meanwhile (LV77), or the cursor belongs to
// another query. The grid then loads the list again from the first page, without a cursor, and shows that page; it never
// shows an error for it, never keeps the stale rows, and never retries the refused cursor.

const customers = (names: string[]) => names.map((name) => ({ id: `cust-${name}`, name }));

const shownNames = () =>
  within(screen.getByRole(screen.queryByRole('grid') ? 'grid' : 'table'))
    .getAllByRole('row')
    .slice(1)
    .map((r) => r.textContent ?? '');

describe('GridViewRenderer: a refused cursor reloads from the first page (LV59)', () => {
  it('on query.invalid-paging asks for page 1 again without after and shows that page only', async () => {
    const client = fakeClient();
    let firstPages = 0;
    client.queryPage.mockImplementation(async (_name, _company, _params, after) => {
      if (after === undefined) {
        firstPages += 1;
        return firstPages === 1
          ? { rows: customers(['Alfa OÜ', 'Beta AS']), nextAfter: 'm2.cursor-after-beta' }
          : { rows: customers(['Alfa OÜ', 'Gamma AS']), nextAfter: null };
      }

      throw new ApiError('The cursor no longer matches the list.', 400, 'query.invalid-paging');
    });
    const { user } = renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByText('Beta AS');

    await user.click(screen.getByRole('button', { name: 'Show more' }));

    await screen.findByText('Gamma AS');
    await waitFor(() => expect(shownNames().some((t) => t.includes('Beta AS'))).toBe(false));
    expect(shownNames().filter((t) => t.includes('Alfa OÜ'))).toHaveLength(1);
    const afters = client.queryPage.mock.calls.map((c) => c[3]);
    expect(afters).toEqual([undefined, 'm2.cursor-after-beta', undefined]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByText('Could not load the rows.')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('another refusal of a next page is still an error and keeps the cursor for a retry', async () => {
    const client = fakeClient();
    client.queryPage.mockImplementation(async (_name, _company, _params, after) => {
      if (after === undefined) return { rows: customers(['Alfa OÜ', 'Beta AS']), nextAfter: 'm2.cursor-after-beta' };
      throw new ApiError('Server error.', 500);
    });
    const { user } = renderIn(<GridViewRenderer query={customerList} client={client} companyId="co-1" currency="EUR" />, 'en');
    await screen.findByText('Beta AS');

    await user.click(screen.getByRole('button', { name: 'Show more' }));

    await waitFor(() => expect(client.queryPage).toHaveBeenCalledTimes(2));
    await new Promise((r) => setTimeout(r, 50));
    expect(client.queryPage.mock.calls.map((c) => c[3])).toEqual([undefined, 'm2.cursor-after-beta']);
  });
});
