import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { DocumentsClient, UploadedContent } from '../api/documents';
import type { CommandMeta, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { allRecords, commandLabel, invoiceMeta, invoiceRecord, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Review of #371 (spec file-upload decision 12, FU20): the Attachments tab offers upload only when the person may use
// the route operation attachment.upload as well as attachment.add; a drop then does nothing either.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const command = (name: string): CommandMeta => catalog.commands.find((c) => c.name === name)!;
const meta: RecordMeta = { ...invoiceMeta, attachments: true };

function documents(): DocumentsClient {
  return {
    getDocumentStatus: vi.fn(async () => null),
    downloadAttachment: vi.fn(async () => new Blob([])),
    uploadAttachmentContent: vi.fn(async (file: File) => ({
      ok: true as const,
      content: { sha256: 'a'.repeat(64), length: file.size, mediaType: 'application/pdf', fileName: file.name, duplicate: false } satisfies UploadedContent,
    })),
  };
}

function renderTab(uploadPermitted: boolean | undefined) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(invoiceRecord);
  client.query.mockResolvedValue([]);
  const docs = documents();
  const utils = renderIn(
    <RecordView
      meta={meta}
      id={invoiceRecord.id}
      client={client}
      documents={docs}
      {...(uploadPermitted === undefined ? {} : { uploadPermitted })}
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={[...recordCommands, command('attachment.add'), command('attachment.remove')]}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-12-02"
    />,
    'en',
  );
  return { docs, ...utils };
}

describe('decision 12: upload needs attachment.upload too', () => {
  it('without attachment.upload permitted the tab only lists, and offers no file input', async () => {
    const { user } = renderTab(false);
    await user.click(await screen.findByRole('tab', { name: 'Attachments' }));
    const panel = await screen.findByRole('tabpanel', { name: 'Attachments' });

    expect(await within(panel).findByRole('table', { name: 'Attachments' })).toBeInTheDocument();
    expect(within(panel).queryByRole('button', { name: 'Add files' })).not.toBeInTheDocument();
    expect(panel.querySelector('input[type="file"]')).toBeNull();
    // Removing needs only attachment.remove: the list keeps its Remove buttons where they apply.
  });

  it('with it permitted (or not said) the tab uploads', async () => {
    for (const permitted of [true, undefined]) {
      const { user, unmount } = renderTab(permitted);
      await user.click(await screen.findByRole('tab', { name: 'Attachments' }));
      const panel = await screen.findByRole('tabpanel', { name: 'Attachments' });
      expect(within(panel).getByRole('button', { name: 'Add files' })).toBeInTheDocument();
      unmount();
    }
  });
});
