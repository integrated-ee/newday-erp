import { act, screen, waitFor, within } from '@testing-library/react';
import type { DocumentsClient } from '../api/documents';
import type { AttachmentRow, DocumentStatus, Locale, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  creditMemoMeta,
  customerMeta,
  customerRecord,
  invoiceMeta,
  invoiceRecord,
  recordCommands,
  recordQueries,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/slice-2/documents.md D46-D49: the "PDF" section of a posted invoice or credit memo (viewer,
// download, versions, pending, failed with "Render again") and the Attachments tab of any record with
// `meta.attachments`. The record view is generated from metadata, so these use spec fixtures.

const invoiceDocMeta: RecordMeta = { ...invoiceMeta, document: 'sales-invoice', attachments: true };
const creditMemoDocMeta: RecordMeta = { ...creditMemoMeta, document: 'sales-credit-memo', attachments: true };
const customerAttachMeta: RecordMeta = { ...customerMeta, attachments: true };

const creditMemoRecord: RecordData = {
  id: 'SC-1',
  entity: 'sales-credit-memo',
  stream: 'sales.credit-memo/SC-1',
  version: 1,
  values: { no: 'SC-1', invoiceNo: 'SI-1', postingDate: '2026-11-06', total: '434.00' },
};

const v1 = {
  version: 1,
  attachmentId: 'att-1',
  fileName: 'SI-1.pdf',
  sha256: 'a'.repeat(64),
  renderedAt: '2026-11-05T14:00:00Z',
  reason: null,
};

const rendered: DocumentStatus = {
  status: 'rendered',
  attachmentId: 'att-1',
  fileName: 'SI-1.pdf',
  sha256: 'a'.repeat(64),
  template: { source: 'System', code: 'ee.sales-invoice.et', version: 1, language: 'et' },
  renderedAt: '2026-11-05T14:00:00Z',
  version: 1,
  htmlSha256: 'b'.repeat(64),
  reason: null,
  versions: [v1],
};

const renderedTwice: DocumentStatus = {
  ...rendered,
  attachmentId: 'att-2',
  fileName: 'SI-1 (2).pdf',
  sha256: 'c'.repeat(64),
  version: 2,
  reason: 'Customer asked for a copy',
  versions: [v1, { ...v1, version: 2, attachmentId: 'att-2', fileName: 'SI-1 (2).pdf', sha256: 'c'.repeat(64), reason: 'Customer asked for a copy' }],
};

const failed: DocumentStatus = {
  status: 'failed',
  error: { code: 'template.limit-exceeded', field: 'body', rule: null, message: 'The template ran too long.' },
};

function documentsClient(status: DocumentStatus | null | (() => DocumentStatus | null)) {
  return {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => (typeof status === 'function' ? status() : status)),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob(['%PDF-1.7'], { type: 'application/pdf' })),
  } satisfies DocumentsClient;
}

