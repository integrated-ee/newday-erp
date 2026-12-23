import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { adaptCatalog, adaptCommand, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/invoice-logo-and-address.md BA29 (#503) on the REAL generated contracts and the shipped views: the
// customer forms have an Address section with the second address line and the region, no field a person sees today is lost
// (a designed view hides an optional field it does not place), and a company's custom fields still show.

type Raw = Record<string, unknown>;
type Form = 'customer.create' | 'customer.update';

const uiMetadata = parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Raw;
const catalog = adaptCatalog(uiMetadata);

/** The view the sales module serves (GET /views): the JSON literal with this id in its C# source, as in the refund forms' tests. */
function shippedView(id: Form): ViewDefinition {
  const source = readFileSync(resolve(process.cwd(), '../src/NewDay.Modules.Sales/SalesViews.cs'), 'utf-8');
  const views = source
    .split('"""')
    .filter((_, i) => i % 2 === 1)
    .map((text) => JSON.parse(text) as ViewDefinition)
    .filter((v) => v.id === id);
  if (views.length !== 1) throw new Error(`the sales module ships ${views.length} views with id ${id}`);
  return views[0]!;
}

function realCommand(name: Form): CommandMeta {
  const command = catalog.commands.find((c) => c.name === name);
  if (!command) throw new Error(`the real metadata has no command ${name}`);
  return command;
}

/** The fields each form shows before this change, in their order, without the address fields (customer.create's own id is never shown). */
const OTHERS: Record<Form, string[]> = {
  'customer.create': ['name', 'postingGroup', 'paymentTermsDays', 'registrationNumber', 'vatNumber', 'vatTreatment', 'email', 'phone', 'contactName', 'languageCode', 'naturalPerson'],
  'customer.update': ['customerId', 'name', 'postingGroup', 'paymentTermsDays', 'registrationNumber', 'vatNumber', 'expectedVersion', 'vatTreatment', 'email', 'phone', 'contactName', 'languageCode', 'blocked', 'naturalPerson'],
};

const ADDRESS: Record<Locale, { title: string; fields: string[] }> = {
  en: { title: 'Address', fields: ['Address', 'Address line 2', 'Postal code', 'City', 'Region', 'Country'] },
  et: { title: 'Aadress', fields: ['Aadress', 'Aadressi 2. rida', 'Postiindeks', 'Linn', 'Maakond', 'Riik'] },
};

const TITLES: Record<Form, Record<Locale, string>> = {
  'customer.create': { en: 'New customer', et: 'Uus klient' },
  'customer.update': { en: 'Change customer', et: 'Muuda klienti' },
};

const cases = (['customer.create', 'customer.update'] as const).flatMap((form) => (['en', 'et'] as const).map((locale) => [form, locale] as const));

function open(form: Form, locale: Locale, command: CommandMeta = realCommand(form)) {
  return renderIn(
    <FormRenderer command={command} view={shippedView(form)} client={fakeClient()} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} />,
    locale,
  );
}

/** The labels of the fields inside an element, in the order a person reads them. */
const fieldLabels = (root: ParentNode) => Array.from(root.querySelectorAll('label.field-label')).map((l) => l.textContent?.trim());

describe('BA29 the customer forms and the address', () => {
  it.each(['customer.create', 'customer.update'] as const)('the shipped view %s is valid against the real contracts', (form) => {
    expect(validateView(shippedView(form), catalog)).toEqual([]);
  });

  it.each(cases)('%s (%s): an address section holds the six address fields in order, after every other field shown today', (form, locale) => {
    open(form, locale);

    const page = screen.getByRole('form', { name: TITLES[form][locale] });
    const section = within(page).getByRole('group', { name: ADDRESS[locale].title });
    const others = OTHERS[form].map((path) => realCommand(form).fields.find((f) => f.name === path)?.label[locale]);
    expect(fieldLabels(section)).toEqual(ADDRESS[locale].fields);
    expect(fieldLabels(page)).toEqual([...others, ...ADDRESS[locale].fields]);
    for (const text of ADDRESS[locale].fields) {
      expect(within(section).getByRole(text === 'Country' || text === 'Riik' ? 'combobox' : 'textbox', { name: text }), text).toBeVisible();
    }
  });

  /** The real command with a company's custom fields, as the server merges them in (spec slice-4/custom-fields, Contract). */
  function withCustomFields(form: Form, ...fields: [path: string, label: string, required: boolean][]): CommandMeta {
    const raw = structuredClone((uiMetadata['commands'] as Raw[]).find((c) => c['name'] === form)!);
    raw['fields'] = [
      ...(raw['fields'] as Raw[]).filter((f) => f['path'] !== 'custom' && !String(f['path']).startsWith('custom.')),
      ...fields.map(([path, label, required], i) => ({
        path: `custom.${path}`,
        kind: 'text',
        required,
        nullable: !required,
        labels: { en: label },
        hints: {},
        scale: null,
        options: null,
        custom: { type: 'text', group: 'main', order: 10 * (i + 1) },
      })),
    ];
    return adaptCommand(raw);
  }

  // Spec slice-4/custom-fields decision 14: a designed view shows the custom fields it does not place, an optional one
  // behind "More fields" and a required one with the fields that must be filled.
  it.each(['customer.create', 'customer.update'] as const)('%s: a company’s custom fields still show, also one named Region like the new field', async (form) => {
    const { user } = open(form, 'en', withCustomFields(form, ['account_manager', 'Account manager', false], ['region', 'Region', false]));

    const section = screen.getByRole('group', { name: 'Address' });
    const more = screen.queryByText('More fields');
    if (more) await user.click(more);

    expect(screen.getByRole('textbox', { name: 'Account manager' })).toBeVisible();
    const regions = screen.getAllByRole('textbox', { name: 'Region' });
    expect(regions.map((r) => section.contains(r)).sort()).toEqual([false, true]);
    for (const region of regions) expect(region).toBeVisible();
    expect(fieldLabels(section)).toEqual(ADDRESS.en.fields);
  });

  it.each(['customer.create', 'customer.update'] as const)('%s: a custom field the company requires shows at once and does not cost the form its address section', (form) => {
    // The shipped view cannot know the company's field; the form must not call that view invalid and fall back.
    open(form, 'en', withCustomFields(form, ['account_manager', 'Account manager', true]));

    expect(screen.getByRole('textbox', { name: 'Account manager' })).toBeVisible();
    expect(screen.queryByText('The view definition is not valid; showing the generated form instead.')).not.toBeInTheDocument();
    expect(fieldLabels(screen.getByRole('group', { name: 'Address' }))).toEqual(ADDRESS.en.fields);
  });
});
