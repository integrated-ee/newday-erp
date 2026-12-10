import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta } from '../contracts/types';
import { layoutForm } from '../views/layout';
import { adaptCatalog, adaptCommand } from './adapt';

// Spec docs/specs/slice-4/ui-hints.md UH20–UH26 (#199): the adapter reads the UI hints the server generates from the
// C# command records (money, ui, groups, newId, keywords) and guesses nothing from command or field names.

type Raw = Record<string, unknown>;

const serverField = (path: string, kind: string, extra: Raw = {}): Raw => ({
  path,
  kind,
  required: true,
  nullable: false,
  labels: { en: path, et: path },
  hints: {},
  scale: null,
  options: null,
  ...extra,
});

const serverCommand = (name: string, fields: Raw[], extra: Raw = {}): Raw => ({
  name,
  module: 'uh',
  tool: name.replace(/[.-]/g, '_'),
  labels: { en: name, et: name },
  hints: {},
  schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' } } },
  fields,
  ...extra,
});

const catalogOf = (...commands: Raw[]) => adaptCatalog({ version: 'sha256:test', languages: ['en', 'et'], commands, events: [] });

function commandOf(raw: Raw): CommandMeta {
  const c = catalogOf(raw).commands[0];
  if (!c) throw new Error('no command');
  return c;
}

function named(fields: readonly FieldMeta[] | undefined, name: string): FieldMeta {
  const f = (fields ?? []).find((x) => x.name === name);
  if (!f) throw new Error(`no field ${name}; there are ${(fields ?? []).map((x) => x.name).join(', ')}`);
  return f;
}

describe('UH20 money comes from the metadata', () => {
  const command = commandOf(
    serverCommand('uh.record-payment', [
      serverField('currency', 'text'),
      serverField('fee', 'number', { scale: 4, money: true }),
      serverField('rate', 'number', { scale: 6 }),
      serverField('lines', 'array'),
      serverField('lines[].quantity', 'number', { scale: 6 }),
      serverField('lines[].unitPrice', 'number', { scale: 6, money: true, currencyField: 'currency' }),
    ]),
  );

  it('a number field with money: true and a currency field is money in that currency, without a scale', () => {
    // [SCENARIO] UH20: before #199 the adapter made every number a decimal and only a designed view's hint made it money.
    const unitPrice = named(named(command.fields, 'lines').fields, 'unitPrice');
    expect(unitPrice.type).toBe('money');
    expect(unitPrice.currencyField).toBe('currency');
    expect(unitPrice.scale, 'money shows at least two decimals and never rounds what was typed').toBeUndefined();
  });

  it('money in the base currency has no currency field', () => {
    const fee = named(command.fields, 'fee');
    expect(fee.type).toBe('money');
    expect(fee.currencyField).toBeUndefined();
  });

  it('a number field without money stays a decimal with its scale', () => {
    expect(named(command.fields, 'rate')).toMatchObject({ type: 'decimal', scale: 6 });
    expect(named(named(command.fields, 'lines').fields, 'quantity')).toMatchObject({ type: 'decimal', scale: 6 });
  });
});

describe('UH21 ui hints become FieldMeta.hints', () => {
  const command = commandOf(
    serverCommand('uh.record-payment', [
      serverField('amount', 'number', { money: true, ui: { group: 'payment', importance: 'primary' } }),
      serverField('bankAccount', 'text', { reference: 'bank-account', ui: { group: 'payment', widget: 'lookup' } }),
      serverField('note', 'text', { required: false, nullable: true, ui: { group: 'notes', importance: 'tertiary', widget: 'text' } }),
      serverField('channel', 'text', { required: false, nullable: true, ui: { hidden: true } }),
      serverField('odd', 'text', { ui: { widget: 'slider', importance: 'urgent', group: 'payment' } }),
      serverField('plain', 'text'),
    ]),
  );

  it('group, importance, widget and hidden are taken as generated', () => {
    expect(named(command.fields, 'amount').hints).toEqual({ group: 'payment', importance: 'primary' });
    expect(named(command.fields, 'bankAccount').hints).toEqual({ group: 'payment', widget: 'lookup' });
    expect(named(command.fields, 'note').hints).toEqual({ group: 'notes', importance: 'tertiary', widget: 'text' });
    expect(named(command.fields, 'channel').hints).toEqual({ hidden: true });
  });

  it('a widget or importance the client does not know is left out, the rest kept', () => {
    expect(named(command.fields, 'odd').hints).toEqual({ group: 'payment' });
  });

  it('a field without ui has no hints', () => {
    expect(named(command.fields, 'plain').hints).toBeUndefined();
  });
});

describe('UH22 groups come from the command', () => {
  const command = commandOf(
    serverCommand(
      'uh.record-payment',
      [
        serverField('customerId', 'uuid', { reference: 'customer' }),
        serverField('note', 'text', { required: false, nullable: true, ui: { group: 'notes' } }),
        serverField('amount', 'number', { money: true, ui: { group: 'payment', importance: 'primary' } }),
        serverField('fee', 'number', { money: true, ui: { group: 'payment', importance: 'tertiary' } }),
      ],
      {
        groups: [
          { id: 'payment', labels: { en: 'Payment', et: 'Makse' } },
          { id: 'notes', labels: { en: 'Notes' } },
        ],
      },
    ),
  );

  it('groups keep their order; a missing Estonian label falls back to English', () => {
    expect(command.groups).toEqual([
      { id: 'payment', label: { en: 'Payment', et: 'Makse' } },
      { id: 'notes', label: { en: 'Notes', et: 'Notes' } },
    ]);
  });

  it('the generated form has a titled section per group in that order and the tertiary field under More fields', () => {
    const layout = layoutForm(command, { width: 1280 });
    expect(layout.sections.map((s) => s.id)).toEqual(['main', 'payment', 'notes', 'more']);
    expect(layout.sections[1]!.title).toEqual({ en: 'Payment', et: 'Makse' });
    expect(layout.sections[1]!.items.map((i) => i.path)).toEqual(['amount']);
    expect(layout.sections[1]!.items[0]!.widget).toBe('money');
    expect(layout.sections[3]!.collapsed).toBe(true);
    expect(layout.sections[3]!.items.map((i) => i.path)).toEqual(['fee']);
  });
});

