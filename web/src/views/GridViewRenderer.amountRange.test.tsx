import { screen, waitFor, within } from '@testing-library/react';
import type { QueryMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import type { ListParams } from './listParams';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/bank-web.md model "Amount ranges" and BW42 (#370): a range on a money column (the bank entries' amount) is
// two number boxes From / To in the filter bar, sent as {field}From / {field}To in invariant decimal text, whatever the
// UI language; a date range stays two dates.

const entryList: QueryMeta = {
  name: 'bank-entry.list',
  label: { en: 'Bank entries', et: 'Pangakanded' },
  entity: 'bank-entry',
  columns: [
    { name: 'id', type: 'text', required: true, label: { en: 'Id', et: 'Id' }, hints: { hidden: true } },
    { name: 'bookingDate', type: 'date', required: true, label: { en: 'Booking date', et: 'Kande kuupäev' } },
    { name: 'amount', type: 'money', required: true, label: { en: 'Amount', et: 'Summa' } },
    { name: 'counterpartyName', type: 'text', required: false, label: { en: 'Counterparty', et: 'Vastaspool' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'unmatched', label: { en: 'Unmatched', et: 'Sobitamata' } },
        { value: 'posted', label: { en: 'Posted to account', et: 'Kirjendatud kontole' } },
      ],
    },
  ],
  filters: ['bankAccount', 'statement', 'status'],
  ranges: ['bookingDate', 'amount'],
  search: ['counterpartyName'],
  sortable: ['bookingDate', 'amount'],
  defaultSort: '-bookingDate',
};

const view: ViewDefinition = {
  id: 'bank-entry.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Bank entries', et: 'Pangakanded' },
  query: 'bank-entry.list',
  columns: [{ field: 'bookingDate' }, { field: 'amount' }, { field: 'counterpartyName' }, { field: 'status' }],
  filters: [{ field: 'status' }, { field: 'bookingDate' }, { field: 'amount' }],
};

const rows = [{ id: 'e-4', bookingDate: '2026-11-30', amount: '-2.50', currency: 'EUR', counterpartyName: null, status: 'posted' }];

function render(locale: 'en' | 'et' = 'en', params?: ListParams) {
  const client = fakeClient();
  client.queryPage.mockImplementation(async () => ({ rows, nextAfter: null }));
  const utils = renderIn(
    <GridViewRenderer query={entryList} view={view} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} {...(params ? { params, onParamsChange: vi.fn() } : {})} />,
    locale,
  );
  return { ...utils, client };
}

const lastSent = (client: ReturnType<typeof fakeClient>) => ({ ...(client.queryPage.mock.calls.at(-1)?.[2] ?? {}) });

describe('GridViewRenderer: an amount range (BW42)', () => {
  it('validateView takes a range on a money column', () => {
    expect(validateView(view, { commands: [], queries: [entryList] } as never)).toEqual([]);
  });

  it('shows Amount as two number boxes and sends amountFrom and amountTo', async () => {
    const { user, client } = render();
    await screen.findByText('-2.50');
    const range = screen.getByRole('group', { name: 'Amount' });
    const from = within(range).getByLabelText('From');
    expect(from).not.toHaveAttribute('type', 'date');

    await user.type(from, '-100');
    await user.tab();
    await waitFor(() => expect(lastSent(client)).toEqual({ amountFrom: '-100' }));
    await user.type(within(range).getByLabelText('To'), '0');
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ amountFrom: '-100', amountTo: '0' }));
  });

  it('Estonian: a decimal comma is sent as invariant text', async () => {
    const { user, client } = render('et');
    await screen.findByText(/-2,50/);
    const range = screen.getByRole('group', { name: 'Summa' });

    await user.type(within(range).getByLabelText('Alates'), '-12,40');
    await user.tab();

    await waitFor(() => expect(lastSent(client)).toEqual({ amountFrom: '-12.40' }));
  });

  it('a range from the address fills the boxes and is sent as it is; a value that is no number is dropped', async () => {
    const { client } = render('en', { amountFrom: '-10', amountTo: 'abc' } as ListParams);

    await waitFor(() => expect(client.queryPage).toHaveBeenCalled());
    expect(client.queryPage.mock.calls[0]![2]).toEqual({ amountFrom: '-10' });
    expect(within(screen.getByRole('group', { name: 'Amount' })).getByLabelText('From')).toHaveValue('-10');
  });

  it('the booking date range stays two dates', async () => {
    render();
    await screen.findByText('-2.50');

    expect(within(screen.getByRole('group', { name: 'Booking date' })).getByLabelText('From')).toBeInTheDocument();
  });
});
