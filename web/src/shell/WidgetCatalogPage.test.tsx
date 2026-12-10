import { screen } from '@testing-library/react';
import { renderIn } from '../test/render';
import { WIDGET_CATALOG } from '../views/catalog';
import { WidgetCatalogPage } from './WidgetCatalogPage';

// #115: a Storybook-style page shows every widget of the catalog, so a new widget cannot ship
// without a sample to review.
describe('WidgetCatalogPage', () => {
  it('has a sample of every widget in the catalog', () => {
    renderIn(<WidgetCatalogPage />);
    for (const name of Object.keys(WIDGET_CATALOG)) {
      expect(screen.getByRole('heading', { name })).toBeInTheDocument();
    }
    expect(screen.getByRole('combobox', { name: /^Customer/ })).toHaveValue('Põhja Puit OÜ');
    expect(screen.getByText('Balanced')).toBeInTheDocument();
  });
});
