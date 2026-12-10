import type { FieldMeta } from '../contracts/types';
import { adaptCatalog, adaptCommand, adaptResult, parseJsonExact } from './adapt';
import { HttpApiClient } from './http';

// The wire adapter: the server's generated UI metadata (flat fields with `path`, `kind`, `labels`)
// and its plan-shaped results become the client model; decimals never pass through a float.

const serverCatalog = {
  version: 'sha256:0123456789abcdef',
  languages: ['en', 'et'],
  commands: [
    {
      name: 'sales.post-invoice',
      module: 'sales',
      tool: 'sales_post_invoice',
      labels: { en: 'Post sales invoice', et: 'Kinnita müügiarve' },
      hints: {},
      schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' }, customerId: { type: 'string' } } },
      fields: [
        // `reference` added for the slice-1 polish: lookups now come from the generated metadata, not
        // from the "<entity>Id" name (a uuid without `reference` is plain text).
        { path: 'customerId', kind: 'uuid', required: true, nullable: false, labels: { en: 'Customer', et: 'Klient' }, hints: {}, reference: 'customer' },
        { path: 'postingDate', kind: 'date', required: true, nullable: false, labels: { en: 'Posting date' }, hints: { en: 'The date of the entry.' } },
        { path: 'lines', kind: 'array', required: true, nullable: false, labels: { en: 'Lines', et: 'Read' }, hints: {} },
        { path: 'lines[].quantity', kind: 'number', required: true, nullable: false, labels: { en: 'Quantity' }, hints: {}, scale: 3 },
        { path: 'lines[].vatCode', kind: 'enum', required: true, nullable: false, labels: { en: 'VAT' }, hints: {}, options: ['STD', 'ZERO'] },
        { path: 'address', kind: 'object', required: false, nullable: true, labels: { en: 'Address' }, hints: {} },
        { path: 'address.city', kind: 'text', required: false, nullable: true, labels: { en: 'City' }, hints: {} },
      ],
    },
  ],
  events: [],
};

describe('adaptCatalog: the server UI metadata', () => {
  const command = adaptCatalog(serverCatalog).commands[0]!;

  it('keeps name, module and both labels; missing Estonian falls back to English', () => {
    expect(command.name).toBe('sales.post-invoice');
    expect(command.module).toBe('sales');
    expect(command.label).toEqual({ en: 'Post sales invoice', et: 'Kinnita müügiarve' });
    expect(command.fields.find((f) => f.name === 'postingDate')!.label).toEqual({ en: 'Posting date', et: 'Posting date' });
  });

  it('adds the commandId the client generates, and builds lines from "lines[].x" paths', () => {
    expect(command.fields.map((f) => [f.name, f.type])).toEqual([
      ['commandId', 'id'],
      ['customerId', 'reference'],
      ['postingDate', 'date'],
      ['lines', 'lines'],
      // production-web.md mechanism 2 (#517): the object's declared member is a field after the command's own.
      ['address.city', 'text'],
    ]);
    const lines = command.fields.find((f) => f.name === 'lines')!;
    expect(lines.fields!.map((f) => [f.name, f.type, f.scale])).toEqual([
      ['quantity', 'decimal', 3],
      ['vatCode', 'enum', undefined],
    ]);
    expect(lines.fields![1]!.options!.map((o) => o.value)).toEqual(['STD', 'ZERO']);
  });

  it('a uuid field with `reference: "customer"` is a reference to customer; hints become help text', () => {
    expect(command.fields.find((f) => f.name === 'customerId')!.reference).toEqual({ entity: 'customer' });
    expect(command.fields.find((f) => f.name === 'postingDate')!.help).toEqual({ en: 'The date of the entry.', et: 'The date of the entry.' });
  });

  it('shows the members of a nested object as "{object}.{member}" fields (production-web.md mechanism 2, #517)', () => {
    // Was: "leaves out nested objects". The object itself is no field; its declared members are, labelled
    // "{object}: {member}" (English falls back where the member has no Estonian label).
    expect(command.fields.some((f) => f.name === 'address')).toBe(false);
    const city = command.fields.find((f) => f.name === 'address.city')!;
    expect([city.type, city.label.en]).toEqual(['text', 'Address: City']);
  });
});

