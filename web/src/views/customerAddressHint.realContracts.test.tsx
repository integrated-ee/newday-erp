import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/invoice-logo-and-address.md BA29b (#503), on the REAL generated contracts and the shipped views: the
// Address field of the customer forms says that it holds the street only, so nobody writes the city there a second time.

type Form = 'customer.create' | 'customer.update';

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Record<string, unknown>);

/** The view the sales module serves with this id: the JSON literal in its C# source. */
const shippedView = (id: Form): ViewDefinition =>
  readFileSync(resolve(process.cwd(), '../src/NewDay.Modules.Sales/SalesViews.cs'), 'utf-8')
    .split('"""')
    .filter((_, i) => i % 2 === 1)
    .map((text) => JSON.parse(text) as ViewDefinition)
    .find((v) => v.id === id)!;

const EXPECTED: Record<Locale, { address: string; hint: string; others: string[] }> = {
  en: { address: 'Address', hint: 'Only the street and house. Postal code, city and region have their own fields.', others: ['Postal code', 'City', 'Region'] },
  et: { address: 'Aadress', hint: 'Ainult tänav ja maja. Postiindeksil, linnal ja maakonnal on oma väljad.', others: ['Postiindeks', 'Linn', 'Maakond'] },
};

const cases = (['customer.create', 'customer.update'] as const).flatMap((form) => (['en', 'et'] as const).map((locale) => [form, locale] as const));

describe('BA29b the hint of a customer’s address', () => {
  it.each(cases)('%s (%s): the address says it is the street only, and the fields it names stand beside it', (form, locale) => {
    const { address, hint, others } = EXPECTED[locale];
    renderIn(
      <FormRenderer command={catalog.commands.find((c) => c.name === form)!} view={shippedView(form)} client={fakeClient()} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} />,
      locale,
    );

    const section = screen.getByRole('group', { name: address });
    expect(within(section).getByRole('textbox', { name: address })).toHaveAccessibleDescription(hint);
    expect(within(section).getByText(hint)).toBeVisible();
    for (const name of others) expect(within(section).getByRole('textbox', { name }), name).toBeVisible();
  });
});
