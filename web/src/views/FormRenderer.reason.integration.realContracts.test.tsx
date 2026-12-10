import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { describedByText, fakeClient, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';

// Integration of #368 with #370 and #372 (spec provenance-and-activity-log section 3, PV51/PV52, on the REAL generated
// metadata): the bank posting reversal and the write-off are corrections, so they need a reason. The reversal asks for a
// Reason that travels as provenance.reason; the write-off asks once, in its own reason member.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

function renderForm(meta: CommandMeta, initialValues: Record<string, unknown>) {
  const client = fakeClient();
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  const utils = renderIn(<FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} command={meta} initialValues={initialValues} client={client} />, 'en');
  return { client, ...utils };
}

const reasonBox = () => screen.getByRole('textbox', { name: /^Reason/ });

describe('the generated metadata marks the bank posting reversal and the write-off', () => {
  it('bank-entry.reverse-posting needs a provenance reason; settlement.write-off names its own member', () => {
    expect(command('bank-entry.reverse-posting').requiresReason).toBe(true);
    expect(command('bank-entry.reverse-posting').reasonField).toBeUndefined();
    expect(command('settlement.write-off').requiresReason).toBe(true);
    expect(command('settlement.write-off').reasonField).toBe('reason');
    expect(command('bank-entry.post-to-account').requiresReason ?? false).toBe(false);
  });
});

describe('FormRenderer: Reverse bank entry posting asks for a Reason (PV51)', () => {
  const values = { entryId: '6f1c1d3e-2a4b-4c5d-8e9f-0a1b2c3d4e5f', postingDate: '2026-11-30' };

  it('shows a required Reason last, refuses to post without it, and posts it as provenance.reason', async () => {
    const { user, client } = renderForm(command('bank-entry.reverse-posting'), values);

    const reason = reasonBox();
    expect(reason).toHaveAttribute('aria-required', 'true');
    const boxes = screen.getAllByRole('textbox');
    expect(boxes[boxes.length - 1], 'the Reason is the last field of the form').toBe(reason);

    await user.click(screen.getByRole('button', { name: 'Reverse bank entry posting' }));
    await waitFor(() => expect(describedByText(reasonBox())).toContain('Required.'));
    expect(client.execute).not.toHaveBeenCalled();

    await user.type(reasonBox(), 'Posted to the wrong account');
    await user.click(screen.getByRole('button', { name: 'Reverse bank entry posting' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('bank-entry.reverse-posting');
    expect(payload['provenance']).toEqual({ reason: 'Posted to the wrong account' });
  });
});

describe('FormRenderer: Write off remainder asks once, in its own reason (PV52)', () => {
  const values = { documentNo: { id: 'SI-1', label: 'SI-1' }, postingDate: '2026-11-30' };

  it('shows one required Reason field and posts it as the member without provenance', async () => {
    const { user, client } = renderForm(command('settlement.write-off'), values);

    expect(screen.getAllByRole('textbox', { name: /^Reason/ })).toHaveLength(1);
    expect(reasonBox()).toHaveAttribute('aria-required', 'true');

    await user.type(reasonBox(), 'Bank charges deducted by the payer');
    await user.click(screen.getByRole('button', { name: 'Write off remainder' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('settlement.write-off');
    expect(payload['reason']).toBe('Bank charges deducted by the payer');
    expect(payload).not.toHaveProperty('provenance');
  });
});
