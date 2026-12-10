import type { Explanation } from '../contracts/types';
import { compareDecimals } from '../format/decimal';
import { allRecords } from '../test/recordFixtures';
import { adaptCatalog, adaptExplanation, adaptHistory, adaptRecord, adaptResult, parseJsonExact } from './adapt';
import { serializeExplainRequest } from './serialize';

// The explain and history wire (#118, #119; spec section A). The server sends decimals and sequences as
// JSON numbers; the browser reads them with parseJsonExact, so they arrive as their exact text. Amounts
// must stay exact to the cent (CLAUDE.md: money is decimal, never double), and sequences are longs that
// a JS number would corrupt above 2^53. A test helper also feeds plain JS numbers, as a hand-built body
// or a mock would, and those must end up as the same strings.

const same = (actual: string, expected: string) => expect(compareDecimals(actual, expected), `${actual} must equal ${expected}`).toBe(0);

/** The server's ExplanationResponse for E1 (the receivables balance of cust-1), as JSON text. */
const balanceJson = `{
  "target": { "kind": "balance", "account": null, "party": { "kind": "customer", "id": "cust-1" }, "from": null, "to": null },
  "amount": 372.00,
  "currency": "EUR",
  "entryCount": 1,
  "truncated": false,
  "entries": [
    {
      "sequence": 9007199254740993,
      "postingDate": "2026-11-05",
      "documentNo": "SI-1",
      "description": "Sales invoice SI-1",
      "amount": 0.00,
      "lines": [
        { "index": 0, "account": "1200", "amount": 372.00, "currency": "EUR", "description": "Põhja Puit OÜ",
          "party": { "kind": "customer", "id": "cust-1" }, "taxDate": null, "sourceAmount": null, "sourceCurrency": null,
          "dimensions": {}, "facts": [] },
        { "index": 1, "account": "3000", "amount": -300.00, "currency": "EUR", "description": "Consulting",
          "party": null, "taxDate": null, "sourceAmount": null, "sourceCurrency": null, "dimensions": {}, "facts": [] },
        { "index": 2, "account": "2410", "amount": -72.00, "currency": "EUR", "description": null,
          "party": null, "taxDate": "2026-11-05", "sourceAmount": null, "sourceCurrency": null, "dimensions": {},
          "facts": [
            { "code": "tax.rate", "label": "Tax rate (%)", "value": "24", "source": "finance.tax-category/demo:STANDARD" },
            { "code": "tax.base", "label": "Tax base", "value": "300.00", "source": null }
          ] }
      ],
      "command": {
        "commandId": "11111111-1111-4111-8111-111111111111",
        "command": "sales.post-invoice",
        "planId": "99999999-9999-4999-8999-999999999999",
        "actor": { "id": "intake", "kind": "agent" },
        "onBehalfOf": { "id": "accountant@dev", "kind": "person" },
        "committedAt": "2026-11-05T09:00:00+00:00",
        "reason": "Matched to the signed order.",
        "sources": [ { "kind": "email", "id": "msg-1", "contentHash": "sha256:ab12", "label": "Order from Põhja Puit" } ],
        "policyDecisions": [],
        "reads": [ { "kind": "version", "stream": "sales.customer/cust-1", "version": 3, "value": null } ],
        "events": [
          { "stream": "sales.invoice/SI-1", "version": 1, "type": "sales.invoice-posted" },
          { "stream": "sales.customer/cust-1", "version": 4, "type": "customer.balance-changed" }
        ]
      }
    }
  ]
}`;

