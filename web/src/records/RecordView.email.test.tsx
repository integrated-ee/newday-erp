import { act, screen, waitFor, within } from '@testing-library/react';
import type { DocumentsClient } from '../api/documents';
import type { DocumentStatus, Locale, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import {
  allRecords,
  commandLabel,
  creditMemoMeta,
  invoiceMeta,
  invoiceRecord,
  recordCommands,
  recordQueries,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/slice-4/email.md E43-E44: a posted invoice or credit memo with a rendered PDF offers "Send by
// email" (the `email.send` form, prefilled with the document type and number; the person types the recipient), and an
// "Emails" section lists the document's messages from the `email.list` query with their status; a bounced or failed
// message shows its detail as an alert.

const invoiceDocMeta: RecordMeta = { ...invoiceMeta, document: 'sales-invoice', attachments: true };
const creditMemoDocMeta: RecordMeta = { ...creditMemoMeta, document: 'sales-credit-memo', attachments: true };

const creditMemoRecord: RecordData = {
  id: 'SC-1',
  entity: 'sales-credit-memo',
  stream: 'sales.credit-memo/SC-1',
  version: 1,
  values: { no: 'SC-1', invoiceNo: 'SI-1', postingDate: '2026-11-06', total: '434.00' },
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
  versions: [{ version: 1, attachmentId: 'att-1', fileName: 'SI-1.pdf', sha256: 'a'.repeat(64), renderedAt: '2026-11-05T14:00:00Z', reason: null }],
};

const bounce = '550 5.1.0 Requested action not taken: mailbox unavailable';

const emails: Record<string, unknown>[] = [
  {
    id: 'm-1',
    documentType: 'sales-invoice',
    documentNo: 'SI-1',
    to: 'arved@acme.ee',
    subject: 'Arve SI-1 – Demo OÜ',
    status: 'sent',
    detail: null,
    requestedBy: 'villem',
    requestedAt: '2026-11-20T10:01:00Z',
    updatedAt: '2026-11-20T10:02:00Z',
  },
  {
    id: 'm-2',
    documentType: 'sales-invoice',
    documentNo: 'SI-1',
    to: 'nobody@bounce.test',
    subject: 'Arve SI-1 – Demo OÜ',
    status: 'hard-bounce',
    detail: bounce,
    requestedBy: 'villem',
    requestedAt: '2026-11-20T10:03:00Z',
    updatedAt: '2026-11-20T10:05:00Z',
  },
];

function documentsClient(status: DocumentStatus | null) {
  return {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => status),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob(['%PDF-1.7'], { type: 'application/pdf' })),
  } satisfies DocumentsClient;
}

function renderRecord(meta: RecordMeta, id: string, status: DocumentStatus | null, rows: Record<string, unknown>[] = [], locale: Locale = 'en') {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, recordId) =>
    [invoiceRecord, creditMemoRecord].find((r) => r.entity === entity && r.id === recordId) ?? null,
  );
  client.query.mockImplementation(async (name) => (name === 'email.list' ? rows : []));
  const onAction = vi.fn();
  const documents = documentsClient(status);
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
      today="2026-11-20"
    />,
    locale,
  );
  return { client, onAction, documents, ...utils };
}

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

beforeEach(() => {
  URL.createObjectURL = vi.fn(() => 'blob:pdf-1');
  URL.revokeObjectURL = vi.fn();
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('RecordView: send a posted document by email (E43)', () => {
  it('"Send by email" opens email.send prefilled with the document type and number', async () => {
    const { user, onAction } = renderRecord(invoiceDocMeta, 'SI-1', rendered);

    const section = await screen.findByRole('region', { name: 'PDF' });
    await user.click(within(section).getByRole('button', { name: 'Send by email' }));

    expect(onAction).toHaveBeenCalledTimes(1);
    const [action, prefill] = onAction.mock.calls[0]!;
    expect(action).toMatchObject({ command: 'email.send' });
    expect(prefill).toEqual({ documentType: 'sales-invoice', documentNo: 'SI-1' });
  });

  it('is labelled in Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, [], 'et');

    const section = await screen.findByRole('region', { name: 'PDF' });
    expect(within(section).getByRole('button', { name: 'Saada e-postiga' })).toBeInTheDocument();
  });

  it('a credit memo is sent as itself', async () => {
    const { user, onAction } = renderRecord(creditMemoDocMeta, 'SC-1', { ...rendered, fileName: 'SC-1.pdf' });

    const section = await screen.findByRole('region', { name: 'PDF' });
    await user.click(within(section).getByRole('button', { name: 'Send by email' }));

    expect(onAction.mock.calls[0]![1]).toEqual({ documentType: 'sales-credit-memo', documentNo: 'SC-1' });
  });

  it('is not offered while the PDF is being made or after it failed', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', { status: 'pending' });
    const pending = await screen.findByRole('region', { name: 'PDF' });
    expect(within(pending).queryByRole('button', { name: 'Send by email' })).not.toBeInTheDocument();
  });

  it('is not offered after a failed render', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', {
      status: 'failed',
      error: { code: 'template.limit-exceeded', field: 'body', rule: null, message: 'Too complex.' },
    });
    const section = await screen.findByRole('region', { name: 'PDF' });
    expect(within(section).getByRole('button', { name: 'Render again' })).toBeInTheDocument();
    expect(within(section).queryByRole('button', { name: 'Send by email' })).not.toBeInTheDocument();
  });
});

