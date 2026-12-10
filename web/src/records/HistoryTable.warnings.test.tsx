import { screen, within } from '@testing-library/react';
import type { Locale, RecordHistory } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { commandLabel, customerHistory, customerMeta } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { flat, realMessages, vatDuplicate, vatDuplicateText } from '../test/warningFixtures';
import { HistoryTable } from './HistoryTable';

// docs/specs/command-warnings.md CW93, CW94 (#324): a record's history shows each change's stored warnings in a
// Warnings column (the text alone, decision 14); a history without any has no such column.

const warned: RecordHistory = {
  ...customerHistory,
  changes: [{ ...customerHistory.changes[0]!, warnings: [vatDuplicate('cust-1')] }, { ...customerHistory.changes[1]!, warnings: [] }],
};

const dataRows = () => screen.getAllByRole('row').filter((row) => within(row).queryAllByRole('cell').length > 0);

function render(history: RecordHistory, locale: Locale) {
  return renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <HistoryTable history={history} meta={customerMeta} commandLabel={commandLabel} />
    </ServerTextContext.Provider>,
    locale,
  );
}

describe('CW93 the history shows the warnings of each change', () => {
  it.each([
    ['en', 'Warnings', vatDuplicateText.en('cust-1')],
    ['et', 'Hoiatused', vatDuplicateText.et('cust-1')],
  ] as const)('%s: a Warnings column; the create’s cell has the text, the update’s is empty', (locale, header, text) => {
    // [SCENARIO] CW93
    render(warned, locale);

    const headers = within(screen.getByRole('table')).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toContain(header);
    const column = headers.indexOf(header);
    const [create, update] = dataRows();
    const createCell = within(create!).getAllByRole('cell')[column]!;
    const updateCell = within(update!).getAllByRole('cell')[column]!;
    expect(flat(createCell)).toContain(text);
    expect(flat(createCell), 'history shows the text alone, no field label').not.toMatch(/^(VAT number|KMKR number):/);
    expect(flat(updateCell)).toBe('');
  });
});

describe('CW94 a history without warnings has no Warnings column', () => {
  it('the headers are as before', () => {
    // [SCENARIO] CW94
    render(customerHistory, 'en');

    const headers = within(screen.getByRole('table')).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toEqual(['Version', 'When', 'Who', 'Command', 'Changes', 'Reason']);
  });
});