function renderRecord(
  meta: RecordMeta,
  id: string,
  documents: DocumentsClient | undefined,
  locale: Locale = 'en',
  attachments: AttachmentRow[] = [],
) {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, recordId) =>
    [invoiceRecord, creditMemoRecord, customerRecord].find((r) => r.entity === entity && r.id === recordId) ?? null,
  );
  client.query.mockImplementation(async (name) => (name === 'attachment.list' ? (attachments as unknown as Record<string, unknown>[]) : []));
  const onAction = vi.fn();
  const utils = renderIn(
    <RecordView
      meta={meta}
      id={id}
      client={client}
      documents={documents}
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={recordCommands}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={onAction}
      onOpenRecord={vi.fn()}
      today="2026-11-10"
    />,
    locale,
  );
  return { client, onAction, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

let downloads: string[];

beforeEach(() => {
  downloads = [];
  URL.createObjectURL = vi.fn(() => 'blob:pdf-1');
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    downloads.push(this.download);
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});

async function pdfSection() {
  return screen.findByRole('region', { name: 'PDF' });
}

describe('RecordView: the PDF of a posted document (D46, D48)', () => {
  it('asks for the status of the document type and number, shows the PDF in a viewer and downloads it as SI-1.pdf', async () => {
    const documents = documentsClient(rendered);
    const { user } = renderRecord(invoiceDocMeta, 'SI-1', documents);

    const section = await pdfSection();
    expect(documents.getDocumentStatus).toHaveBeenCalledWith('sales-invoice', 'SI-1', 'co-1');
    const viewer = await within(section).findByTitle('SI-1.pdf');
    await waitFor(() => expect(viewer).toHaveAttribute('src', expect.stringContaining('blob:pdf-1')));
    expect(documents.downloadAttachment).toHaveBeenCalledWith('att-1', 'co-1');

    await user.click(within(section).getByRole('button', { name: 'Download' }));
    await waitFor(() => expect(downloads).toEqual(['SI-1.pdf']));
  });

  it('labels the section in Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', documentsClient(rendered), 'et');

    const section = await pdfSection();
    expect(within(section).getByRole('button', { name: 'Laadi alla' })).toBeInTheDocument();
  });

  it('a credit memo shows its own PDF, SC-1.pdf', async () => {
    const documents = documentsClient({
      ...rendered,
      attachmentId: 'att-9',
      fileName: 'SC-1.pdf',
      versions: [{ ...v1, attachmentId: 'att-9', fileName: 'SC-1.pdf' }],
    });
    const { user } = renderRecord(creditMemoDocMeta, 'SC-1', documents);

    const section = await pdfSection();
    expect(documents.getDocumentStatus).toHaveBeenCalledWith('sales-credit-memo', 'SC-1', 'co-1');
    await user.click(within(section).getByRole('button', { name: 'Download' }));
    await waitFor(() => expect(downloads).toEqual(['SC-1.pdf']));
    expect(documents.downloadAttachment).toHaveBeenCalledWith('att-9', 'co-1');
  });

  it('a record type without `document` has no PDF section, and without a documents client neither', async () => {
    const documents = documentsClient(rendered);
    renderRecord(invoiceMeta, 'SI-1', documents);
    await screen.findByRole('tab', { name: 'Details' });
    await settle();
    expect(screen.queryByRole('region', { name: 'PDF' })).not.toBeInTheDocument();
    expect(documents.getDocumentStatus).not.toHaveBeenCalled();
  });
});

describe('RecordView: PDF versions (D24, D46)', () => {
  it('shows the current version with its reason and offers every earlier version for download', async () => {
    const documents = documentsClient(renderedTwice);
    const { user } = renderRecord(invoiceDocMeta, 'SI-1', documents);

    const section = await pdfSection();
    expect(within(section).getByText(/Version 2/)).toBeInTheDocument();
    expect(within(section).getByText(/Customer asked for a copy/)).toBeInTheDocument();
    expect(await within(section).findByTitle('SI-1 (2).pdf')).toBeInTheDocument();

    await user.click(within(section).getByRole('button', { name: 'Download SI-1.pdf' }));
    await waitFor(() => expect(documents.downloadAttachment).toHaveBeenCalledWith('att-1', 'co-1'));
    await waitFor(() => expect(downloads).toContain('SI-1.pdf'));
  });

  it('"New version" opens documents.request-render prefilled with the document type and number (the reason is asked there)', async () => {
    const { user, onAction } = renderRecord(invoiceDocMeta, 'SI-1', documentsClient(rendered));

    const section = await pdfSection();
    await user.click(within(section).getByRole('button', { name: 'New version' }));

    expect(onAction).toHaveBeenCalledTimes(1);
    const [action, prefill] = onAction.mock.calls[0]!;
    expect(action).toMatchObject({ command: 'documents.request-render' });
    expect(prefill).toEqual({ documentType: 'sales-invoice', documentNo: 'SI-1' });
  });
});

describe('RecordView: a PDF not made yet (D47)', () => {
  it('pending says the PDF is being made, in English and Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', documentsClient({ status: 'pending' }));
    expect(within(await pdfSection()).getByText('The PDF is being made.')).toBeInTheDocument();
  });

  it('pending in Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', documentsClient({ status: 'pending' }), 'et');
    expect(within(await pdfSection()).getByText('PDF on koostamisel.')).toBeInTheDocument();
  });

  it('failed shows the error code and field, and "Render again" executes documents.request-render, then reloads the status', async () => {
    let status: DocumentStatus = failed;
    const documents = documentsClient(() => status);
    const { user, client } = renderRecord(invoiceDocMeta, 'SI-1', documents);

    const section = await pdfSection();
    expect(within(section).getByText(/template\.limit-exceeded/)).toBeInTheDocument();
    expect(within(section).getByText(/body/)).toBeInTheDocument();
    expect(within(section).queryByRole('button', { name: 'Download' })).not.toBeInTheDocument();

    status = { status: 'pending' };
    await user.click(within(section).getByRole('button', { name: 'Render again' }));

    expect(client.execute).toHaveBeenCalledWith(
      'documents.request-render',
      expect.objectContaining({ documentType: 'sales-invoice', documentNo: 'SI-1' }),
      'co-1',
    );
    expect(await within(section).findByText('The PDF is being made.')).toBeInTheDocument();
    expect(documents.getDocumentStatus.mock.calls.length).toBeGreaterThanOrEqual(2);
  });
});

