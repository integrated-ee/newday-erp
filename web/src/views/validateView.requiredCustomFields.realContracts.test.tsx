import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, ContractCatalog, Locale } from '../contracts/types';
import { usableViews } from '../shell/session';
import { describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/invoice-logo-and-address.md decision 13 and BA29a (#503) on the REAL generated contracts and the
// shipped views. No shipped view can place a field that a company added itself, so one the company requires does not make
// a view invalid: the form keeps its sections (and, for an invoice, its Save draft button) and shows the field at once,
// under "Other fields" (docs/specs/slice-4/custom-fields.md, open questions 14). A view that leaves out a required field
// of the command itself is still refused.

type Raw = Record<string, unknown>;
type Form = 'customer.create' | 'sales.invoice';
type Group = 'main' | 'more';

const uiMetadata = parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Raw;

const COMMAND: Record<Form, string> = { 'customer.create': 'customer.create', 'sales.invoice': 'sales.post-invoice' };
const DRAFT = 'sales.save-invoice-draft';

const LABEL: Record<Locale, string> = { en: 'Cost center', et: 'Kulukoht' };
const OTHER: Record<Locale, string> = { en: 'Other fields', et: 'Muud väljad' };
const INVALID: Record<Locale, string> = {
  en: 'The view definition is not valid; showing the generated form instead.',
  et: 'Vaate kirjeldus ei ole korrektne; näitan genereeritud vormi.',
};
const TITLE: Record<Form, Record<Locale, string>> = {
  'customer.create': { en: 'New customer', et: 'Uus klient' },
  'sales.invoice': { en: 'New sales invoice', et: 'Uus müügiarve' },
};
/** A titled section only the designed view has. */
const SECTION: Record<Form, Record<Locale, string>> = {
  'customer.create': { en: 'Address', et: 'Aadress' },
  'sales.invoice': { en: 'Invoice lines', et: 'Arve read' },
};

/** The company's field in a command's metadata, as the server merges it in (custom-fields "Contract"): the slot is required with it. */
function withCompanyField(command: Raw, group: Group, required: boolean): Raw {
  const fields = command['fields'] as Raw[];
  return {
    ...command,
    fields: [
      ...fields.map((f) => (f['path'] === 'custom' ? { ...f, required, nullable: !required } : f)),
      {
        path: 'custom.cost_center',
        kind: 'text',
        required,
        nullable: !required,
        labels: LABEL,
        hints: {},
        scale: null,
        options: null,
        maxLength: 20,
        custom: { type: 'text', group, order: 10 },
      },
    ],
  };
}

/** The catalog of a company that requires its own field on customers and sales invoices; a draft is partial and requires nothing. */
function companyCatalog(group: Group): ContractCatalog {
  const commands = (uiMetadata['commands'] as Raw[]).map((c) => {
    if (c['name'] === DRAFT) return withCompanyField(c, group, false);
    return Object.values(COMMAND).includes(String(c['name'])) ? withCompanyField(c, group, true) : c;
  });
  return adaptCatalog({ ...uiMetadata, commands });
}

function command(catalog: ContractCatalog, name: string): CommandMeta {
  const found = catalog.commands.find((c) => c.name === name);
  if (!found) throw new Error(`the real metadata has no command ${name}`);
  return found;
}

/** The view the sales module serves (GET /views): the JSON literal with this id in its C# source. */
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

function open(form: Form, catalog: ContractCatalog, options: { locale?: Locale; view?: ViewDefinition; initialValues?: Record<string, unknown> } = {}) {
  const client = fakeClient();
  const utils = renderIn(
    <FormRenderer
      command={command(catalog, COMMAND[form])}
      view={options.view ?? shippedView(form)}
      draftCommand={form === 'sales.invoice' ? command(catalog, DRAFT) : undefined}
      client={client}
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      initialValues={options.initialValues}
    />,
    options.locale ?? 'en',
  );
  return { client, ...utils };
}

/** The labels of the fields inside an element, in the order a person reads them. */
const fieldLabels = (root: ParentNode) => Array.from(root.querySelectorAll('label.field-label')).map((l) => l.textContent?.trim());

const cases = (['customer.create', 'sales.invoice'] as const).flatMap((form) => (['main', 'more'] as const).map((group) => [form, group] as const));

describe('BA29a a field the company requires and no shipped view can place', () => {
  it.each(cases)('%s is valid and stays loaded (field in group %s)', (form, group) => {
    const catalog = companyCatalog(group);
    const view = shippedView(form);
    expect(command(catalog, COMMAND[form]).fields.find((f) => f.name === 'custom.cost_center')).toMatchObject({ required: true }); // guards the setup

    expect(validateView(view, catalog)).toEqual([]);
    expect(usableViews([view], catalog)).toEqual([view]);
  });

  it.each(cases.flatMap(([form, group]) => (['en', 'et'] as const).map((locale) => [form, group, locale] as const)))(
    '%s keeps its sections and shows the field at once under Other fields (group %s, %s)',
    (form, group, locale) => {
      open(form, companyCatalog(group), { locale });

      expect(screen.queryByText(INVALID[locale])).not.toBeInTheDocument();
      const page = screen.getByRole('form', { name: TITLE[form][locale] });
      expect(within(page).getByRole('group', { name: SECTION[form][locale] })).toBeVisible();
      const other = within(page).getByRole('group', { name: OTHER[locale] });
      expect(fieldLabels(other)).toEqual([LABEL[locale]]);
      expect(within(other).getByRole('textbox', { name: LABEL[locale] })).toBeVisible();
      expect(screen.getAllByRole('textbox', { name: LABEL[locale] })).toHaveLength(1);
    },
  );

  it('New sales invoice keeps its Save draft button', () => {
    open('sales.invoice', companyCatalog('main'));

    expect(screen.getByRole('button', { name: 'Save draft' })).toBeInTheDocument();
  });

  it('New customer shows the refusal of an empty field on it and sends what is entered inside "custom"', async () => {
    const catalog = companyCatalog('main');
    const initialValues = { name: 'Acme', postingGroup: { id: 'DOMESTIC', label: 'DOMESTIC' }, vatTreatment: 'domestic' };
    const { client, user } = open('customer.create', catalog, { initialValues });
    client.execute.mockResolvedValueOnce(
      refused({ code: 'schema.value-required', message: 'Cost center needs a value.', field: 'custom.cost_center', rule: 'required', suggestion: null }),
    );
    const field = within(screen.getByRole('group', { name: 'Other fields' })).getByRole('textbox', { name: 'Cost center' });

    await user.click(screen.getByRole('button', { name: 'Create customer' }));
    await waitFor(() => expect(describedByText(field)).toContain('Cost center needs a value.'));

    await user.type(field, 'KK-1');
    await user.click(screen.getByRole('button', { name: 'Create customer' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    const body = JSON.parse(serializeCommand(command(catalog, 'customer.create'), client.execute.mock.calls[1]![1])) as Raw;
    expect(body['custom']).toEqual({ cost_center: 'KK-1' });
  });
});

describe('a view that leaves out a required field of the command itself', () => {
  it.each([
    ['customer.create', 'vatTreatment'],
    ['sales.invoice', 'postingDate'],
  ] as const)('%s without %s is still refused, naming only that field, and the generated form is shown', (form, field) => {
    const catalog = companyCatalog('main');
    const shipped = shippedView(form);
    const view: ViewDefinition = { ...shipped, sections: shipped.sections!.map((s) => ({ ...s, fields: s.fields.filter((f) => f.field !== field) })) };

    expect(validateView(view, catalog)).toEqual([
      { code: 'view.missing-required-field', path: 'sections', message: `Required field "${field}" is not on the form.` },
    ]);
    open(form, catalog, { view });
    expect(screen.getByText(INVALID.en)).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Other fields' })).not.toBeInTheDocument();
  });
});