describe('adaptExplanation: the server body read with parseJsonExact', () => {
  const explanation: Explanation = adaptExplanation(parseJsonExact(balanceJson));
  const entry = explanation.entries[0]!;

  it('keeps amounts exact, as the decimal text the server wrote', () => {
    expect(explanation.amount).toBe('372.00');
    expect(entry.lines[0]!.amount).toBe('372.00');
    expect(entry.lines[1]!.amount).toBe('-300.00');
    expect(explanation.currency).toBe('EUR');
  });

  it('counts and indexes are numbers; truncated is a boolean', () => {
    expect(explanation.entryCount).toBe(1);
    expect(explanation.truncated).toBe(false);
    expect(entry.lines.map((l) => l.index)).toEqual([0, 1, 2]);
  });

  it('a sequence above 2^53 stays exact as a digit string', () => {
    // 9007199254740993 as a JS number is 9007199254740992: drilling in would explain the wrong entry.
    expect(entry.sequence).toBe('9007199254740993');
  });

  it('splits a signed amount into debit and credit (debit positive)', () => {
    const [receivable, revenue, vat] = entry.lines;
    same(receivable!.debit, '372.00');
    same(receivable!.credit, '0');
    same(revenue!.debit, '0');
    expect(revenue!.credit).toBe('300.00');
    expect(vat!.credit).toBe('72.00');
    same(vat!.debit, '0');
  });

  it('keeps line account, currency, description, party and facts', () => {
    const [receivable, , vat] = entry.lines;
    expect(receivable!.account).toBe('1200');
    expect(receivable!.currency).toBe('EUR');
    expect(receivable!.description).toBe('Põhja Puit OÜ');
    expect(receivable!.party).toEqual({ kind: 'customer', id: 'cust-1' });
    expect(vat!.description).toBeNull();
    expect(vat!.party).toBeNull();
    expect(vat!.facts).toEqual([
      { code: 'tax.rate', label: 'Tax rate (%)', value: '24', source: 'finance.tax-category/demo:STANDARD' },
      { code: 'tax.base', label: 'Tax base', value: '300.00', source: null },
    ]);
  });

  it('keeps entry date, document and description', () => {
    expect(entry.postingDate).toBe('2026-11-05');
    expect(entry.documentNo).toBe('SI-1');
    expect(entry.description).toBe('Sales invoice SI-1');
    same(entry.amount, '0');
  });

  it('the command trace: actor, on behalf of, time, reason, evidence', () => {
    const command = entry.command;
    expect(command.commandId).toBe('11111111-1111-4111-8111-111111111111');
    expect(command.command).toBe('sales.post-invoice');
    expect(command.actor).toEqual({ id: 'intake', kind: 'agent' });
    expect(command.onBehalfOf).toEqual({ id: 'accountant@dev', kind: 'person' });
    expect(Date.parse(command.committedAt)).toBe(Date.parse('2026-11-05T09:00:00Z'));
    expect(command.reason).toBe('Matched to the signed order.');
    expect(command.sources).toEqual([{ kind: 'email', id: 'msg-1', contentHash: 'sha256:ab12', label: 'Order from Põhja Puit' }]);
  });

  it('the command\'s events become their streams, in order (the source document is among them)', () => {
    expect(entry.command.streams).toEqual(['sales.invoice/SI-1', 'sales.customer/cust-1']);
  });

  it('echoes a balance target', () => {
    expect(explanation.target.kind).toBe('balance');
    const target = explanation.target as Extract<Explanation['target'], { kind: 'balance' }>;
    expect(target.party).toEqual({ kind: 'customer', id: 'cust-1' });
    expect(target.account == null).toBe(true);
  });
});

