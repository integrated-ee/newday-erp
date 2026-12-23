import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// docs/specs/slice-4/parties.md P68, P69 (#1014): the country field of the generated forms. The names are the browser's
// (Intl.DisplayNames); the codes are what the server's lookup answers, here a few of them.
const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const CODES = ['DE', 'EE', 'GB', 'NE', 'NG', 'XQ'];

function form(name: string, prefill?: Record<string, unknown>, locale: Locale = 'en', codes = CODES) {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity) => (entity === 'country' ? codes.map((id) => ({ id, label: id })) : []));
  const command = catalog.commands.find((c) => c.name === name)!;
  const view = renderIn(<FormRenderer command={command} client={client} companyId="co" initialValues={prefill} onDone={() => {}} />, locale);
  return { ...view, client, country: () => screen.getByRole('combobox', { name: locale === 'et' ? /^Riik/ : /^Country/ }) };
}

const offered = () => within(screen.getByRole('listbox')).getAllByRole('option').map((o) => o.textContent);

it.each([
  ['company.create', 'country'],
  ['customer.create', 'countryCode'],
  ['customer.update', 'countryCode'],
  ['vendor.create', 'countryCode'],
  ['vendor.update', 'countryCode'],
])('P68 the country of %s is picked from the country codes', (name, member) => {
  const field = catalog.commands.find((c) => c.name === name)!.fields.find((f) => f.name === member);
  expect(field).toMatchObject({ type: 'reference', reference: { entity: 'country', codesOf: 'region' } });
});

it('P68 the list has names in order with the code beside; a name or a code finds a country, and the code is stored', async () => {
  // The other required fields are filled in, so the form can be sent.
  const { user, country, client } = form('company.create', { name: 'New Co', baseCurrency: 'EUR', fiscalYearStart: '2027-01-01' });
  await user.click(country());
  await user.keyboard('{ArrowDown}');
  await waitFor(() => expect(offered()).toEqual(['EstoniaEE', 'GermanyDE', 'NigerNE', 'NigeriaNG', 'United KingdomGB', 'XQ']));

  await user.type(country(), 'king');
  await waitFor(() => expect(offered()).toEqual(['United KingdomGB']));
  await user.clear(country());
  await user.type(country(), 'Niger');
  await user.tab();
  await waitFor(() => expect(country()).toHaveValue('Niger (NE)'));

  await user.clear(country());
  await user.type(country(), 'ee');
  await user.tab();
  await waitFor(() => expect(country()).toHaveValue('Estonia (EE)'));
  await user.click(screen.getByRole('button', { name: 'Create company' }));
  await waitFor(() => expect(client.execute.mock.calls[0]?.[1]).toMatchObject({ country: 'EE' }));
  expect(client.lookup.mock.calls.filter(([entity]) => entity === 'country')).toHaveLength(1);
});

it('P68 the names are Estonian in the Estonian app', async () => {
  const { user, country } = form('company.create', undefined, 'et');
  await user.type(country(), 'saks');
  await waitFor(() => expect(offered()).toEqual(['SaksamaaDE']));
  await user.tab();
  await waitFor(() => expect(country()).toHaveValue('Saksamaa (DE)'));
});

it('P69 a stored code that is not on the list stays, with a note; one that is on it has none', async () => {
  const { country } = form('company.create', { country: 'UK' });
  await waitFor(() => expect(country()).toHaveAccessibleDescription('“UK” is not on the list. It is kept until you pick another.'));
  expect(country()).toHaveValue('UK');
});

it('P69 a stored code that is on the list shows its name', async () => {
  const { country } = form('company.create', { country: 'GB' });
  await waitFor(() => expect(country()).toHaveValue('United Kingdom (GB)'));
  expect(country()).not.toHaveAccessibleDescription(/not on the list/);
});

it('P69 when the list cannot be read, the code shows without a note, and the next search asks again', async () => {
  const client = fakeClient();
  client.lookup.mockRejectedValueOnce(new Error('offline'));
  const command = catalog.commands.find((c) => c.name === 'company.create')!;
  const { user } = renderIn(<FormRenderer command={command} client={client} companyId="co" initialValues={{ country: 'GB' }} onDone={() => {}} />, 'en');
  const country = screen.getByRole('combobox', { name: /^Country/ });
  await waitFor(() => expect(client.lookup).toHaveBeenCalled());
  expect(country).toHaveValue('GB');
  expect(country).not.toHaveAccessibleDescription(/not on the list/);

  client.lookup.mockResolvedValue([{ id: 'GB', label: 'GB' }]);
  await user.click(country);
  await user.keyboard('{ArrowDown}');
  await waitFor(() => expect(country).toHaveValue('United Kingdom (GB)'));
});

it('P68 the help says what to type, in both languages', async () => {
  const { country, unmount } = form('company.create');
  expect(country()).toHaveAccessibleDescription('Type the name or the two-letter code.');
  unmount();
  const et = form('company.create', undefined, 'et');
  expect(et.country()).toHaveAccessibleDescription('Sisesta nimi või kahetäheline kood.');
});

it.each([
  ['en', 'curacao', 'Curaçao (CW)'],
  ['en', 'Turkiye', 'Türkiye (TR)'],
  ['en', "Cote d'Iv", 'Côte d’Ivoire (CI)'],
  ['et', 'lati', 'Läti (LV)'],
  ['en', 'Türkiye (TR)', 'Türkiye (TR)'],
] as const)('P68 %s: "%s" is taken as %s without the accents, and so is the field\'s own text', async (locale, typed, shown) => {
  const { user, country } = form('company.create', undefined, locale, ['CI', 'CW', 'LV', 'TR']);
  await user.type(country(), typed);
  await user.tab();
  await waitFor(() => expect(country()).toHaveValue(shown));
  expect(country()).toBeValid();
});

it('P68 the option the arrow keys are on is scrolled into view', async () => {
  const seen: string[] = [];
  const before = Element.prototype.scrollIntoView;
  Element.prototype.scrollIntoView = function (this: Element, options) {
    seen.push(`${this.textContent} ${JSON.stringify(options)}`);
  };
  try {
    const { user, country } = form('company.create');
    await user.click(country());
    await user.keyboard('{ArrowDown}');
    await waitFor(() => expect(offered()).toHaveLength(6));
    seen.length = 0;
    await user.keyboard('{ArrowDown}{ArrowDown}{ArrowUp}');
    expect(seen).toEqual(['EstoniaEE', 'GermanyDE', 'EstoniaEE'].map((o) => `${o} {"block":"nearest"}`));
  } finally {
    Element.prototype.scrollIntoView = before;
  }
});
