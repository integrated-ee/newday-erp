import { screen, within } from '@testing-library/react';
import type { JournalLine, TypedError } from '../contracts/types';
import { invoiceJournal } from '../test/fixtures';
import { renderIn } from '../test/render';
import { ErrorDisplay, FormSection, Grid, JournalLinesTable, RecordHeader, Tag } from './index';
import type { GridColumn } from './types';

const NBSP = ' ';

describe('Grid', () => {
  const columns: GridColumn[] = [
    { key: 'name', label: 'Name', kind: 'text' },
    { key: 'balance', label: 'Amount', kind: 'money', currency: 'EUR', scale: 2 },
    { key: 'days', label: 'Days', kind: 'number' },
    { key: 'since', label: 'Since', kind: 'date' },
  ];
  const rows = [
    { id: 'c-1', name: 'Acme OÜ', balance: '1234.5', days: '14', since: '2026-11-05' },
    { id: 'c-2', name: 'Beta AS', balance: '-0.04', days: '30', since: '2025-01-31' },
  ];
  const rowKey = (row: Record<string, unknown>) => String(row['id']);

  it('has a caption and column headers; the money header carries the currency once', () => {
    // Visual language: "amounts right-aligned with the currency shown once per column".
    renderIn(<Grid caption="Customers" columns={columns} rows={rows} rowKey={rowKey} />);
    const table = screen.getByRole('table', { name: 'Customers' });
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim());
    expect(headers).toEqual(['Name', 'Amount (EUR)', 'Days', 'Since']);
    const cells = within(table).getAllByRole('cell');
    expect(cells.some((c) => c.textContent?.includes('EUR'))).toBe(false);
  });

  it('formats money, numbers and dates for the locale', () => {
    renderIn(<Grid caption="Customers" columns={columns} rows={rows} rowKey={rowKey} />, 'en');
    expect(screen.getByRole('cell', { name: '1,234.50' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '-0.04' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '2026-11-05' })).toBeInTheDocument();
  });

  it('in Estonian money uses a no-break space group and decimal comma, dates dd.mm.yyyy', () => {
    renderIn(<Grid caption="Kliendid" columns={columns} rows={rows} rowKey={rowKey} />, 'et');
    const cells = screen.getAllByRole('cell').map((c) => c.textContent);
    expect(cells).toContain(`1${NBSP}234,50`);
    expect(cells).toContain('05.11.2026');
  });

  it('number and money cells are right-aligned (data-align="right"), text cells are not', () => {
    // Contract assumption: alignment is exposed as data-align on the cell, so it is testable
    // without CSS.
    renderIn(<Grid caption="Customers" columns={columns} rows={rows} rowKey={rowKey} />);
    const firstRow = screen.getAllByRole('row')[1]!;
    const [name, amount, days] = within(firstRow).getAllByRole('cell');
    expect(amount).toHaveAttribute('data-align', 'right');
    expect(days).toHaveAttribute('data-align', 'right');
    expect(name).not.toHaveAttribute('data-align', 'right');
  });

  it('shows emptyText instead of rows when there are none', () => {
    renderIn(<Grid caption="Customers" columns={columns} rows={[]} rowKey={rowKey} emptyText="No customers yet." />);
    expect(screen.getByText('No customers yet.')).toBeInTheDocument();
    expect(screen.queryByRole('cell', { name: /Acme/ })).not.toBeInTheDocument();
  });

  it('activates a row on click and on Enter when focused', async () => {
    const onRowActivate = vi.fn();
    const { user } = renderIn(
      <Grid caption="Customers" columns={columns} rows={rows} rowKey={rowKey} onRowActivate={onRowActivate} />,
    );
    await user.click(screen.getByText('Acme OÜ'));
    expect(onRowActivate).toHaveBeenLastCalledWith(rows[0]);

    const betaRow = screen.getByRole('row', { name: /Beta AS/ });
    betaRow.focus();
    expect(betaRow).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(onRowActivate).toHaveBeenLastCalledWith(rows[1]);
    expect(onRowActivate).toHaveBeenCalledTimes(2);
  });
});

describe('JournalLinesTable', () => {
  const totalRow = () => screen.getByRole('row', { name: /Total/ });

  it('shows each line and exact totals; equal totals show "Balanced"', () => {
    // The double-entry invariant (every journal entry sums to zero) made visible.
    renderIn(<JournalLinesTable caption="Journal lines" lines={invoiceJournal} />, 'en');
    const table = screen.getByRole('table', { name: 'Journal lines' });
    for (const account of ['1200', '3000', '2410']) {
      expect(within(table).getByText(account, { exact: false })).toBeInTheDocument();
    }
    expect(within(table).getByText('VAT 22%')).toBeInTheDocument();
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(
      expect.arrayContaining([expect.stringContaining('Debit'), expect.stringContaining('Credit')]),
    );
    expect(within(totalRow()).getAllByText('434.00')).toHaveLength(2);
    expect(screen.getByText('Balanced')).toBeInTheDocument();
    expect(screen.queryByText('Not balanced')).not.toBeInTheDocument();
  });

  it('unequal totals show "Not balanced"', () => {
    const lines = invoiceJournal.slice(0, 2); // 434.00 debit vs 350.00 credit
    renderIn(<JournalLinesTable caption="Journal lines" lines={lines} />, 'en');
    expect(screen.getByText('Not balanced')).toBeInTheDocument();
    expect(screen.queryByText('Balanced')).not.toBeInTheDocument();
    expect(within(totalRow()).getByText('434.00')).toBeInTheDocument();
    expect(within(totalRow()).getByText('350.00')).toBeInTheDocument();
  });

  it('sums exactly: three 0.10 debits balance one 0.30 credit', () => {
    // In binary floats 0.1 + 0.1 + 0.1 = 0.30000000000000004, which would report "Not balanced".
    const line = (debit: string, credit: string): JournalLine => ({ account: '1000', debit, credit, currency: 'EUR' });
    renderIn(
      <JournalLinesTable caption="Journal lines" lines={[line('0.10', '0.00'), line('0.10', '0.00'), line('0.10', '0.00'), line('0.00', '0.30')]} />,
      'en',
    );
    expect(within(totalRow()).getAllByText('0.30')).toHaveLength(2);
    expect(screen.getByText('Balanced')).toBeInTheDocument();
  });

  it('Estonian labels and number format', () => {
    renderIn(<JournalLinesTable caption="Kanderead" lines={invoiceJournal} />, 'et');
    expect(within(screen.getByRole('row', { name: /Kokku/ })).getAllByText('434,00')).toHaveLength(2);
    expect(screen.getByText('Tasakaalus')).toBeInTheDocument();
  });
});