describe('adaptExplanation: other targets and shapes', () => {
  it('a line target echoes its sequence as a digit string and its line as a number', () => {
    const explanation = adaptExplanation(
      parseJsonExact('{"target":{"kind":"line","sequence":17,"line":2},"amount":-72.00,"currency":"EUR","entryCount":1,"truncated":false,"entries":[]}'),
    );
    expect(explanation.target).toEqual({ kind: 'line', sequence: '17', line: 2 });
    expect(explanation.amount).toBe('-72.00');
  });

  it('an entry target echoes its sequence; a document target its number', () => {
    const entry = adaptExplanation(parseJsonExact('{"target":{"kind":"entry","sequence":42},"amount":0,"currency":null,"entryCount":0,"truncated":false,"entries":[]}'));
    expect(entry.target).toEqual({ kind: 'entry', sequence: '42' });
    const doc = adaptExplanation(parseJsonExact('{"target":{"kind":"document","documentNo":"SI-1"},"amount":0.00,"currency":"EUR","entryCount":1,"truncated":true,"entries":[]}'));
    expect(doc.target).toEqual({ kind: 'document', documentNo: 'SI-1' });
    expect(doc.truncated).toBe(true);
  });

  it('a balance with no lines: amount 0, currency null, no entries', () => {
    const explanation = adaptExplanation(
      parseJsonExact('{"target":{"kind":"balance","account":"1200"},"amount":0,"currency":null,"entryCount":0,"truncated":false,"entries":[]}'),
    );
    same(explanation.amount, '0');
    expect(explanation.currency).toBeNull();
    expect(explanation.entryCount).toBe(0);
    expect(explanation.entries).toEqual([]);
  });

  it('plain JS numbers (a hand-built body) become the same strings', () => {
    const explanation = adaptExplanation({
      target: { kind: 'line', sequence: 17, line: 2 },
      amount: -72,
      currency: 'EUR',
      entryCount: 1,
      truncated: false,
      entries: [
        {
          sequence: 17,
          postingDate: '2026-11-05',
          documentNo: 'SI-1',
          description: null,
          amount: -72,
          lines: [{ index: 2, account: '2410', amount: -72.5, currency: 'EUR', description: null, party: null, facts: [] }],
          command: {
            commandId: 'c-1',
            command: 'sales.post-invoice',
            actor: { id: 'admin@dev', kind: 'person' },
            onBehalfOf: null,
            committedAt: '2026-11-05T09:00:00Z',
            reason: null,
            sources: [],
            events: [{ stream: 'sales.invoice/SI-1', version: 1, type: 'sales.invoice-posted' }],
          },
        },
      ],
    });
    expect(typeof explanation.amount).toBe('string');
    same(explanation.amount, '-72');
    expect(explanation.target).toEqual({ kind: 'line', sequence: '17', line: 2 });
    const entry = explanation.entries[0]!;
    expect(entry.sequence).toBe('17');
    expect(typeof entry.amount).toBe('string');
    const line = entry.lines[0]!;
    expect(line.index).toBe(2);
    expect(line.amount).toBe('-72.5');
    same(line.credit, '72.5');
    same(line.debit, '0');
    expect(entry.command.streams).toEqual(['sales.invoice/SI-1']);
  });

  it('missing or null optional members read as null or empty lists', () => {
    // A person-less caller gets null reasons and labels (design rule 7); older servers may omit
    // members. Nothing may come through as undefined where the model says null.
    const explanation = adaptExplanation(
      parseJsonExact(`{
        "target": { "kind": "document", "documentNo": "SI-1" },
        "amount": 0.00, "currency": "EUR", "entryCount": 1, "truncated": false,
        "entries": [ {
          "sequence": 5, "postingDate": "2026-11-05",
          "amount": 0.00,
          "lines": [ { "index": 0, "account": "1200", "amount": 1.00, "currency": "EUR" } ],
          "command": {
            "commandId": "c-1", "command": "sales.post-invoice",
            "actor": { "id": "intake", "kind": "agent" },
            "committedAt": "2026-11-05T09:00:00Z",
            "sources": [ { "kind": "email", "id": "msg-1" } ]
          }
        } ]
      }`),
    );
    const entry = explanation.entries[0]!;
    expect(entry.documentNo).toBeNull();
    expect(entry.description).toBeNull();
    const line = entry.lines[0]!;
    expect(line.description).toBeNull();
    expect(line.party).toBeNull();
    expect(line.facts).toEqual([]);
    expect(entry.command.onBehalfOf).toBeNull();
    expect(entry.command.reason).toBeNull();
    expect(entry.command.streams).toEqual([]);
    expect(entry.command.sources).toEqual([{ kind: 'email', id: 'msg-1', contentHash: null, label: null }]);
  });
});

