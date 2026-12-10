import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta, Locale } from '../contracts/types';
import { describedByText, fakeClient, refused, result } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/provenance-and-activity-log.md PV51-PV54 (#368) on the REAL generated metadata: a command marked
// [RequiresReason] (requiresReason: true in GET /contracts) gets a required multi-line Reason / Põhjus field, placed
// last; its text travels as provenance.reason; the live preview still simulates while the reason is empty. A command
// whose own member is the reason (reasonField) asks once, in that member. Unmarked commands ask nothing. These tests
// fail until the contracts are regenerated with requiresReason and the form renders the field.

type Client = ReturnType<typeof fakeClient>;

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));
function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const reverseView: ViewDefinition = {
  id: 'journal.reverse.test',
  version: 1,
  kind: 'form',
  title: { en: 'Reverse general journal', et: 'Storneeri pearaamatu kanne' },
  command: 'journal.reverse',
  preview: 'journal-lines',
};

const reverseValues = { journalNo: 'GJ-1', postingDate: '2026-11-30' };

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { command: CommandMeta; client?: Client }, locale: Locale = 'en') {
  const client = props.client ?? fakeClient();
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  const utils = renderIn(<FormRenderer companyId="co-1" width={1280} currency="EUR" simulateDelay={0} {...props} client={client} />, locale);
  return { client, ...utils };
}

const reasonBox = (name: RegExp = /^Reason/) => screen.getByRole('textbox', { name });

describe('the generated metadata marks the commands that need a reason (PV41)', () => {
  it('journal.reverse and period.reopen require a reason; sales.post-credit-memo names its own member; sales.post-invoice neither', () => {
    expect(command('journal.reverse').requiresReason).toBe(true);
    expect(command('period.reopen').requiresReason).toBe(true);
    expect(command('sales.post-credit-memo').requiresReason).toBe(true);
    expect(command('sales.post-credit-memo').reasonField).toBe('reason');
    expect(command('journal.reverse').reasonField).toBeUndefined();
    expect(command('sales.post-invoice').requiresReason ?? false).toBe(false);
  });
});

describe('FormRenderer: a required Reason on a marked command (PV51)', () => {
  it('shows a required multi-line Reason after the command fields', () => {
    renderForm({ command: command('journal.reverse'), view: reverseView, initialValues: reverseValues });

    const reason = reasonBox();
    expect(reason.tagName).toBe('TEXTAREA');
    expect(reason).toHaveAttribute('aria-required', 'true');
    expect(reason).toHaveAttribute('maxlength', '1000');
    const boxes = screen.getAllByRole('textbox');
    expect(boxes[boxes.length - 1], 'the Reason is the last field of the form').toBe(reason);
  });

  it('posting with an empty Reason shows Required. at the field and sends nothing', async () => {
    const { user, client } = renderForm({ command: command('journal.reverse'), view: reverseView, initialValues: reverseValues });

    await user.click(screen.getByRole('button', { name: 'Reverse general journal' }));

    await waitFor(() => expect(describedByText(reasonBox())).toContain('Required.'));
    expect(reasonBox()).toHaveAttribute('aria-invalid', 'true');
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('the live preview simulates while the Reason is still empty, without a reason', async () => {
    // Decision 1 and open question 8: a simulation without a reason only warns, so the preview never waits for it.
    const { user, client } = renderForm({ command: command('journal.reverse'), view: reverseView, initialValues: reverseValues, simulateOnOpen: true });
    await user.click(screen.getByRole('textbox', { name: /^Journal no\./ }));
    await user.tab();

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    for (const [name, payload] of client.simulate.mock.calls) {
      expect(name).toBe('journal.reverse');
      expect((payload['provenance'] as { reason?: string } | undefined)?.reason ?? '').toBe('');
    }
  });

  it('the posted payload carries the trimmed reason as provenance.reason and no reason member', async () => {
    const { user, client } = renderForm({ command: command('journal.reverse'), view: reverseView, initialValues: reverseValues });

    await user.type(reasonBox(), '  Posted twice  ');
    await user.click(screen.getByRole('button', { name: 'Reverse general journal' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload] = client.execute.mock.calls[0]!;
    expect(name).toBe('journal.reverse');
    expect(payload['provenance']).toEqual({ reason: 'Posted twice' });
    expect(payload).not.toHaveProperty('reason');
    expect(payload['journalNo']).toBe('GJ-1');
  });

  it('in Estonian the field is Põhjus and the empty-field message Kohustuslik väli.', async () => {
    const { user, client } = renderForm({ command: command('period.reopen'), initialValues: { start: '2026-10-01' } }, 'et');

    const reason = reasonBox(/^Põhjus/);
    expect(reason).toHaveAttribute('aria-required', 'true');
    await user.click(screen.getByRole('button', { name: 'Ava periood uuesti' }));

    await waitFor(() => expect(describedByText(reason)).toContain('Kohustuslik väli.'));
    expect(client.execute).not.toHaveBeenCalled();
  });
});

describe('FormRenderer: a command whose own member is the reason asks once (PV52)', () => {
  const creditMemoValues = { invoiceNo: { id: 'SI-1', label: 'SI-1' }, postingDate: '2026-11-30' };

  it('shows one required Reason field, the command own one, and posts it as the member without provenance', async () => {
    const { user, client } = renderForm({ command: command('sales.post-credit-memo'), initialValues: creditMemoValues });

    expect(screen.getAllByRole('textbox', { name: /^Reason/ })).toHaveLength(1);
    expect(reasonBox()).toHaveAttribute('aria-required', 'true');
    await user.click(screen.getByRole('button', { name: 'Post credit memo' }));
    await waitFor(() => expect(describedByText(reasonBox())).toContain('Required.'));
    expect(client.execute).not.toHaveBeenCalled();

    await user.type(reasonBox(), 'Damaged goods');
    await user.click(screen.getByRole('button', { name: 'Post credit memo' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [, payload] = client.execute.mock.calls[0]!;
    expect(payload['reason']).toBe('Damaged goods');
    expect(payload).not.toHaveProperty('provenance');
  });
});

describe('FormRenderer: unmarked commands ask for no reason (PV53)', () => {
  it('Post sales invoice has no Reason field', () => {
    renderForm({ command: command('sales.post-invoice') });

    expect(screen.queryByRole('textbox', { name: /^Reason/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: /^Põhjus/ })).toBeNull();
  });
});

describe('FormRenderer: the server refusal kernel.reason-required shows at the Reason field (PV54)', () => {
  it('maps field provenance.reason to the Reason box', async () => {
    const client = fakeClient();
    const { user } = renderForm({ command: command('journal.reverse'), view: reverseView, initialValues: reverseValues, client });
    client.execute.mockResolvedValue(
      refused({
        code: 'kernel.reason-required',
        message: 'A reason is required: say why this is done.',
        field: 'provenance.reason',
        rule: 'requires-reason',
        suggestion: { command: 'journal.reverse', reason: 'Run it again with a reason (provenance.reason).' },
      }),
    );

    await user.type(reasonBox(), 'x');
    await user.click(screen.getByRole('button', { name: 'Reverse general journal' }));

    await waitFor(() => expect(describedByText(reasonBox())).toContain('A reason is required'));
  });
});
