import type { CommandMeta } from '../contracts/types';
import { customerCreate, salesPostInvoice } from '../test/fixtures';
import { serializeCommand } from './serialize';

// Money is exact decimal, never float (CLAUDE.md), all the way to the wire: the form holds
// "100.10" and the server's decimal must receive 100.10, not 100.1 via a double and certainly not
// 100.09999999999999. JSON numbers are arbitrary-precision text, so the only safe path is writing
// the canonical string as the literal.

/** Asserts `"key": <literal>` appears in the raw JSON text. */
function expectLiteral(json: string, key: string, literal: string) {
  const escaped = literal.replace(/[.*+?^${}()|[\]\\-]/g, '\\$&');
  expect(json).toMatch(new RegExp(`"${key}"\\s*:\\s*${escaped}(?=\\s*[,}\\]])`));
}

describe('serializeCommand', () => {
  const invoicePayload = {
    commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11',
    customerId: { id: 'c-1', label: 'Acme OÜ' },
    postingDate: '2026-11-05',
    currency: 'EUR',
    lines: [
      { description: 'Consulting', quantity: '2.500', unitPrice: '100.10', vatCode: 'STD' },
      { description: 'Discount', quantity: '1', unitPrice: '-0.04', vatCode: 'STD' },
    ],
  };

  it('writes money as the exact decimal literal, keeping trailing zeros', () => {
    const json = serializeCommand(salesPostInvoice, invoicePayload);
    expectLiteral(json, 'unitPrice', '100.10');
    expectLiteral(json, 'quantity', '2.500');
    expectLiteral(json, 'unitPrice', '-0.04');
  });

  it('produces valid JSON with the expected structure', () => {
    const parsed = JSON.parse(serializeCommand(salesPostInvoice, invoicePayload));
    expect(parsed).toEqual({
      commandId: '7d4f1c1e-3f52-4c3e-9a51-0f6d2d0b8a11',
      customerId: 'c-1',
      postingDate: '2026-11-05',
      currency: 'EUR',
      lines: [
        { description: 'Consulting', quantity: 2.5, unitPrice: 100.1, vatCode: 'STD' },
        { description: 'Discount', quantity: 1, unitPrice: -0.04, vatCode: 'STD' },
      ],
    });
  });

  it('a reference written as a lookup option becomes just its id', () => {
    const json = serializeCommand(salesPostInvoice, invoicePayload);
    expectLiteral(json, 'customerId', '"c-1"');
    expect(json).not.toContain('Acme');
  });

  it('keeps amounts beyond float precision exact', () => {
    const json = serializeCommand(salesPostInvoice, {
      ...invoicePayload,
      lines: [{ description: 'Big', quantity: '1', unitPrice: '12345678901234567.89', vatCode: 'STD' }],
    });
    expectLiteral(json, 'unitPrice', '12345678901234567.89');
  });

  it('writes integers as numbers and "" as null', () => {
    const json = serializeCommand(customerCreate, {
      commandId: 'id-1',
      name: 'Acme OÜ',
      registrationNumber: '',
      paymentTermsDays: '14',
      postingGroup: 'DOMESTIC',
      notes: undefined,
      vatNumber: null,
    });
    expectLiteral(json, 'paymentTermsDays', '14');
    const parsed = JSON.parse(json);
    expect(parsed.registrationNumber).toBeNull();
    expect(parsed.notes).toBeNull();
    expect(parsed.vatNumber).toBeNull();
    expect(parsed.name).toBe('Acme OÜ');
    expect(parsed.postingGroup).toBe('DOMESTIC');
  });

  it('an empty number becomes null, not 0', () => {
    // 0 days of payment terms is a real business value; blank must not turn into it.
    const parsed = JSON.parse(serializeCommand(customerCreate, { name: 'A', paymentTermsDays: '' }));
    expect(parsed.paymentTermsDays).toBeNull();
  });

  it('serializes lines with the line field metadata; a non-array lines value becomes []', () => {
    const blankQuantity = JSON.parse(
      serializeCommand(salesPostInvoice, {
        ...invoicePayload,
        lines: [{ description: 'X', quantity: '', unitPrice: '5', vatCode: '' }],
      }),
    );
    expect(blankQuantity.lines).toEqual([{ description: 'X', quantity: null, unitPrice: 5, vatCode: null }]);

    for (const lines of ['oops', 42, { 0: {} }]) {
      const parsed = JSON.parse(serializeCommand(salesPostInvoice, { ...invoicePayload, lines }));
      expect(parsed.lines).toEqual([]);
    }
  });

  it('writes booleans from "true"/"false" strings and from booleans', () => {
    const cmd: CommandMeta = {
      name: 'test.flags',
      module: 'test',
      label: { en: 'Flags', et: 'Lipud' },
      simulate: false,
      fields: [
        { name: 'active', type: 'boolean', required: false, label: { en: 'Active', et: 'Aktiivne' } },
        { name: 'blocked', type: 'boolean', required: false, label: { en: 'Blocked', et: 'Blokeeritud' } },
        { name: 'vip', type: 'boolean', required: false, label: { en: 'VIP', et: 'VIP' } },
      ],
    };
    const json = serializeCommand(cmd, { active: 'true', blocked: 'false', vip: true });
    expectLiteral(json, 'active', 'true');
    expectLiteral(json, 'blocked', 'false');
    expectLiteral(json, 'vip', 'true');
  });

  it('passes keys that are not in the metadata through', () => {
    const parsed = JSON.parse(serializeCommand(customerCreate, { name: 'A', extra: { a: 1, b: ['x'] } }));
    expect(parsed.extra).toEqual({ a: 1, b: ['x'] });
  });

  it.each(['1,5', '1e5', 'abc', '1.2.3', ' 12'])('throws on a non-canonical number %j', (value) => {
    // The form validates first; reaching here with "1,5" is a bug that must not reach the server
    // as a string or a guessed number.
    expect(() =>
      serializeCommand(salesPostInvoice, {
        ...invoicePayload,
        lines: [{ description: 'X', quantity: '1', unitPrice: value, vatCode: 'STD' }],
      }),
    ).toThrow();
    expect(() => serializeCommand(customerCreate, { name: 'A', paymentTermsDays: value })).toThrow();
  });
});
