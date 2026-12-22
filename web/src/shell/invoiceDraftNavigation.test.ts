import { DEV_USERS } from '../auth/devUsers';
import { actionsFor, prefillFor } from '../records/recordModel';
import { result } from '../test/fixtures';
import { DISCARD, DRAFT_ID, draftCatalog, draftInvoiceView, draftListView, draftRecordData, ENTITY, POST, SAVE } from '../test/invoiceDraftFixtures';
import { landingAfterCommit } from './landing';
import { paletteEntries } from './paletteItems';
import { searchPalette } from './paletteSearch';

// docs/specs/sales-invoice-drafts.md (#350): DR84, what a commit lands on (DR70, DR75), the record's custom values as a
// source for prefilling (Contracts, DR81) and its actions.

const catalog = draftCatalog();
const meta = catalog.records!.find((r) => r.entity === ENTITY)!;
const post = catalog.commands.find((c) => c.name === POST)!;

describe('DR84: the palette', () => {
  const entries = (scopes: readonly string[]) => paletteEntries({ views: [draftInvoiceView, draftListView], commands: catalog.commands, userScopes: scopes, developer: false });
  const accountant = DEV_USERS.find((u) => u.email === 'accountant@dev')!.scopes;

  it('"draft" finds the list and Save invoice draft', () => {
    const found = searchPalette(entries(accountant), 'draft', 'en').map((e) => e.id);
    expect(found).toContain('view:sales.invoice-draft-list');
    expect(found).toContain(SAVE);
  });

  it('a person without sales.post is not offered the command', () => {
    expect(searchPalette(entries([]), 'draft', 'en').map((e) => e.id)).not.toContain(SAVE);
  });
});

describe('landing', () => {
  it('DR70: a saved draft lands on its record with Saved', () => {
    const landing = landingAfterCommit(
      result({ status: 'committed', events: [{ type: 'sales.invoice-draft-saved', stream: `sales.invoice-draft/0d000000-0000-4000-8000-0000000000c1:${DRAFT_ID}`, data: {} }] }),
      catalog.records!,
    );
    expect(landing).toMatchObject({ entity: ENTITY, id: DRAFT_ID, path: `/records/${ENTITY}/${DRAFT_ID}`, notice: { en: 'Saved', et: 'Salvestatud' } });
  });

  it('DR75: a posted draft lands on the invoice, not on the draft', () => {
    const commit = result({
      status: 'committed',
      events: [
        { type: 'sales.invoice-posted', stream: 'sales.invoice/SI-1', data: { no: 'SI-1' } },
        { type: 'sales.invoice-draft-posted', stream: `sales.invoice-draft/${DRAFT_ID}`, data: { invoiceNo: 'SI-1' } },
      ],
      numbers: [{ series: 'SI', number: 'SI-1', preview: false }],
      journalLines: [{ account: '1200', accountName: 'Receivables', description: 'SI-1', debit: '434.00', credit: '0.00', currency: 'EUR' }],
    });
    expect(landingAfterCommit(commit, catalog.records!)?.path).toBe('/records/sales-invoice/SI-1');
  });
});

describe('the draft record', () => {
  it('the metadata\'s custom field has type custom and stays hidden', () => {
    const custom = meta.fields.find((f) => f.name === 'custom')!;
    expect(custom).toMatchObject({ type: 'custom', hints: { hidden: true } });
    expect(custom.fields).toBeUndefined();
  });

  it('an open draft offers both actions, a closed one none', () => {
    expect(actionsFor(meta, draftRecordData()).map((a) => a.command)).toEqual([POST, DISCARD]);
    for (const status of ['posted', 'discarded']) expect(actionsFor(meta, draftRecordData({ status })), status).toEqual([]);
  });

  it('DR81: opening it prefills the custom values, the id and the version, and both ids are hidden', () => {
    const command = draftCatalog({ custom: true }).commands.find((c) => c.name === POST)!;
    const record = draftRecordData({ custom: { region: 'north' } }, 5);
    const prefill = prefillFor(meta.actions![0]!, command, meta, record, '2026-12-22');
    expect(prefill).toMatchObject({ draftVersion: 5, customerId: { id: 'cust-1' }, custom: { region: 'north' } });
    expect(JSON.stringify(prefill['draftId'])).toContain(DRAFT_ID);
    expect(prefill['postingDate'] ?? null, 'an empty date is left to the form\'s default').toBeNull();
    const ids = post.fields.filter((f) => f.name === 'draftId' || f.name === 'draftVersion');
    expect(ids).toHaveLength(2);
    expect(ids.every((f) => f.hints?.hidden)).toBe(true);
  });
});
