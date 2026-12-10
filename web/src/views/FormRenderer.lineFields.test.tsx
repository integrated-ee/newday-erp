import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { fakeClient, refused, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import { lineColumns } from './lineColumns';
import type { ViewDefinition } from './viewDefinition';

// #478: a sales line's shipment no., shipment line no. and supply date are tertiary in the contract
// ([Importance(FieldImportance.Tertiary)] on SalesLine). The lines grid keeps them out of the table by default, so a line
// typed by hand stays narrow beside the Simulation panel; "More line fields" shows them, and a line with a value or an
// error in one of them shows that column without being asked. The invoice, the credit memo and the quote share the line.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const commandOf = (name: string): CommandMeta => {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
};

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 2, fields: [{ field: 'customerId' }, { field: 'postingDate' }, { field: 'currency' }] },
    { id: 'lines', columns: 1, fields: [{ field: 'lines' }] },
  ],
};

const typedLine = { description: 'Consulting', quantity: '3', unitPrice: '100.00', productGroup: 'SERVICES' };
const header = { customerId: { id: 'cust-n', label: 'Nordic Design AB' }, postingDate: '2026-11-05', currency: 'EUR' };

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

function render(client: ReturnType<typeof fakeClient>, lines: Record<string, unknown>[], command = commandOf('sales.post-invoice'), view: ViewDefinition | undefined = invoiceView) {
  return renderIn(
    <FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={command} view={view} initialValues={{ ...header, lines }} client={client} simulateOnOpen />,
    'en',
  );
}

const headers = () => within(document.querySelector('.lines-grid')!).getAllByRole('columnheader').map((h) => h.textContent ?? '');
const toggle = (name: RegExp) => screen.getByRole('button', { name });

describe('the contract marks the matching cells of a sales line tertiary (#478)', () => {
  it.each(['sales.post-invoice', 'sales.post-standalone-credit-memo', 'sales.create-quote'])('%s', (name) => {
    const lines = commandOf(name).fields.find((f) => f.name === 'lines')!;
    const tertiary = (lines.fields ?? []).filter((f) => f.hints?.importance === 'tertiary').map((f) => f.name);
    expect(tertiary).toEqual(['shipmentNo', 'shipmentLineNo', 'supplyDate']);
  });
});