describe('RecordView: the emails of a document (E44)', () => {
  it('lists the messages from email.list filtered by the document, with recipient and status', async () => {
    const { client } = renderRecord(invoiceDocMeta, 'SI-1', rendered, emails);

    const section = await screen.findByRole('region', { name: 'Emails' });
    await waitFor(() => expect(client.query).toHaveBeenCalledWith('email.list', 'co-1', { documentType: 'sales-invoice', documentNo: 'SI-1' }));
    expect(await within(section).findByText('arved@acme.ee')).toBeInTheDocument();
    expect(within(section).getByText('nobody@bounce.test')).toBeInTheDocument();
    expect(within(section).getByText('Sent')).toBeInTheDocument();
    expect(within(section).getByText('Bounced')).toBeInTheDocument();
  });

  it('a bounced message shows the server\'s answer as an alert', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, emails);

    const section = await screen.findByRole('region', { name: 'Emails' });
    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent(bounce);
    expect(alert).toHaveTextContent('nobody@bounce.test');
    expect(alert).not.toHaveTextContent('arved@acme.ee');
  });

  it('a failed message shows its detail as an alert too', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, [{ ...emails[0], id: 'm-3', status: 'failed', detail: '554 5.7.1 Message rejected' }]);

    const section = await screen.findByRole('region', { name: 'Emails' });
    expect(await within(section).findByText('Failed')).toBeInTheDocument();
    expect(within(section).getByRole('alert')).toHaveTextContent('554 5.7.1 Message rejected');
  });

  it('shows the statuses in Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, emails, 'et');

    const section = await screen.findByRole('region', { name: 'E-kirjad' });
    expect(await within(section).findByText('Saadetud')).toBeInTheDocument();
    expect(within(section).getByText('Tagasi põrkunud')).toBeInTheDocument();
  });

  it('every status has its words', async () => {
    const statuses: [string, string][] = [
      ['requested', 'Waiting to be sent'],
      ['delivered', 'Delivered'],
      ['soft-bounce', 'Delivery delayed'],
      ['complaint', 'Marked as spam'],
      ['suppressed', 'Not sent (address blocked)'],
    ];
    renderRecord(
      invoiceDocMeta,
      'SI-1',
      rendered,
      statuses.map(([status], i) => ({ ...emails[0], id: `m-${i}`, to: `r${i}@acme.ee`, status })),
    );

    const section = await screen.findByRole('region', { name: 'Emails' });
    for (const [, words] of statuses) {
      expect(await within(section).findByText(words)).toBeInTheDocument();
    }
  });

  it('says so when nothing was sent yet', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, []);
    expect(await within(await screen.findByRole('region', { name: 'Emails' })).findByText('No emails yet.')).toBeInTheDocument();
  });

  it('the empty list in Estonian', async () => {
    renderRecord(invoiceDocMeta, 'SI-1', rendered, [], 'et');
    expect(await within(await screen.findByRole('region', { name: 'E-kirjad' })).findByText('E-kirju pole saadetud.')).toBeInTheDocument();
  });

  it('a credit memo lists its own messages', async () => {
    const { client } = renderRecord(creditMemoDocMeta, 'SC-1', { ...rendered, fileName: 'SC-1.pdf' }, []);

    await screen.findByRole('region', { name: 'Emails' });
    await waitFor(() => expect(client.query).toHaveBeenCalledWith('email.list', 'co-1', { documentType: 'sales-credit-memo', documentNo: 'SC-1' }));
  });

  it('a record without `document` has no Emails section and asks for no emails', async () => {
    const { client } = renderRecord(invoiceMeta, 'SI-1', rendered, emails);

    await screen.findByRole('tab', { name: 'Details' });
    await settle();
    expect(screen.queryByRole('region', { name: 'Emails' })).not.toBeInTheDocument();
    expect(client.query).not.toHaveBeenCalledWith('email.list', expect.anything(), expect.anything());
  });
});
