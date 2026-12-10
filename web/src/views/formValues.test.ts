import type { CommandMeta, FieldMeta } from '../contracts/types';
import { buildPayload, ROW_KEY } from './formValues';

// Review of #372 (spec fx-payments-write-off FX30): on a line, an optional yes/no left empty is left out of the payload so
// the contract's default applies (JSON null is neither yes nor no); a yes or a no is sent as given, and a required yes/no
// is always sent.

const field = (name: string, type: FieldMeta['type'], required = false): FieldMeta => ({ name, type, required, label: { en: name, et: name } });

const command: CommandMeta = {
  name: 'payment.record-received',
  module: 'payments',
  label: { en: 'Record payment', et: 'Registreeri laekumine' },
  simulate: true,
  fields: [
    field('commandId', 'id', true),
    {
      ...field('applications', 'lines'),
      fields: [field('documentNo', 'text', true), field('amount', 'money'), field('writeOffRemainder', 'boolean'), field('confirmed', 'boolean', true)],
    },
  ],
};

function lineOf(values: Record<string, unknown>): Record<string, unknown> {
  const payload = buildPayload(command, { applications: [{ [ROW_KEY]: 'row-1', documentNo: 'SI-1', amount: '', confirmed: true, ...values }] }, { commandId: 'c-1' });
  return (payload['applications'] as Record<string, unknown>[])[0]!;
}

describe('an optional yes/no on a line', () => {
  it.each([[''], [null], [undefined]])('left empty (%s) is left out, so the default applies', (empty) => {
    const line = lineOf({ writeOffRemainder: empty });
    expect(line).not.toHaveProperty('writeOffRemainder');
    expect(line).toMatchObject({ documentNo: 'SI-1', amount: '' });
  });

  it('a no is sent', () => {
    expect(lineOf({ writeOffRemainder: false })).toHaveProperty('writeOffRemainder', false);
  });

  it('a yes is sent', () => {
    expect(lineOf({ writeOffRemainder: true })).toHaveProperty('writeOffRemainder', true);
  });
});

describe('a required yes/no on a line', () => {
  it('is sent even when empty, so the server names it', () => {
    expect(lineOf({ confirmed: '' })).toHaveProperty('confirmed', '');
  });

  it('is sent with its value', () => {
    expect(lineOf({ confirmed: false })).toHaveProperty('confirmed', false);
  });
});