describe('adaptHistory', () => {
  const historyJson = `{
    "record": "sales.customer/cust-2",
    "version": 2,
    "changes": [
      { "fromVersion": 0, "toVersion": 1, "commandId": "00000000-0000-0000-0000-000000000000", "command": null,
        "actor": null, "onBehalfOf": null, "reason": null, "at": "2026-11-02T09:05:00+00:00",
        "events": ["customer.created"], "before": null, "after": { "name": "Aknad ja Uksed AS", "paymentTermsDays": 14 },
        "fields": [ { "field": "name", "before": null, "after": "Aknad ja Uksed AS" }, { "field": "paymentTermsDays", "before": null, "after": "14" } ] },
      { "fromVersion": 1, "toVersion": 2, "commandId": "44444444-4444-4444-8444-444444444444", "command": "customer.update",
        "actor": { "id": "intake", "kind": "agent" }, "onBehalfOf": { "id": "accountant@dev", "kind": "person" },
        "reason": "The signed contract says 21 days.", "at": "2026-11-04T14:40:00+00:00",
        "events": ["customer.updated"], "before": { "paymentTermsDays": 14 }, "after": { "paymentTermsDays": 21 },
        "fields": [ { "field": "paymentTermsDays", "before": "14", "after": "21" } ] }
    ]
  }`;
  const history = adaptHistory(parseJsonExact(historyJson));

  it('keeps the record and its version as a number', () => {
    expect(history.record).toBe('sales.customer/cust-2');
    expect(history.version).toBe(2);
  });

  it('an empty Guid means "no command" (a migration seed): commandId null', () => {
    expect(history.changes[0]!.commandId).toBeNull();
    expect(history.changes[0]!.command).toBeNull();
    expect(history.changes[0]!.actor).toBeNull();
  });

  it('keeps every change oldest first with versions as numbers', () => {
    expect(history.changes.map((c) => [c.fromVersion, c.toVersion])).toEqual([
      [0, 1],
      [1, 2],
    ]);
  });

  it('keeps who, for whom, why, when, events and changed fields', () => {
    const change = history.changes[1]!;
    expect(change.commandId).toBe('44444444-4444-4444-8444-444444444444');
    expect(change.command).toBe('customer.update');
    expect(change.actor).toEqual({ id: 'intake', kind: 'agent' });
    expect(change.onBehalfOf).toEqual({ id: 'accountant@dev', kind: 'person' });
    expect(change.reason).toBe('The signed contract says 21 days.');
    expect(Date.parse(change.at)).toBe(Date.parse('2026-11-04T14:40:00Z'));
    expect(change.events).toEqual(['customer.updated']);
    expect(change.fields).toEqual([{ field: 'paymentTermsDays', before: '14', after: '21' }]);
    expect(history.changes[0]!.fields).toEqual([
      { field: 'name', before: null, after: 'Aknad ja Uksed AS' },
      { field: 'paymentTermsDays', before: null, after: '14' },
    ]);
  });

  it('a stream with no events: version 0, no changes', () => {
    const empty = adaptHistory(parseJsonExact('{"record":"sales.customer/cust-9","version":0,"changes":[]}'));
    expect(empty).toEqual({ record: 'sales.customer/cust-9', version: 0, changes: [] });
  });

  it('missing optional members read as null and empty lists', () => {
    const sparse = adaptHistory({ record: 'sales.customer/cust-1', version: 1, changes: [{ fromVersion: 0, toVersion: 1, at: '2026-11-02T09:00:00Z' }] });
    const change = sparse.changes[0]!;
    expect(change.commandId).toBeNull();
    expect(change.command).toBeNull();
    expect(change.actor).toBeNull();
    expect(change.onBehalfOf).toBeNull();
    expect(change.reason).toBeNull();
    expect(change.events).toEqual([]);
    expect(change.fields).toEqual([]);
  });
});