describe('ErrorDisplay', () => {
  const postingGroupError: TypedError = {
    code: 'customer.posting-group-incomplete',
    message: 'Posting group DOMESTIC has no receivables account.',
    field: null,
    rule: 'posting-group-complete',
    suggestion: { command: 'finance.update-posting-group', reason: 'Add a receivables account to the posting group.' },
  };
  const nameRequired: TypedError = { code: 'customer.name-required', message: 'Name is required.', field: 'name' };
  const commandLabel = (c: string) => (c === 'finance.update-posting-group' ? 'Update posting group' : c);

  it('summary: role alert, heading, message and code', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[nameRequired]} />);
    const alert = screen.getByRole('alert');
    expect(within(alert).getByRole('heading', { name: 'Please fix the following' })).toBeInTheDocument();
    expect(within(alert).getByText('Name is required.')).toBeInTheDocument();
    expect(within(alert).getByText(/customer\.name-required/)).toBeInTheDocument();
  });

  it('shows every error, not just the first', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[nameRequired, postingGroupError]} />);
    const alert = screen.getByRole('alert');
    expect(within(alert).getByText('Name is required.')).toBeInTheDocument();
    expect(within(alert).getByText('Posting group DOMESTIC has no receivables account.')).toBeInTheDocument();
  });

  it('a suggestion shows "Next step", its reason and a button that runs onSuggestion (U7)', async () => {
    // U7: a refusal must tell the person what to do next, and let them do it in one click.
    const onSuggestion = vi.fn();
    const { user } = renderIn(
      <ErrorDisplay variant="summary" errors={[postingGroupError]} onSuggestion={onSuggestion} commandLabel={commandLabel} />,
    );
    expect(screen.getByText(/Next step/)).toBeInTheDocument();
    expect(screen.getByText('Add a receivables account to the posting group.', { exact: false })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Update posting group' }));
    expect(onSuggestion).toHaveBeenCalledTimes(1);
    expect(onSuggestion).toHaveBeenCalledWith(postingGroupError.suggestion);
  });

  it('without commandLabel the button shows the contract name', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[postingGroupError]} onSuggestion={vi.fn()} />);
    expect(screen.getByRole('button', { name: 'finance.update-posting-group' })).toBeInTheDocument();
  });

  it('no suggestion, no button', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[nameRequired]} onSuggestion={vi.fn()} commandLabel={commandLabel} />);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByText(/Next step/)).not.toBeInTheDocument();
  });

  it('inline variant renders the message inside the element with the given id', () => {
    renderIn(<ErrorDisplay variant="inline" id="name-error" errors={[nameRequired]} />);
    expect(document.getElementById('name-error')).toHaveTextContent('Name is required.');
  });

  it('Estonian heading and next-step label', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[postingGroupError]} onSuggestion={vi.fn()} />, 'et');
    expect(screen.getByRole('heading', { name: 'Palun paranda järgmine' })).toBeInTheDocument();
    expect(screen.getByText(/Järgmine samm/)).toBeInTheDocument();
  });
});

describe('Tag, RecordHeader, FormSection', () => {
  it('Tag shows its text', () => {
    renderIn(<Tag tone="danger">Refused</Tag>);
    expect(screen.getByText('Refused')).toBeInTheDocument();
  });

  it('RecordHeader: title as h1, number, status, facts and actions', () => {
    renderIn(
      <RecordHeader
        title="Acme OÜ"
        number="C-0001"
        status={{ label: 'Active', tone: 'success' }}
        facts={[
          { label: 'Registration number', value: '12345678' },
          { label: 'Balance', value: '1,234.50' },
        ]}
        actions={<button type="button">Edit</button>}
      />,
    );
    expect(screen.getByRole('heading', { level: 1, name: /Acme OÜ/ })).toBeInTheDocument();
    expect(screen.getByText('C-0001')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
    expect(screen.getByText('Registration number')).toBeInTheDocument();
    expect(screen.getByText('12345678')).toBeInTheDocument();
    expect(screen.getByText('1,234.50')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit' })).toBeInTheDocument();
  });

  it('FormSection with a title is a named group containing its children', () => {
    renderIn(
      <FormSection title="Tax" columns={2}>
        <label>
          VAT number
          <input />
        </label>
      </FormSection>,
    );
    const group = screen.getByRole('group', { name: 'Tax' });
    expect(within(group).getByRole('textbox', { name: 'VAT number' })).toBeInTheDocument();
  });
});
