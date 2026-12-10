import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { CommandPalette } from '../shell/CommandPalette';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from '../views/FormRenderer';
import type { ViewDefinition } from '../views/viewDefinition';
import { DateWidget, LookupWidget, MoneyWidget, NumberWidget, TextWidget } from './index';
import type { LookupOption } from './types';

// docs/specs/ui-permissions.md U73-U77 (#217): LastPass put its autofill icon into the customer Name field and the
// Tax category picker of the invoice lines. Password managers pick up text inputs without an autocomplete hint and
// inputs whose names look like identity fields. Every business input the shared widgets render carries the ignore
// set, written once in the shared widgets (never per screen):
//   autocomplete="off", data-lpignore="true", data-1p-ignore, data-bwignore, data-form-type="other".

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const command = (name: string): CommandMeta => {
  const found = catalog.commands.find((c) => c.name === name);
  if (!found) throw new Error(`the real metadata has no command ${name}`);
  return found;
};

/** Why a field does not carry the ignore set; null when it does. */
function missing(field: Element): string | null {
  const problems: string[] = [];
  if (field.getAttribute('autocomplete') !== 'off') problems.push(`autocomplete=${field.getAttribute('autocomplete')}`);
  if (field.getAttribute('data-lpignore') !== 'true') problems.push('data-lpignore');
  if (!field.hasAttribute('data-1p-ignore')) problems.push('data-1p-ignore');
  if (!field.hasAttribute('data-bwignore')) problems.push('data-bwignore');
  if (field.getAttribute('data-form-type') !== 'other') problems.push('data-form-type');
  return problems.length === 0 ? null : problems.join(', ');
}

/** The input, select and textarea elements a person can type into or pick from (hidden inputs aside). */
function fieldsIn(root: ParentNode): Element[] {
  return [...root.querySelectorAll('input, select, textarea')].filter((f) => !(f instanceof HTMLInputElement && f.type === 'hidden'));
}

function describe_(field: Element): string {
  const name = field.getAttribute('aria-label') ?? field.getAttribute('name') ?? field.id ?? '';
  return `<${field.tagName.toLowerCase()}${field.getAttribute('type') ? ` type=${field.getAttribute('type')}` : ''}> ${name}`;
}

function expectIgnored(root: ParentNode, where: string, atLeast = 1) {
  const fields = fieldsIn(root);
  expect(fields.length, `${where}: precondition, fields rendered`).toBeGreaterThanOrEqual(atLeast);
  const offenders = fields.map((f) => [describe_(f), missing(f)] as const).filter(([, why]) => why !== null);
  expect(offenders, `${where}: every field must carry the password-manager ignore set`).toEqual([]);
}

const options: Record<string, LookupOption[]> = {
  customer: [{ id: 'cust-1', label: 'Põhja Puit OÜ', detail: '12345678' }],
  'product-posting-group': [{ id: 'SERVICES', label: 'SERVICES', detail: 'Services' }],
  'tax-category': [
    { id: 'STANDARD', label: 'STANDARD', detail: 'Standard rate' },
    { id: 'ZERO', label: 'ZERO', detail: 'Zero rate' },
  ],
};

function lookupClient() {
  const client = fakeClient();
  client.lookup.mockImplementation(async (entity, text) => (options[entity] ?? []).filter((o) => o.label.toLowerCase().includes(text.toLowerCase())));
  return client;
}

// ---- U73 the generated form of every command ------------------------------------------------------------------------

describe('U73: the generated form of every real command', () => {
  it.each(catalog.commands.map((c) => c.name))('%s', (name) => {
    const { container, unmount } = renderIn(<FormRenderer command={command(name)} client={fakeClient()} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} />);
    const fields = fieldsIn(container);
    if (fields.length > 0) expectIgnored(container, name);
    unmount();
  });

  it('precondition: the customer form has the Name field LastPass picked up', () => {
    const { container } = renderIn(<FormRenderer command={command('customer.create')} client={fakeClient()} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} />);
    expect(screen.getByRole('textbox', { name: /^Name/ })).toBeInTheDocument();
    expectIgnored(container, 'customer.create', 3);
  });
});