describe('adaptRecord', () => {
  it('keeps id, entity, stream and version; numbers in values become canonical decimal strings', () => {
    const record = adaptRecord(
      parseJsonExact(`{
        "id": "SI-1", "entity": "sales-invoice", "stream": "sales.invoice/SI-1", "version": 2,
        "values": { "no": "SI-1", "total": 372.00, "postingDate": "2026-11-05", "credited": false, "note": null,
                    "lines": [ { "description": "Consulting", "quantity": 3, "unitPrice": 100.00 } ] }
      }`),
    );
    expect(record.id).toBe('SI-1');
    expect(record.entity).toBe('sales-invoice');
    expect(record.stream).toBe('sales.invoice/SI-1');
    expect(record.version).toBe(2);
    expect(record.values['no']).toBe('SI-1');
    expect(record.values['total']).toBe('372.00');
    expect(record.values['postingDate']).toBe('2026-11-05');
    expect(record.values['credited']).toBe(false);
    expect(record.values['note']).toBeNull();
    const lines = record.values['lines'] as Record<string, unknown>[];
    expect(lines[0]).toEqual({ description: 'Consulting', quantity: '3', unitPrice: '100.00' });
  });

  it('plain JS numbers become strings too', () => {
    const record = adaptRecord({
      id: 'cust-1',
      entity: 'customer',
      stream: 'sales.customer/cust-1',
      version: 1,
      values: { name: 'Põhja Puit OÜ', paymentTermsDays: 14, balance: 372.5 },
    });
    expect(record.values['paymentTermsDays']).toBe('14');
    expect(record.values['balance']).toBe('372.5');
    expect(record.values['name']).toBe('Põhja Puit OÜ');
  });
});

describe('adaptCatalog: record types', () => {
  it('keeps `records` (the mock ships them in the client shape until the server generates them)', () => {
    const catalog = adaptCatalog({ version: '1', commands: [], queries: [], records: allRecords });
    expect(catalog.records).toEqual(allRecords);
  });

  it('numbers in record metadata stay numbers when the catalog is read with parseJsonExact', () => {
    // The browser reads GET /contracts with parseJsonExact, which turns every JSON number into its text.
    // A record type's `scale` or `order` must still be a number, as the model says.
    const catalog = adaptCatalog(parseJsonExact(JSON.stringify({ version: '1', commands: [], queries: [], records: allRecords })));
    const invoice = catalog.records!.find((r) => r.entity === 'sales-invoice')!;
    const quantity = invoice.fields.find((f) => f.name === 'lines')!.fields!.find((f) => f.name === 'quantity')!;
    expect(quantity.scale).toBe(6);
    expect(catalog.records).toEqual(allRecords);
  });

  it('a catalog without records has none', () => {
    const catalog = adaptCatalog({ version: '1', commands: [], queries: [] });
    expect(catalog.records ?? []).toEqual([]);
  });
});

describe('adaptResult: event streams', () => {
  it('keeps the stream of each event in the flat (mock) shape', () => {
    const result = adaptResult(
      {
        status: 'committed',
        commandId: 'c-1',
        events: [
          { type: 'sales.credit-memo-posted', stream: 'sales.credit-memo/SC-1', data: { no: 'SC-1' } },
          { type: 'sales.invoice-credited', stream: 'sales.invoice/SI-1', data: { invoiceNo: 'SI-1', creditMemoNo: 'SC-1' } },
        ],
        journalLines: [],
        numbers: [],
        errors: [],
      },
      'committed',
      'c-1',
    );
    expect(result.events.map((e) => e.stream)).toEqual(['sales.credit-memo/SC-1', 'sales.invoice/SI-1']);
    expect(result.events[0]!.data).toEqual({ no: 'SC-1' });
  });

  it('keeps the stream of each event in the plan shape', () => {
    const result = adaptResult(
      {
        committed: true,
        succeeded: true,
        steps: [{ commandId: 'c-1', events: [{ stream: 'sales.invoice/SI-1', type: 'sales.invoice-posted', data: { no: 'SI-1' } }] }],
        errors: [],
      },
      'committed',
      'c-1',
    );
    expect(result.events).toEqual([{ type: 'sales.invoice-posted', stream: 'sales.invoice/SI-1', data: { no: 'SI-1' } }]);
  });
});