describe('UH23 the new record\'s id comes from newId, never from names', () => {
  it('customer.create with a uuid customerId and no newId keeps it a visible text field', () => {
    // [SCENARIO] UH23: the old rule hid "<entity>Id" in "<entity>.create"; the contract now says which id is new.
    const customerId = named(commandOf(serverCommand('customer.create', [serverField('customerId', 'uuid'), serverField('name', 'text')])).fields, 'customerId');
    expect(customerId.type).toBe('text');
    expect(customerId.hints?.hidden).toBeUndefined();
  });

  it.each([
    ['crm.log-interaction', 'interactionId'],
    ['sales.create-quote', 'quoteId'],
  ])('%s without newId: %s is not hidden by its name', (name, idField) => {
    const f = named(commandOf(serverCommand(name, [serverField(idField, 'uuid')])).fields, idField);
    expect(f.type).toBe('text');
  });

  it('any member with newId: true is a hidden id the client draws, whatever the command is called', () => {
    const draftKey = named(commandOf(serverCommand('x.do', [serverField('draftKey', 'uuid', { newId: true }), serverField('name', 'text')])).fields, 'draftKey');
    expect(draftKey).toMatchObject({ type: 'id', hints: { hidden: true } });
    expect(draftKey.reference).toBeUndefined();
  });

  it('newId in a create command hides that member only', () => {
    const command = commandOf(
      serverCommand('order.create', [serverField('orderId', 'uuid', { newId: true }), serverField('customerId', 'uuid', { reference: 'customer' })]),
    );
    expect(named(command.fields, 'orderId').type).toBe('id');
    expect(named(command.fields, 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' } });
  });
});

describe('UH24 schema-shaped metadata', () => {
  it('x-new-id makes a schema property a hidden id', () => {
    const command = adaptCommand({
      name: 'x.do',
      schema: {
        type: 'object',
        properties: { token: { type: 'string', format: 'uuid', 'x-new-id': true }, name: { type: 'string' } },
        required: ['token', 'name'],
      },
    });
    expect(named(command.fields, 'token')).toMatchObject({ type: 'id', hints: { hidden: true } });
    expect(named(command.fields, 'name').type).toBe('text');
  });
});

describe('UH25 palette keywords are exactly the generated ones', () => {
  it('a create command without keywords gets none', () => {
    // [SCENARIO] UH25: "new"/"uus" were added to every "<entity>.create" by name; [Keywords] on the record says them now.
    expect(commandOf(serverCommand('customer.create', [])).keywords).toBeUndefined();
  });

  it('a create command with keywords gets exactly them', () => {
    expect(commandOf(serverCommand('vendor.create', [], { keywords: { en: ['supplier'] } })).keywords).toEqual({ en: ['supplier'] });
  });
});

describe('UH26 the adapter has no name-based UI guesses left', () => {
  // Code only: comment lines may say what the adapter no longer does.
  const source = readFileSync(resolve(process.cwd(), 'src/api/adapt.ts'), 'utf-8')
    .split('\n')
    .filter((line) => !/^\s*(\/\/|\/\*|\*)/.test(line))
    .join('\n');

  it.each([
    ['a ".create" command-name test', /\.create\b|endsWith\(\s*['"`]\.create/],
    ['a create-/log- command-name pattern', /create\|log|\(\?:create/],
    ['the palette words "new" / "uus"', /['"`](new|uus)['"`]/],
    ['an "<entity>Id" built from a name', /}Id`|\+\s*['"`]Id['"`]/],
  ])('no %s', (_what, pattern) => {
    expect(source).not.toMatch(pattern);
  });
});

describe('UH20/UH31 the real contracts: designed forms need no currency hint', () => {
  const catalog = adaptCatalog(JSON.parse(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
  const command = (name: string): CommandMeta => {
    const c = catalog.commands.find((x) => x.name === name);
    if (!c) throw new Error(`the real metadata has no command ${name}`);
    return c;
  };

  it.each([
    ['sales.post-invoice', 'lines', 'unitPrice'],
    ['purchase.post-invoice', 'lines', 'unitPrice'],
    ['sales.create-quote', 'lines', 'unitPrice'],
    ['payment.record-received', 'applications', 'amount'],
    ['payment.record-made', 'applications', 'amount'],
  ])('%s %s[].%s is money in the command currency from the metadata alone', (name, lines, child) => {
    expect(named(named(command(name).fields, lines).fields, child)).toMatchObject({ type: 'money', currencyField: 'currency' });
  });

  it.each([['payment.record-received'], ['payment.record-made']])('%s amount is money in the command currency', (name) => {
    expect(named(command(name).fields, 'amount')).toMatchObject({ type: 'money', currencyField: 'currency' });
  });

  it.each([
    ['identity.invite-person', 'invitationId'],
    ['payment-file.create', 'fileId'],
    ['project-entry.record-time', 'entryId'],
    ['project-entry.record-expense', 'entryId'],
    ['customer.create', 'customerId'],
  ])('%s: %s is a hidden id the client draws', (name, idField) => {
    expect(named(command(name).fields, idField)).toMatchObject({ type: 'id', hints: { hidden: true } });
  });
});
