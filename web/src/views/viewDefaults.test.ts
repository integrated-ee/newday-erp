import { contractCatalog } from '../test/fixtures';
import { validateView, type ViewDefinition } from './viewDefinition';

// Spec form-usability F23 (#238): a form view may declare `defaults` ("$today" or a literal). Views can be
// drafted by agents, so a default for a field the command does not have is reported, not silently ignored.

const invoiceForm: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  defaults: { postingDate: '$today' },
};

describe('validateView: form defaults (F23)', () => {
  it('a default for a field of the command is valid', () => {
    expect(validateView(invoiceForm, contractCatalog)).toEqual([]);
  });

  it('a default for a field the command lacks is view.unknown-field at defaults.<name>', () => {
    const issues = validateView({ ...invoiceForm, defaults: { postingDate: '$today', noSuchField: '$today' } }, contractCatalog);
    expect(issues.map((i) => [i.code, i.path])).toEqual([['view.unknown-field', 'defaults.noSuchField']]);
  });

  it('defaults that are not an object of strings are view.invalid-shape', () => {
    const issues = validateView({ ...invoiceForm, defaults: { postingDate: 5 } }, contractCatalog);
    expect(issues.some((i) => i.code === 'view.invalid-shape' && i.path.startsWith('defaults'))).toBe(true);
  });
});
