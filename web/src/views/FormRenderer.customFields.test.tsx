import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCommand, parseJsonExact } from '../api/adapt';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, Locale, TypedError } from '../contracts/types';
import { describedByText, fakeClient, refused } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import { layoutForm } from './layout';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/slice-4/custom-fields.md CF55-CF57: a company's custom fields arrive in the generated UI metadata
// of customer.create as `custom.<name>` fields (section "Contract": kind, labels, options with optionLabels, scale,
// reference, maxLength and `custom: { type, group, order }`). The form renders them with the command's own fields, by
// type and placement, in the UI language, and sends their values inside the `custom` object.

type Client = ReturnType<typeof fakeClient>;
type Raw = Record<string, unknown>;

// The REAL generated customer.create (as GET /contracts sends it), with the company's fields the server merges in.
const uiMetadata = parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')) as Raw;
const staticCreate = (uiMetadata['commands'] as Raw[]).find((c) => c['name'] === 'customer.create')!;

const field = (path: string, kind: string, en: string, et: string, custom: Raw, extra: Raw = {}): Raw => ({
  path,
  kind,
  required: false,
  nullable: true,
  labels: { en, et },
  hints: {},
  scale: null,
  options: null,
  custom,
  ...extra,
});

const customFields: Raw[] = [
  { path: 'custom', kind: 'object', required: false, nullable: true, labels: { en: 'Custom fields', et: 'Lisaväljad' }, hints: {}, scale: null, options: null },
  field('custom.account_manager', 'text', 'Account manager', 'Kliendihaldur', { type: 'text', group: 'main', order: 5 }, { required: true, nullable: false, maxLength: 20 }),
  field('custom.region', 'enum', 'Region', 'Piirkond', { type: 'option', group: 'main', order: 10 }, {
    options: ['north', 'south'],
    optionLabels: { north: { en: 'North', et: 'Põhi' }, south: { en: 'South', et: 'Lõuna' } },
  }),
  field('custom.credit_limit', 'number', 'Credit limit', 'Krediidilimiit', { type: 'money', group: 'main', order: 20 }, { scale: 2 }),
  field('custom.vip', 'boolean', 'VIP', 'Püsiklient', { type: 'yes-no', group: 'main', order: 30 }),
  field('custom.contract_end', 'date', 'Contract end', 'Lepingu lõpp', { type: 'date', group: 'more', order: 10 }),
  field('custom.score', 'number', 'Score', 'Hinne', { type: 'number', group: 'more', order: 20 }, { scale: 1 }),
  field('custom.parent', 'text', 'Parent company', 'Emaettevõte', { type: 'link', group: 'more', order: 30 }, { reference: 'customer' }),
];

function withCustomFields(): CommandMeta {
  const raw = structuredClone(staticCreate);
  const own = (raw['fields'] as Raw[]).filter((f) => f['path'] !== 'custom' && !String(f['path']).startsWith('custom.'));
  raw['fields'] = [...own, ...customFields];
  return adaptCommand(raw);
}

const command = withCustomFields();

/** Everything the command itself requires, so the test only has to fill custom fields. */
const ownValues = {
  name: 'Põhja Puit OÜ',
  postingGroup: { id: 'DOMESTIC', label: 'DOMESTIC' },
  vatTreatment: 'domestic',
};

function renderForm(locale: Locale = 'en', client: Client = fakeClient()) {
  const utils = renderIn(
    <FormRenderer command={command} client={client} companyId="co-1" width={1280} currency="EUR" simulateDelay={0} initialValues={ownValues} />,
    locale,
  );
  return { client, ...utils };
}

const label = (text: string) => new RegExp(`^${text}`);

/** True when `a` comes before `b` in the document. */
const before = (a: Element, b: Element) => Boolean(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);

function moreFieldsToggle(): HTMLElement {
  const button = screen.queryByRole('button', { name: /More fields|Rohkem välju/ });
  if (button) return button;
  const summary = screen
    .getAllByText(/More fields|Rohkem välju/)
    .map((el) => el.closest('summary'))
    .find((el): el is HTMLElement => el !== null);
  if (!summary) throw new Error('no "More fields" disclosure');
  return summary;
}

function wire(client: Client): Record<string, unknown> & { custom?: Record<string, unknown> } {
  const payload = client.execute.mock.calls[0]![1];
  return JSON.parse(serializeCommand(command, payload)) as Record<string, unknown> & { custom?: Record<string, unknown> };
}