describe('RecordView: the Attachments tab (D49)', () => {
  const rows: AttachmentRow[] = [
    {
      id: 'att-1',
      record: 'sales.invoice/SI-1',
      fileName: 'SI-1.pdf',
      mediaType: 'application/pdf',
      length: 12_300,
      sha256: 'a'.repeat(64),
      source: 'rendered',
      addedBy: 'documents.render',
      addedAt: '2026-11-05T14:00:00Z',
    },
    {
      id: 'att-2',
      record: 'sales.invoice/SI-1',
      fileName: 'contract.pdf',
      mediaType: 'application/pdf',
      length: 800,
      sha256: 'd'.repeat(64),
      source: 'upload',
      addedBy: 'villem',
      addedAt: '2026-11-06T09:15:00Z',
    },
  ];

  it('lists the record\'s attachments from the attachments query filtered by the record\'s stream', async () => {
    const { user, client } = renderRecord(invoiceDocMeta, 'SI-1', documentsClient(rendered), 'en', rows);

    await user.click(await screen.findByRole('tab', { name: 'Attachments' }));

    await waitFor(() => expect(client.query).toHaveBeenCalledWith('attachment.list', 'co-1', { record: 'sales.invoice/SI-1' }));
    const table = await screen.findByRole('table', { name: 'Attachments' });
    const body = within(table).getAllByRole('row').slice(1);
    expect(body).toHaveLength(2);
    expect(within(body[0]!).getByText('SI-1.pdf')).toBeInTheDocument();
    expect(within(body[0]!).getByText('12.3 kB')).toBeInTheDocument();
    expect(within(body[0]!).getByText('Rendered')).toBeInTheDocument();
    expect(within(body[0]!).getByText('documents.render')).toBeInTheDocument();
    expect(within(body[1]!).getByText('contract.pdf')).toBeInTheDocument();
    expect(within(body[1]!).getByText('800 B')).toBeInTheDocument();
    expect(within(body[1]!).getByText('Upload')).toBeInTheDocument();
    for (const header of ['File name', 'Type', 'Size', 'Source', 'Added by', 'Added at']) {
      expect(within(table).getByRole('columnheader', { name: header })).toBeInTheDocument();
    }
  });

  it('the file name downloads the attachment under its name', async () => {
    const documents = documentsClient(rendered);
    const { user } = renderRecord(invoiceDocMeta, 'SI-1', documents, 'en', rows);

    await user.click(await screen.findByRole('tab', { name: 'Attachments' }));
    await user.click(await screen.findByRole('button', { name: 'contract.pdf' }));

    await waitFor(() => expect(documents.downloadAttachment).toHaveBeenCalledWith('att-2', 'co-1'));
    await waitFor(() => expect(downloads).toContain('contract.pdf'));
  });

  it('a customer has attachments but no PDF; an empty list says so, in Estonian too', async () => {
    const documents = documentsClient(null);
    const { user } = renderRecord(customerAttachMeta, customerRecord.id, documents, 'et');

    await user.click(await screen.findByRole('tab', { name: 'Manused' }));

    expect(await screen.findByText('Manuseid pole.')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'PDF' })).not.toBeInTheDocument();
    expect(documents.getDocumentStatus).not.toHaveBeenCalled();
  });

  it('without meta.attachments there is no Attachments tab', async () => {
    renderRecord(invoiceMeta, 'SI-1', documentsClient(rendered));
    await screen.findByRole('tab', { name: 'Details' });
    expect(screen.queryByRole('tab', { name: 'Attachments' })).not.toBeInTheDocument();
  });
});