describe('adaptCommand: lookups come from the generated `reference`', () => {
  // [SCENARIO] The server generates `reference` (a lookup entity name) on every field a person picks
  // from a list: a customer, a posting group, a tax category, an invoice. The old guess ("a uuid named
  // <entity>Id is a reference") missed every text code and could invent lookups that do not exist, so
  // the metadata alone decides now - for text and uuid fields, top level and in lines.
  const field = (path: string, kind: string, extra: Record<string, unknown> = {}) => ({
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
  const raw = (name: string, fields: unknown[]) =>
    ({
      name,
      module: name.split('.')[0],
      tool: name.replace(/[.-]/g, '_'),
      labels: { en: name, et: name },
      hints: {},
      schema: { type: 'object', properties: { commandId: { type: 'string', format: 'uuid' } } },
      fields,
    }) as unknown as Parameters<typeof adaptCommand>[0];
  const named = (fields: readonly FieldMeta[], name: string) => {
    const f = fields.find((x) => x.name === name);
    if (!f) throw new Error(`no field ${name}; there are ${fields.map((x) => x.name).join(', ')}`);
    return f;
  };

  it('a text field with a reference is a reference to that entity (customer.create postingGroup)', () => {
    const command = adaptCommand(raw('customer.create', [field('postingGroup', 'text', { reference: 'customer-posting-group' })]));
    expect(named(command.fields, 'postingGroup')).toMatchObject({ type: 'reference', reference: { entity: 'customer-posting-group' }, required: true });
  });

  it('a uuid field with a reference is a reference to that entity (sales.post-invoice customerId)', () => {
    const command = adaptCommand(raw('sales.post-invoice', [field('customerId', 'uuid', { reference: 'customer' })]));
    expect(named(command.fields, 'customerId')).toMatchObject({ type: 'reference', reference: { entity: 'customer' } });
  });

  it('the entity is taken as written, not derived from the field name', () => {
    // invoiceNo names a sales-invoice; nothing in the name says so.
    const command = adaptCommand(raw('sales.post-credit-memo', [field('invoiceNo', 'text', { reference: 'sales-invoice' })]));
    expect(named(command.fields, 'invoiceNo')).toMatchObject({ type: 'reference', reference: { entity: 'sales-invoice' } });
  });

  it('line fields with a reference are references (lines[].productGroup, lines[].taxCategory)', () => {
    const command = adaptCommand(
      raw('sales.post-invoice', [
        field('lines', 'array'),
        field('lines[].description', 'text'),
        field('lines[].productGroup', 'text', { reference: 'product-posting-group' }),
        field('lines[].taxCategory', 'text', { reference: 'tax-category' }),
      ]),
    );
    const lines = named(command.fields, 'lines').fields ?? [];
    expect(named(lines, 'productGroup')).toMatchObject({ type: 'reference', reference: { entity: 'product-posting-group' } });
    expect(named(lines, 'taxCategory')).toMatchObject({ type: 'reference', reference: { entity: 'tax-category' } });
    expect(named(lines, 'description').type, 'a line field without a reference stays text').toBe('text');
  });

  it('a uuid "<entity>Id" field WITHOUT a reference is plain text, not a guessed lookup', () => {
    const command = adaptCommand(raw('payment.register', [field('customerId', 'uuid'), field('bankAccountId', 'uuid', { required: false })]));
    for (const name of ['customerId', 'bankAccountId']) {
      const f = named(command.fields, name);
      expect(f.type, `${name} has no reference in the metadata, so it must be plain text`).toBe('text');
      expect(f.reference, `${name} must not get a guessed lookup`).toBeUndefined();
    }
  });

  it('a text field without a reference stays text', () => {
    const command = adaptCommand(raw('customer.create', [field('name', 'text')]));
    expect(named(command.fields, 'name').type).toBe('text');
    expect(named(command.fields, 'name').reference).toBeUndefined();
  });

  it.each([
    ['customer.create', 'customerId'],
    ['company.create', 'companyId'],
  ])('%s: the new record\'s own id %s stays a hidden id the client generates', (name, idField) => {
    // [SCENARIO] The create command takes the new record's id from the client (like commandId); a person
    // never types it and must not be asked to pick an existing record to create.
    // Changed for #199 (spec ui-hints UH23): the metadata says so with newId: true ([NewId] on the record); the
    // command and member names no longer decide it.
    const command = adaptCommand(raw(name, [field(idField, 'uuid', { newId: true }), field('name', 'text')]));
    expect(named(command.fields, idField)).toMatchObject({ type: 'id', hints: { hidden: true } });
    expect(named(command.fields, idField).reference).toBeUndefined();
  });
});

describe('adaptResult', () => {
  it('flattens the plan-shaped server result: signed amounts become debit and credit, numbers are previews', () => {
    const body = parseJsonExact(
      JSON.stringify({
        planId: 'p-1',
        mode: 'Simulate',
        committed: false,
        duplicate: false,
        succeeded: true,
        steps: [
          {
            command: 'sales.post-invoice',
            commandId: 'c-1',
            succeeded: true,
            events: [{ stream: 'invoice/SI-1', type: 'sales.invoice-posted', data: { number: 'SI-1' } }],
            journalEntries: [
              { postingDate: '2026-11-05', currency: 'EUR', lines: [{ account: '1200', amount: 0 }, { account: '3000', amount: 0 }] },
            ],
            numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }],
            errors: [],
          },
        ],
        errors: [],
      }).replace('"amount":0}', '"amount":434.00}').replace('"amount":0}', '"amount":-434.00}'),
    );
    const result = adaptResult(body, 'simulated', 'c-1');
    expect(result.status).toBe('simulated');
    expect(result.commandId).toBe('c-1');
    expect(result.journalLines).toEqual([
      { account: '1200', debit: '434.00', credit: '0', currency: 'EUR' },
      { account: '3000', debit: '0', credit: '434.00', currency: 'EUR' },
    ]);
    expect(result.numbers).toEqual([{ series: 'SI', number: 'SI-1', preview: true }]);
    expect(result.events.map((e) => e.type)).toEqual(['sales.invoice-posted']);
  });

  it('a committed plan is committed; its numbers are drawn', () => {
    const result = adaptResult(
      { committed: true, succeeded: true, steps: [{ commandId: 'c-1', numbers: [{ series: 'SI', sequence: 1, value: 'SI-1' }] }], errors: [] },
      'committed',
      'c-1',
    );
    expect(result.status).toBe('committed');
    expect(result.numbers[0]!.preview).toBe(false);
  });

  it('an error body is a refusal with typed errors', () => {
    const result = adaptResult(
      { errors: [{ code: 'period.closed', message: 'Closed.', field: 'postingDate', rule: 'period-open', suggestion: { command: 'period.reopen', reason: 'Reopen it.' } }] },
      'committed',
      'c-1',
    );
    expect(result.status).toBe('refused');
    expect(result.errors).toEqual([
      { code: 'period.closed', message: 'Closed.', field: 'postingDate', rule: 'period-open', suggestion: { command: 'period.reopen', reason: 'Reopen it.' } },
    ]);
  });
});