// ---- U74 the designed invoice with lines and pickers ---------------------------------------------------------------

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'documentDate' }, { field: 'currency' }, { field: 'reference' }] },
    { id: 'lines', title: { en: 'Invoice lines', et: 'Arve read' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
  fieldHints: {
    'lines[].productGroup': { lookup: 'product-posting-group' },
    'lines[].taxCategory': { lookup: 'tax-category' },
    'lines[].unitPrice': { currencyField: 'currency' },
  },
};

describe('U74: the designed sales invoice', () => {
  it('header fields and every line cell, also on an added line and with a picker open', async () => {
    const { container, user } = renderIn(
      <FormRenderer command={command('sales.post-invoice')} view={invoiceView} client={lookupClient()} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} />,
    );
    expectIgnored(container, 'invoice as opened', 6);

    await user.click(screen.getByRole('button', { name: 'Add line' }));
    const taxCategories = await screen.findAllByRole('combobox', { name: /Tax category/ });
    expect(taxCategories.length, 'precondition: two lines').toBeGreaterThanOrEqual(2);
    await user.type(taxCategories[1]!, 'ST');
    await screen.findByRole('option', { name: /STANDARD/ });

    expectIgnored(container, 'invoice with two lines and a picker open', 12);
    expect(missing(taxCategories[1]!), 'the Tax category picker of the added line').toBeNull();
    expect(missing(screen.getAllByRole('textbox', { name: /Description/ })[1]!), 'the description of the added line').toBeNull();
  });
});

// ---- U75 the widgets alone ----------------------------------------------------------------------------------------

describe('U75: the field widgets alone', () => {
  it('TextWidget', () => {
    const { container } = renderIn(<TextWidget id="name" label="Name" value="" onChange={vi.fn()} />);
    expectIgnored(container, 'TextWidget');
  });

  it('NumberWidget and MoneyWidget', () => {
    const { container } = renderIn(
      <>
        <NumberWidget id="qty" label="Quantity" value="" onChange={vi.fn()} />
        <MoneyWidget id="price" label="Unit price" value="" onChange={vi.fn()} currency="EUR" />
      </>,
    );
    expectIgnored(container, 'NumberWidget, MoneyWidget', 2);
  });

  it('DateWidget', () => {
    const { container } = renderIn(<DateWidget id="postingDate" label="Posting date" value="" onChange={vi.fn()} />);
    expectIgnored(container, 'DateWidget');
  });

  it('LookupWidget, with its list open', async () => {
    const search = vi.fn(async () => options['tax-category']!);
    const { container, user } = renderIn(<LookupWidget id="tax" label="Tax category" value={null} onChange={vi.fn()} search={search} />);
    expectIgnored(container, 'LookupWidget closed');
    await user.click(screen.getByRole('button', { name: 'Show options' }));
    await within(await screen.findByRole('listbox')).findAllByRole('option');
    expectIgnored(container, 'LookupWidget open');
  });
});

// ---- U76 the palette ------------------------------------------------------------------------------------------------

describe('U76: the command palette', () => {
  it('its search input carries the ignore set', async () => {
    renderIn(<CommandPalette open onOpenChange={vi.fn()} actions={[{ id: 'nav.home', kind: 'navigation', label: { en: 'Home', et: 'Avaleht' }, run: vi.fn() }]} />);
    const dialog = await screen.findByRole('dialog');
    await waitFor(() => expect(within(dialog).getByRole('combobox')).toBeInTheDocument());
    expectIgnored(dialog, 'palette');
  });
});

// ---- U77 one place ------------------------------------------------------------------------------------------------

describe('U77: the ignore set is written in one shared place', () => {
  const src = resolve(process.cwd(), 'src');
  const sources = (dir: string): string[] =>
    readdirSync(dir).flatMap((entry) => {
      const path = join(dir, entry);
      if (statSync(path).isDirectory()) return sources(path);
      return /\.(ts|tsx)$/.test(entry) && !/\.test\.(ts|tsx)$/.test(entry) ? [path] : [];
    });

  it('exactly one non-test source file writes data-lpignore, and it is under src/widgets/', () => {
    const writers = sources(src)
      .filter((path) => readFileSync(path, 'utf-8').includes('data-lpignore'))
      .map((path) => relative(src, path).replaceAll('\\', '/'));
    expect(writers).toHaveLength(1);
    expect(writers[0]).toMatch(/^widgets\//);
  });
});