/** Asserts `"key": <literal>` appears in the raw JSON text (whitespace allowed around the colon). */
function expectLiteral(json: string, key: string, literal: string) {
  const escaped = literal.replace(/[.*+?^${}()|[\]\\-]/g, '\\$&');
  expect(json).toMatch(new RegExp(`"${key}"\\s*:\\s*${escaped}(?=\\s*[,}\\]])`));
}

describe('serializeExplainRequest', () => {
  it('a balance target: the target, includeFreeText true, and no paging members when none are given', () => {
    const json = serializeExplainRequest({ kind: 'balance', party: { kind: 'customer', id: 'cust-1' } });
    const body = JSON.parse(json) as Record<string, unknown>;
    expect(body['includeFreeText']).toBe(true);
    const target = body['target'] as Record<string, unknown>;
    expect(target['kind']).toBe('balance');
    expect(target['party']).toEqual({ kind: 'customer', id: 'cust-1' });
    expect('maxEntries' in body).toBe(false);
    expect('after' in body).toBe(false);
  });

  it('a line target writes sequence and line as number literals, exactly (no float on the way)', () => {
    // The server refuses numbers in strings, and 9007199254740993 through a JS number becomes ...992.
    const json = serializeExplainRequest({ kind: 'line', sequence: '9007199254740993', line: 2 });
    expectLiteral(json, 'sequence', '9007199254740993');
    expectLiteral(json, 'line', '2');
    expect(json).not.toMatch(/"sequence"\s*:\s*"/);
    const body = parseJsonExact(json) as Record<string, unknown>;
    expect(body['target']).toEqual({ kind: 'line', sequence: '9007199254740993', line: '2' });
    expect(body['includeFreeText']).toBe(true);
  });

  it('an entry target writes its sequence as a number literal', () => {
    const json = serializeExplainRequest({ kind: 'entry', sequence: '17' });
    expectLiteral(json, 'sequence', '17');
    expect(JSON.parse(json).target).toEqual({ kind: 'entry', sequence: 17 });
  });

  it('a document target writes its number as a string', () => {
    const json = serializeExplainRequest({ kind: 'document', documentNo: 'SI-1' });
    expect(JSON.parse(json).target).toEqual({ kind: 'document', documentNo: 'SI-1' });
  });

  it('the next page: after (the last sequence) as a number literal, and maxEntries', () => {
    const json = serializeExplainRequest({ kind: 'balance', party: { kind: 'customer', id: 'cust-1' } }, { after: '9007199254740993', maxEntries: 50 });
    expectLiteral(json, 'after', '9007199254740993');
    expectLiteral(json, 'maxEntries', '50');
    expect(JSON.parse(json).includeFreeText).toBe(true);
  });

  it('only the paging member given is written', () => {
    const onlyMax = JSON.parse(serializeExplainRequest({ kind: 'document', documentNo: 'SI-1' }, { maxEntries: 10 })) as Record<string, unknown>;
    expect(onlyMax['maxEntries']).toBe(10);
    expect('after' in onlyMax).toBe(false);
    const onlyAfter = serializeExplainRequest({ kind: 'document', documentNo: 'SI-1' }, { after: '17' });
    expectLiteral(onlyAfter, 'after', '17');
    expect('maxEntries' in (JSON.parse(onlyAfter) as Record<string, unknown>)).toBe(false);
  });
});