describe('custom fields in the generated form (CF55-CF57)', () => {
  it('CF48: the static contract (a company without fields) adds no input for the empty custom slot', () => {
    const plain = adaptCommand(structuredClone(staticCreate));
    expect(plain.fields.map((f) => f.name).filter((n) => n === 'custom' || n.startsWith('custom.'))).toEqual([]);
  });

  it('CF55: the adapter keeps every custom field with its type, scale, options and reference', () => {
    const names = command.fields.map((f) => f.name);
    for (const path of ['custom.account_manager', 'custom.region', 'custom.credit_limit', 'custom.vip', 'custom.contract_end', 'custom.score', 'custom.parent']) {
      expect(names, path).toContain(path);
    }
    const byName = (name: string) => command.fields.find((f) => f.name === name)!;
    expect(byName('custom.credit_limit')).toMatchObject({ type: 'money', scale: 2 });
    expect(byName('custom.score')).toMatchObject({ type: 'decimal', scale: 1 });
    expect(byName('custom.vip').type).toBe('boolean');
    expect(byName('custom.contract_end').type).toBe('date');
    expect(byName('custom.parent')).toMatchObject({ type: 'reference', reference: { entity: 'customer' } });
    expect(byName('custom.account_manager')).toMatchObject({ type: 'text', required: true, maxLength: 20 });
    expect(byName('custom.region').options).toEqual([
      { value: 'north', label: { en: 'North', et: 'Põhi' } },
      { value: 'south', label: { en: 'South', et: 'Lõuna' } },
    ]);
  });

  it('CF55: shows the main custom fields with their labels, after the command’s own fields, in placement order', () => {
    renderForm('en');
    const name = screen.getByRole('textbox', { name: label('Name') });
    const manager = screen.getByLabelText(label('Account manager'));
    const region = screen.getByRole('combobox', { name: label('Region') });
    const credit = screen.getByLabelText(label('Credit limit'));
    const vip = screen.getByRole('combobox', { name: label('VIP') });

    expect(before(name, manager)).toBe(true);
    expect(before(manager, region)).toBe(true);
    expect(before(region, credit)).toBe(true);
    expect(before(credit, vip)).toBe(true);
    expect(manager).toHaveAttribute('aria-required', 'true');
    expect(region).not.toHaveAttribute('aria-required', 'true');
  });

  it('CF55: shows Estonian labels and option labels in an Estonian UI', async () => {
    const { user } = renderForm('et');
    expect(screen.getByLabelText(label('Kliendihaldur'))).toBeInTheDocument();
    expect(screen.getByLabelText(label('Krediidilimiit'))).toBeInTheDocument();
    expect(screen.queryByLabelText(label('Credit limit'))).not.toBeInTheDocument();

    const region = screen.getByRole('combobox', { name: label('Piirkond') });
    await user.type(region, 'Põ');
    expect(await screen.findByRole('option', { name: /Põhi/ })).toBeInTheDocument();
  });

  it('CF55: puts the "more" fields behind the collapsed More fields, in placement order', async () => {
    const { user } = renderForm('en');
    for (const text of ['Contract end', 'Score', 'Parent company']) {
      const hidden = screen.queryByLabelText(label(text));
      if (hidden) expect(hidden, text).not.toBeVisible();
    }

    await user.click(moreFieldsToggle());

    const contractEnd = screen.getByLabelText(label('Contract end'));
    const score = screen.getByLabelText(label('Score'));
    const parent = screen.getByRole('combobox', { name: label('Parent company') });
    expect(contractEnd).toBeVisible();
    expect(before(contractEnd, score)).toBe(true);
    expect(before(score, parent)).toBe(true);
  });

  it('CF56: saving sends the values inside "custom", the amount exactly as typed, and leaves empty custom fields out', async () => {
    const { user, client } = renderForm('en');
    await user.type(screen.getByLabelText(label('Account manager')), 'Mari');
    const region = screen.getByRole('combobox', { name: label('Region') });
    await user.type(region, 'Nor');
    await user.click(await screen.findByRole('option', { name: /North/ }));
    await user.type(screen.getByLabelText(label('Credit limit')), '1500.50');
    await user.click(screen.getByRole('button', { name: 'Create customer' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const body = wire(client);
    expect(body.custom).toEqual({ account_manager: 'Mari', region: 'north', credit_limit: 1500.5 });
    expect(serializeCommand(command, client.execute.mock.calls[0]![1])).toContain('"credit_limit":1500.50');
    for (const key of Object.keys(body)) expect(key.startsWith('custom.'), key).toBe(false);
    expect(body['name']).toBe('Põhja Puit OÜ');
  });

  it('CF57: a refusal on custom.<name> shows on that field', async () => {
    const client = fakeClient();
    const error: TypedError = {
      code: 'schema.value-out-of-range',
      message: 'The credit limit is above the maximum.',
      field: 'custom.credit_limit',
      rule: 'max',
      suggestion: null,
    };
    client.execute.mockResolvedValue(refused(error));
    const { user } = renderForm('en', client);
    await user.type(screen.getByLabelText(label('Account manager')), 'Mari');
    await user.type(screen.getByLabelText(label('Credit limit')), '2000000');
    await user.click(screen.getByRole('button', { name: 'Create customer' }));

    await waitFor(() => expect(describedByText(screen.getByLabelText(label('Credit limit')))).toContain('The credit limit is above the maximum.'));
  });

  it('CF65: a designed view with its own "more" section gets no second one, and each custom field appears once', () => {
    const view: ViewDefinition = {
      id: 'customer.create.designed',
      version: 1,
      kind: 'form',
      title: { en: 'Create customer', et: 'Loo klient' },
      command: 'customer.create',
      sections: [
        { id: 'main', columns: 2, fields: [{ field: 'name' }, { field: 'postingGroup' }, { field: 'vatTreatment' }] },
        { id: 'more', title: { en: 'More', et: 'Rohkem' }, columns: 2, fields: [{ field: 'address' }] },
      ],
    };

    const layout = layoutForm(command, { width: 1280, view });

    expect(layout.sections.filter((s) => s.id === 'more')).toHaveLength(1);
    const paths = layout.sections.flatMap((s) => s.items.map((i) => i.path));
    expect(paths.filter((p) => p === 'address')).toHaveLength(1);
    for (const path of ['custom.account_manager', 'custom.contract_end', 'custom.score', 'custom.parent']) {
      expect(paths.filter((p) => p === path), path).toHaveLength(1);
    }
    expect(new Set(layout.sections.map((s) => s.id)).size).toBe(layout.sections.length);
  });
});