describe('parseJsonExact', () => {
  it('keeps number literals as their exact text', () => {
    expect(parseJsonExact('{"a":434.00,"b":12345678901234567.89}')).toEqual({ a: '434.00', b: '12345678901234567.89' });
  });
});

describe('HttpApiClient', () => {
  function client(response: { status: number; body: unknown }) {
    const calls: { url: string; init: RequestInit }[] = [];
    const fetch = vi.fn(async (url: string, init: RequestInit) => {
      calls.push({ url, init });
      const isCatalog = url.endsWith('/contracts');
      return new Response(JSON.stringify(isCatalog ? serverCatalog : response.body), { status: isCatalog ? 200 : response.status });
    });
    const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
    return { api, calls };
  }

  it('simulate posts the exact body to /commands/{name}/simulate with the token and company', async () => {
    const { api, calls } = client({ status: 200, body: { committed: false, succeeded: true, steps: [], errors: [] } });
    await api.simulate('sales.post-invoice', { commandId: 'c-1', customerId: { id: 'cust-1', label: 'Acme' }, postingDate: '2026-11-05', lines: [{ quantity: '2.500', vatCode: 'STD' }] }, 'co-1');
    const call = calls.find((c) => c.url.includes('/commands/'))!;
    expect(call.url).toBe('/api/commands/sales.post-invoice/simulate');
    expect(call.init.method).toBe('POST');
    const headers = call.init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer tok');
    expect(headers['X-Company-Id']).toBe('co-1');
    expect(call.init.body).toContain('"quantity":2.500');
    expect(call.init.body).toContain('"customerId":"cust-1"');
  });

  it('a 4xx with typed errors resolves as a refusal, not an exception', async () => {
    const { api } = client({ status: 422, body: { errors: [{ code: 'invoice.no-lines', message: 'Add a line.', field: 'lines' }] } });
    const result = await api.execute('sales.post-invoice', { commandId: 'c-1', lines: [] }, 'co-1');
    expect(result.status).toBe('refused');
    expect(result.errors[0]!.code).toBe('invoice.no-lines');
  });

  it('getPrincipal reads GET /principals/{id} in the company and returns the principal', async () => {
    // Assumption: the server's body has the client's Principal shape (id, kind, name, email, onBehalfOf).
    const body = { id: 'b1', kind: 'agent', name: 'MCP client', email: null, onBehalfOf: { id: 'a2', kind: 'person', name: 'Dev Accountant', email: 'accountant@dev', onBehalfOf: null } };
    const { api, calls } = client({ status: 200, body });
    const principal = await api.getPrincipal('b1', 'co-1');
    const call = calls.find((c) => c.url.includes('/principals/'))!;
    expect(call.url).toBe('/api/principals/b1');
    expect(call.init.method ?? 'GET').toBe('GET');
    expect((call.init.headers as Record<string, string>)['X-Company-Id']).toBe('co-1');
    expect(principal).toMatchObject({ id: 'b1', kind: 'agent', name: 'MCP client', email: null });
    expect(principal?.onBehalfOf).toMatchObject({ id: 'a2', kind: 'person', name: 'Dev Accountant' });
  });

  it('getPrincipal resolves null on 404', async () => {
    // [SCENARIO] A principal that is gone (or not visible in this company) is "not found", not a failure:
    // the UI then shows the id as before.
    const { api } = client({ status: 404, body: {} });
    await expect(api.getPrincipal('gone', 'co-1')).resolves.toBeNull();
  });

  it('a 5xx without typed errors throws', async () => {
    const { api } = client({ status: 503, body: {} });
    await expect(api.execute('sales.post-invoice', { commandId: 'c-1' }, 'co-1')).rejects.toThrow();
  });
});
