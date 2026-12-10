import { APP_NAME, documentTitle } from './documentTitle';

// Spec ui-polish U53 (#250 item 2): every tab was titled "New Day", so an invoice, a customer and a list open in three
// tabs could not be told apart.

describe('documentTitle (U53)', () => {
  it('a record: number, record type, product', () => {
    expect(documentTitle('SI-2', 'Sales invoice')).toBe('SI-2 · Sales invoice · New Day');
  });

  it('a list or a form: its title, product', () => {
    expect(documentTitle('Sales invoices')).toBe('Sales invoices · New Day');
    expect(documentTitle('Müügiarved')).toBe('Müügiarved · New Day');
  });

  it('empty, blank and missing parts are left out; parts are trimmed', () => {
    expect(documentTitle(null, '  Customer ', undefined, '')).toBe('Customer · New Day');
    expect(documentTitle('   ')).toBe('New Day');
  });

  it('no parts: the product name alone', () => {
    expect(documentTitle()).toBe(APP_NAME);
    expect(APP_NAME).toBe('New Day');
  });
});
