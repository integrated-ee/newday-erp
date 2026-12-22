import { screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import type { ContractCatalog, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FirstCompany } from './FirstCompany';

// #698, review of #871 (minor 5): the list of companies is the person's own, so an empty list does not mean the tenant
// has none. A person who may not create a company is told there is no company they can work in, who can help, and is
// offered Try again (the same address loaded again, so a company they were given since opens) and Sign out. Try again
// is a link: the first-company tests forbid a Try again button there, which is the load failure's.

const catalog: ContractCatalog = { version: '1', commands: [], queries: [] };

function renderNoCompany(locale: Locale, at = '/sales/invoices?status=open#list') {
  return renderIn(
    <MemoryRouter initialEntries={[at]}>
      <FirstCompany catalog={catalog} client={fakeClient()} canCreate={false} onCreated={vi.fn()} />
    </MemoryRouter>,
    locale,
  );
}

describe('#698 no company the person can work in, and no right to create one', () => {
  it('says so and who can help, with Try again (the same address) and Sign out', () => {
    renderNoCompany('en');

    expect(screen.getByText('There is no company you can work in. An administrator can create one or give you access to one.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Try again' })).toHaveAttribute('href', '/sales/invoices?status=open#list');
    expect(screen.getByRole('link', { name: 'Sign out' })).toHaveAttribute('href', '/signout');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect(screen.queryByText(/no company yet/i), 'never "no company yet": the tenant may have companies').not.toBeInTheDocument();
  });

  it('in Estonian', () => {
    renderNoCompany('et', '/');

    expect(screen.getByText('Pole ühtegi ettevõtet, milles saaksid töötada. Administraator saab selle luua või anda sulle ligipääsu olemasolevale.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Proovi uuesti' })).toHaveAttribute('href', '/');
    expect(screen.getByRole('link', { name: 'Logi välja' })).toHaveAttribute('href', '/signout');
  });
});
