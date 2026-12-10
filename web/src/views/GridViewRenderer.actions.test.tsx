import { screen } from '@testing-library/react';
import { customerList, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';

// Slice-1 polish: a list offers "new" when its entity has a create command (customer list -> "Create
// customer"). Which link to offer is the page's decision (pages.tsx looks for `<entity>.create` in the
// catalog); the grid renders whatever the page hands it in `actions`, next to the page title. There is no
// page-level test harness, so the catalog rule itself is not tested here.

describe('GridViewRenderer: page actions', () => {
  it('renders the given actions in the page header, after the title and before the table', async () => {
    // [SCENARIO] A person on the Customers list must be able to start a new customer from there,
    // without knowing the command palette.
    const client = fakeClient();
    client.query.mockResolvedValue([{ id: 'cust-1', name: 'Põhja Puit OÜ' }]);
    renderIn(
      <GridViewRenderer
        query={customerList}
        client={client}
        companyId="co-1"
        currency="EUR"
        actions={<a href="/commands/customer.create">Create customer</a>}
      />,
      'en',
    );
    const heading = screen.getByRole('heading', { level: 1, name: 'Customers' });
    const link = screen.getByRole('link', { name: 'Create customer' });
    expect(link).toHaveAttribute('href', '/commands/customer.create');
    expect(heading.compareDocumentPosition(link) & Node.DOCUMENT_POSITION_FOLLOWING, 'the action must follow the title').toBeTruthy();
    const table = await screen.findByRole('table');
    expect(link.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING, 'the action belongs to the header, above the table').toBeTruthy();
  });

  it('without actions there is no link in the header', () => {
    // The sales invoice list has no create command: invoices are posted, not created from a list.
    renderIn(<GridViewRenderer query={customerList} client={fakeClient()} companyId="co-1" currency="EUR" />, 'en');
    expect(screen.getByRole('heading', { level: 1, name: 'Customers' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Create/ })).not.toBeInTheDocument();
  });
});
