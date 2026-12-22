import { screen, waitFor, within } from '@testing-library/react';
import type { DocumentsClient, UploadedContent } from '../api/documents';
import type { AttachmentRow, DocumentStatus } from '../contracts/types';
import { approvalServer } from '../test/approvalServer';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { AttachmentsPanel, DocumentPdfSection } from './DocumentSections';

// #812, review of #871 (minor 2, minor 3, minor 4): the document sections' commands held for approval. "Render again"
// held: the section says it waits and links to the queue (it said nothing), and pressed again it sends the same command
// id. A file whose attachment.add is held: the Attachments tab says it is not attached yet and where the approval waits
// (it showed it as a refusal). A removal held, removed again: the same command id. The server is a stand-in with the
// kernel's answers (test/approvalServer.ts).

const STREAM = 'sales.invoice/SI-1';

const failed: DocumentStatus = {
  status: 'failed',
  error: { code: 'template.limit-exceeded', field: 'body', rule: null, message: 'The template ran too long.' },
};

const uploaded: AttachmentRow = {
  id: 'att-2',
  record: STREAM,
  fileName: 'contract.pdf',
  mediaType: 'application/pdf',
  length: 800,
  sha256: 'd'.repeat(64),
  source: 'upload',
  addedBy: 'villem',
  addedAt: '2026-11-06T09:15:00Z',
};

function stored(file: File): UploadedContent {
  return { sha256: 'e'.repeat(64), length: file.size, mediaType: 'application/pdf', fileName: file.name, duplicate: false };
}

function documentsClient(status: DocumentStatus | null = null) {
  return {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => status),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob(['%PDF-1.7'], { type: 'application/pdf' })),
    uploadAttachmentContent: vi.fn<NonNullable<DocumentsClient['uploadAttachmentContent']>>(async (file) => ({ ok: true, content: stored(file) })),
  };
}

function given() {
  const client = fakeClient();
  client.query.mockImplementation(async (name) => (name === 'attachment.list' ? ([uploaded] as unknown as Record<string, unknown>[]) : []));
  const server = approvalServer(client);
  return { client, server };
}

const WAITING = /Waiting for approval/;

describe('#812 Render again held for approval', () => {
  it('says it waits and links to the queue; pressed again, the same command id and the same approval', async () => {
    const { client, server } = given();
    const { user } = renderIn(
      <DocumentPdfSection documentType="sales-invoice" documentNo="SI-1" documents={documentsClient(failed)} client={client} companyId="co-1" onAction={vi.fn()} />,
    );
    const again = await screen.findByRole('button', { name: 'Render again' });

    await user.click(again);
    const notice = (await screen.findByText(WAITING)).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-1');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');

    await waitFor(() => expect(screen.getByRole('button', { name: 'Render again' })).toBeEnabled());
    await user.click(screen.getByRole('button', { name: 'Render again' }));
    await waitFor(() => expect(server.executedIds()).toHaveLength(2));
    const [a, b] = server.executedIds();
    expect(b).toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1']);
  });
});

describe('#812 the Attachments tab with a command held for approval', () => {
  it('a file whose link is held: not attached yet, where it waits, and no refusal', async () => {
    const { client } = given();
    const { user } = renderIn(<AttachmentsPanel stream={STREAM} client={client} documents={documentsClient()} companyId="co-1" canAdd canRemove />);
    const input = (await screen.findByRole('table', { name: 'Attachments' })).ownerDocument.querySelector<HTMLInputElement>('input[type="file"]')!;

    await user.upload(input, [new File([new Uint8Array(64)], 'a.pdf', { type: 'application/pdf' })]);

    const notice = (await screen.findByText(/a\.pdf is not attached yet: attaching it waits for approval\./)).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-1');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');
    expect(screen.queryByRole('alert'), 'a held link is not a refusal').not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('in Estonian', async () => {
    const { client } = given();
    const { user } = renderIn(<AttachmentsPanel stream={STREAM} client={client} documents={documentsClient()} companyId="co-1" canAdd />, 'et');
    const input = (await screen.findByRole('table')).ownerDocument.querySelector<HTMLInputElement>('input[type="file"]')!;

    await user.upload(input, [new File([new Uint8Array(64)], 'a.pdf', { type: 'application/pdf' })]);

    expect(await screen.findByText(/Faili a\.pdf pole veel lisatud: lisamine ootab kinnitamist\./)).toBeInTheDocument();
  });

  it('a removal held, removed again with the same reason: the same command id; with another reason: a new one', async () => {
    const { client, server } = given();
    const { user } = renderIn(<AttachmentsPanel stream={STREAM} client={client} documents={documentsClient()} companyId="co-1" canRemove />);
    await screen.findByRole('table', { name: 'Attachments' });

    for (const [n, reason] of [[1, 'wrong file'], [2, 'wrong file'], [3, 'a duplicate']] as const) {
      await user.click(screen.getByRole('button', { name: 'Remove contract.pdf' }));
      const dialog = await screen.findByRole('dialog', { name: 'Remove attachment' });
      await user.type(within(dialog).getByRole('textbox', { name: 'Reason' }), reason);
      await user.click(within(dialog).getByRole('button', { name: 'Remove' }));
      await waitFor(() => expect(server.executedIds()).toHaveLength(n));
      await screen.findByText(WAITING);
    }

    const [a, b, c] = server.executedIds();
    expect(b).toBe(a);
    expect(c).not.toBe(a);
    expect(await server.answers()).toEqual(['approval-1', 'approval-1', 'approval-2']);
  });
});