describe('the lines grid keeps tertiary cells behind "More line fields" (#478)', () => {
  it('a line typed by hand has no shipment or supply date column; the toggle shows them and hides them again', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    const { user } = render(client, [typedLine]);
    await settle();

    expect(headers().join('|')).not.toMatch(/Shipment no\.|Shipment line no\.|Supply date/);
    expect(screen.queryByLabelText('Shipment no., Line 1')).toBeNull();
    const more = toggle(/More line fields/);
    expect(more).toHaveAttribute('aria-expanded', 'false');
    expect(more).toHaveAttribute('aria-controls', document.querySelector('.lines-grid')!.id);

    await user.click(more);
    expect(headers().join('|')).toMatch(/Shipment no\..*Shipment line no\..*Supply date/);
    expect(screen.getByLabelText('Supply date, Line 1')).toBeInTheDocument();
    const fewer = toggle(/Fewer line fields/);
    expect(fewer).toHaveAttribute('aria-expanded', 'true');

    await user.click(fewer);
    expect(screen.queryByLabelText('Supply date, Line 1')).toBeNull();
  });

  it('a line with a supply date shows that column, and it stays when the value is cleared', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    const { user } = render(client, [typedLine, { ...typedLine, supplyDate: '2026-11-03' }]);
    await settle();

    expect(headers().join('|')).toMatch(/Supply date/);
    expect(headers().join('|')).not.toMatch(/Shipment no\./);
    const date = screen.getByLabelText('Supply date, Line 2');
    expect(date).toHaveValue('2026-11-03');
    await user.clear(date);
    await user.tab();
    expect(screen.getByLabelText('Supply date, Line 2')).toBeInTheDocument();
    // The other tertiary cells are still offered.
    expect(toggle(/More line fields/)).toBeInTheDocument();
  });

  it('an error on a hidden cell shows its column and the error on the cell', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    client.execute.mockResolvedValue(
      refused({ code: 'sales.shipment-not-found', message: 'Shipment SH-9 does not exist.', field: 'lines[0].shipmentNo', rule: 'shipment' }),
    );
    const { user } = render(client, [typedLine]);
    await settle();
    expect(screen.queryByRole('combobox', { name: 'Shipment no., Line 1' })).toBeNull();

    await user.click(screen.getByRole('button', { name: 'Post sales invoice' }));

    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Shipment no., Line 1' })).toHaveAttribute('aria-invalid', 'true'));
    expect(headers().join('|')).not.toMatch(/Supply date/);
  });

  it('text that does not parse in a tertiary cell keeps the cell shown when the toggle is closed (#479 review)', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    const { user } = render(client, [typedLine]);
    await settle();

    await user.click(toggle(/More line fields/));
    await user.type(screen.getByLabelText('Supply date, Line 1'), 'not a date');
    await user.tab();
    await waitFor(() => expect(screen.getByLabelText('Supply date, Line 1')).toHaveAttribute('aria-invalid', 'true'));

    await user.click(toggle(/Fewer line fields/));
    const date = screen.getByLabelText('Supply date, Line 1');
    expect(date).toHaveValue('not a date');
    expect(date).toHaveAttribute('aria-invalid', 'true');
    expect(date.getAttribute('aria-describedby')).toBeTruthy();
    // The cells without a problem are hidden again.
    expect(screen.queryByRole('combobox', { name: 'Shipment no., Line 1' })).toBeNull();
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('"Fewer line fields" that removes its own button moves focus to Add line', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    const matched = { ...typedLine, shipmentNo: { id: 'SH-1', label: 'SH-1' }, shipmentLineNo: { id: '1', label: '1' } };
    const { user } = render(client, [matched]);
    await settle();

    await user.click(toggle(/More line fields/));
    await user.type(screen.getByLabelText('Supply date, Line 1'), '2026-11-03');
    await user.tab();
    await user.click(toggle(/Fewer line fields/));

    // Every tertiary cell now has a value, so there is nothing left to toggle.
    expect(screen.queryByRole('button', { name: /line fields/ })).toBeNull();
    expect(screen.getByLabelText('Supply date, Line 1')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add line' })).toHaveFocus();
  });

  it('the credit memo form with lines uses the same toggle', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [], journalLines: [] }));
    render(client, [typedLine], commandOf('sales.post-standalone-credit-memo'), undefined);
    await settle();

    expect(screen.queryByLabelText('Shipment no., Line 1')).toBeNull();
    expect(toggle(/More line fields/)).toBeInTheDocument();
  });
});

describe('lineColumns', () => {
  const field = (name: string, extra: object = {}) => ({ name, type: 'text' as const, required: false, nullable: true, label: { en: name, et: name }, ...extra });
  const children = [field('description', { required: true, nullable: false }), field('note', { hints: { importance: 'tertiary' } }), field('code', { required: true, nullable: false, hints: { importance: 'tertiary' } })];

  it('hides an optional tertiary cell, never a required one', () => {
    const columns = lineColumns('lines', children, [{}], [], false, new Set());
    expect(columns.shown.map((c) => c.name)).toEqual(['description', 'code']);
    expect(columns.hidden.map((c) => c.name)).toEqual(['note']);
    expect(columns.hasTertiary).toBe(true);
  });

  it('shows a tertiary cell with an error on any line of its own grid only', () => {
    expect(lineColumns('lines', children, [{}, {}], ['lines[1].note'], false, new Set()).hidden).toEqual([]);
    expect(lineColumns('lines', children, [{}], ['otherLines[0].note', 'lines'], false, new Set()).hidden.map((c) => c.name)).toEqual(['note']);
  });

  it('a revealed cell stays shown', () => {
    const revealed = new Set<string>();
    lineColumns('lines', children, [{ note: 'x' }], [], false, revealed);
    expect(lineColumns('lines', children, [{ note: '' }], [], false, revealed).hidden).toEqual([]);
  });

  it('a grid without tertiary cells offers no toggle', () => {
    expect(lineColumns('lines', [children[0]!], [{}], [], false, new Set()).hasTertiary).toBe(false);
  });
});
