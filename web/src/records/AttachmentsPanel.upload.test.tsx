import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { DocumentsClient, UploadedContent, UploadOutcome } from '../api/documents';
import { serializeCommand } from '../api/serialize';
import type { AttachmentRow, CommandMeta, Locale, RecordData, RecordMeta } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { deferred, fakeClient, refused, result, UUID } from '../test/fixtures';
import { allRecords, commandLabel, invoiceMeta, invoiceRecord, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// Spec docs/specs/file-upload.md FU20-FU29 (#371): the Attachments tab of D49 gains upload (a button and drag and drop,
// several files one after another, progress, refusals before and after sending) and remove, for a person who may run
// attachment.add / attachment.remove. The commands are the REAL generated contracts (contracts/ui-metadata.json), so the
// payloads the tab sends are checked against what the server accepts.

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function realCommand(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const attachmentAdd = realCommand('attachment.add');
const attachmentRemove = realCommand('attachment.remove');

const invoiceAttachMeta: RecordMeta = { ...invoiceMeta, attachments: true };
const STREAM = invoiceRecord.stream;

const rendered: AttachmentRow = {
  id: 'att-1',
  record: STREAM,
  fileName: 'SI-1.pdf',
  mediaType: 'application/pdf',
  length: 12_300,
  sha256: 'a'.repeat(64),
  source: 'rendered',
  addedBy: 'documents.render',
  addedAt: '2026-11-05T14:00:00Z',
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

/** What the route answers for a file: the server's own type and cleaned name, never the browser's. */
function stored(file: File, overrides: Partial<UploadedContent> = {}): UploadedContent {
  const sha = (file.name.charCodeAt(0) % 16).toString(16).repeat(64);
  return { sha256: sha, length: file.size, mediaType: file.name.endsWith('.png') ? 'image/png' : 'application/pdf', fileName: `server-${file.name}`, duplicate: false, ...overrides };
}

type UploadFn = NonNullable<DocumentsClient['uploadAttachmentContent']>;

function documentsClient(upload?: UploadFn) {
  const client = {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => null),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob(['%PDF-1.7'], { type: 'application/pdf' })),
    uploadAttachmentContent: vi.fn<UploadFn>(upload ?? (async (file) => ({ ok: true, content: stored(file) }))),
  };
  return client;
}

/** A documents client as it was before #371: list and download only. */
function listOnlyClient(): DocumentsClient {
  return {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => null),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob([])),
  };
}

interface Options {
  meta?: RecordMeta;
  record?: RecordData;
  documents?: DocumentsClient;
  commands?: CommandMeta[];
  locale?: Locale;
  rows?: AttachmentRow[];
  withCatalog?: boolean;
}

function renderRecord(options: Options = {}) {
  const meta = options.meta ?? invoiceAttachMeta;
  const record = options.record ?? invoiceRecord;
  const documents = (options.documents ?? documentsClient()) as ReturnType<typeof documentsClient>;
  const client = fakeClient();
  let rows = options.rows ?? [rendered, uploaded];
  client.getRecord.mockImplementation(async (entity, id) => (entity === record.entity && id === record.id ? record : null));
  client.query.mockImplementation(async (name) => (name === 'attachment.list' ? (rows as unknown as Record<string, unknown>[]) : []));
  client.execute.mockImplementation(async (name, payload) => {
    if (name === 'attachment.add') {
      rows = [
        ...rows,
        {
          id: String(payload.commandId),
          record: String(payload.record),
          fileName: String(payload.fileName),
          mediaType: String(payload.mediaType),
          length: Number(payload.length),
          sha256: String(payload.sha256),
          source: 'upload',
          addedBy: 'villem',
          addedAt: '2026-12-02T10:00:00Z',
        },
      ];
    }
    if (name === 'attachment.remove') rows = rows.filter((r) => r.id !== payload.attachmentId);
    return result({ status: 'committed', commandId: String(payload.commandId) });
  });
  const view = (
    <RecordView
      meta={meta}
      id={record.id}
      client={client}
      documents={documents}
      companyId="co-1"
      records={allRecords}
      queries={recordQueries}
      commands={options.commands ?? [...recordCommands, attachmentAdd, attachmentRemove]}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-12-02"
    />
  );
  const utils = renderIn(options.withCatalog ? <ServerTextContext.Provider value={catalog.messages ?? null}>{view}</ServerTextContext.Provider> : view, options.locale ?? 'en');
  return { client, documents, ...utils };
}

async function openTab(user: ReturnType<typeof renderIn>['user'], name = 'Attachments') {
  await user.click(await screen.findByRole('tab', { name }));
  return screen.findByRole('tabpanel', { name });
}

function fileInput(panel: HTMLElement): HTMLInputElement {
  const input = panel.querySelector<HTMLInputElement>('input[type="file"]');
  if (!input) throw new Error('the Attachments tab has no file input');
  return input;
}

const pdf = (name: string, size = 12_300) => new File([new Uint8Array(Math.min(size, 64))], name, { type: 'application/pdf' });

function sized(file: File, size: number): File {
  Object.defineProperty(file, 'size', { value: size });
  return file;
}

/** The percentage a progress bar shows: aria-valuenow, else a native <progress>'s value / max. */
function percent(bar: HTMLElement): number {
  const now = bar.getAttribute('aria-valuenow');
  if (now !== null) {
    const max = Number(bar.getAttribute('aria-valuemax') ?? '100');
    return Math.round((Number(now) / max) * 100);
  }
  const progress = bar as HTMLProgressElement;
  return Math.round((progress.value / progress.max) * 100);
}

const addCalls = (client: ReturnType<typeof fakeClient>) => client.execute.mock.calls.filter(([name]) => name === 'attachment.add');

afterEach(() => {
  vi.restoreAllMocks();
});

describe('FU20 the Attachments tab offers upload to a person who may add attachments', () => {
  it('shows "Add files", the drop zone and the accepted types above the list', async () => {
    const { user } = renderRecord();
    const panel = await openTab(user);

    expect(within(panel).getByRole('button', { name: 'Add files' })).toBeInTheDocument();
    expect(within(panel).getByText('Drop files here to attach them')).toBeInTheDocument();
    expect(within(panel).getByText('PDF, PNG, JPEG, TIFF, XML or CSV, up to 50 MB each.')).toBeInTheDocument();
    expect(await within(panel).findByRole('table', { name: 'Attachments' })).toBeInTheDocument();
  });

  it('labels it in Estonian', async () => {
    const { user } = renderRecord({ locale: 'et' });
    const panel = await openTab(user, 'Manused');

    expect(within(panel).getByRole('button', { name: 'Lisa failid' })).toBeInTheDocument();
    expect(within(panel).getByText('Lohista failid siia, et need lisada')).toBeInTheDocument();
    expect(within(panel).getByText('PDF, PNG, JPEG, TIFF, XML või CSV, igaüks kuni 50 MB.')).toBeInTheDocument();
  });

  it('without attachment.add permitted, or with a client that cannot upload, the tab only lists (D49)', async () => {
    const first = renderRecord({ commands: [...recordCommands, attachmentRemove] });
    let panel = await openTab(first.user);
    expect(await within(panel).findByRole('table', { name: 'Attachments' })).toBeInTheDocument();
    expect(within(panel).queryByRole('button', { name: 'Add files' })).not.toBeInTheDocument();
    expect(panel.querySelector('input[type="file"]')).toBeNull();
    first.unmount();

    const second = renderRecord({ documents: listOnlyClient() });
    panel = await openTab(second.user);
    expect(await within(panel).findByRole('table', { name: 'Attachments' })).toBeInTheDocument();
    expect(within(panel).queryByRole('button', { name: 'Add files' })).not.toBeInTheDocument();
  });

  it('a purchase invoice of the REAL metadata has the tab with upload (FU15)', async () => {
    const purchaseInvoice = (catalog.records ?? []).find((r) => r.entity === 'purchase-invoice');
    expect(purchaseInvoice, 'the real metadata has a purchase-invoice record').toBeDefined();
    const record: RecordData = { id: 'PI-1', entity: 'purchase-invoice', stream: 'purchasing.invoice/co-1:PI-1', version: 1, values: { number: 'PI-1', status: 'posted' } };

    const { user } = renderRecord({ meta: purchaseInvoice!, record, rows: [] });
    const panel = await openTab(user);

    expect(within(panel).getByRole('button', { name: 'Add files' })).toBeInTheDocument();
  });
});

describe('FU21 several files are uploaded one after another and each is linked with attachment.add', () => {
  it('uploads a.pdf, then b.png, and links each with the server\'s content values to the record\'s stream', async () => {
    const first = deferred<UploadOutcome>();
    const documents = documentsClient(async (file) => (file.name === 'a.pdf' ? first.promise : { ok: true, content: stored(file) }));
    const { user, client } = renderRecord({ documents });
    const panel = await openTab(user);
    const a = pdf('a.pdf');
    const b = new File([new Uint8Array(8)], 'b.png', { type: 'image/png' });

    await user.upload(fileInput(panel), [a, b]);

    await waitFor(() => expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1));
    expect(documents.uploadAttachmentContent.mock.calls[0]![0]).toBe(a);
    expect(documents.uploadAttachmentContent.mock.calls[0]![1]).toBe('co-1');
    // b.png waits until a.pdf is done: one upload at a time, in the order chosen.
    await act(() => new Promise<void>((r) => setTimeout(r, 30)));
    expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1);

    first.resolve({ ok: true, content: stored(a) });
    await waitFor(() => expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(2));
    expect(documents.uploadAttachmentContent.mock.calls[1]![0]).toBe(b);
    await waitFor(() => expect(addCalls(client)).toHaveLength(2));

    const [[, firstPayload, firstCompany], [, secondPayload]] = addCalls(client) as [Parameters<typeof client.execute>, Parameters<typeof client.execute>];
    expect(firstCompany).toBe('co-1');
    expect(firstPayload).toEqual({
      commandId: expect.stringMatching(UUID),
      record: STREAM,
      sha256: stored(a).sha256,
      length: a.size,
      fileName: 'server-a.pdf',
      mediaType: 'application/pdf',
      source: 'upload',
    });
    expect(secondPayload).toMatchObject({ record: STREAM, fileName: 'server-b.png', mediaType: 'image/png', source: 'upload' });
    expect(secondPayload.commandId).not.toBe(firstPayload.commandId);

    // The payload is what the real contract accepts.
    const body = JSON.parse(serializeCommand(attachmentAdd, firstPayload)) as Record<string, unknown>;
    expect(body).toEqual({ commandId: firstPayload.commandId, record: STREAM, sha256: stored(a).sha256, length: a.size, fileName: 'server-a.pdf', mediaType: 'application/pdf', source: 'upload' });

    // The list is read again and shows both; each file is announced.
    const table = await within(panel).findByRole('table', { name: 'Attachments' });
    expect(await within(table).findByText('server-a.pdf')).toBeInTheDocument();
    expect(await within(table).findByText('server-b.png')).toBeInTheDocument();
    expect(client.query.mock.calls.filter(([name]) => name === 'attachment.list').length).toBeGreaterThanOrEqual(2);
    expect(await within(panel).findByText('server-a.pdf attached.')).toBeInTheDocument();
  });

  it('announces in Estonian', async () => {
    const { user } = renderRecord({ locale: 'et' });
    const panel = await openTab(user, 'Manused');

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    expect(await within(panel).findByText('server-a.pdf on lisatud.')).toBeInTheDocument();
  });
});

describe('FU22 progress', () => {
  it('shows "Uploading a.pdf" at the share sent, and removes it once the file is attached', async () => {
    const done = deferred<UploadOutcome>();
    const documents = documentsClient(async (file, _company, onProgress) => {
      onProgress?.(6_150, 12_300);
      await done.promise;
      return { ok: true, content: stored(file) };
    });
    const { user } = renderRecord({ documents });
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    const bar = await within(panel).findByRole('progressbar', { name: 'Uploading a.pdf' });
    expect(percent(bar)).toBe(50);

    done.resolve({ ok: true, content: stored(pdf('a.pdf')) });
    await waitFor(() => expect(within(panel).queryByRole('progressbar', { name: 'Uploading a.pdf' })).not.toBeInTheDocument());
  });

  it('names the progress bar in Estonian', async () => {
    const documents = documentsClient(async (_file, _company, onProgress) => {
      onProgress?.(1, 4);
      return new Promise<UploadOutcome>(() => {});
    });
    const { user } = renderRecord({ documents, locale: 'et' });
    const panel = await openTab(user, 'Manused');

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    expect(percent(await within(panel).findByRole('progressbar', { name: 'Laadin üles: a.pdf' }))).toBe(25);
  });
});

describe('FU23 drag and drop', () => {
  it('dropping two files on the drop zone uploads and links both', async () => {
    const { user, documents, client } = renderRecord();
    const panel = await openTab(user);
    const zone = within(panel).getByText('Drop files here to attach them');
    const files = [pdf('a.pdf'), pdf('b.pdf')];

    fireEvent.dragEnter(zone, { dataTransfer: { files, types: ['Files'] } });
    fireEvent.dragOver(zone, { dataTransfer: { files, types: ['Files'] } });
    fireEvent.drop(zone, { dataTransfer: { files, types: ['Files'] } });

    await waitFor(() => expect(addCalls(client)).toHaveLength(2));
    expect(documents.uploadAttachmentContent.mock.calls.map(([file]) => file.name)).toEqual(['a.pdf', 'b.pdf']);
  });

  it('a drop without attachment.add permitted does nothing', async () => {
    const { user, documents, client } = renderRecord({ commands: [...recordCommands] });
    const panel = await openTab(user);
    await within(panel).findByRole('table', { name: 'Attachments' });

    fireEvent.drop(panel, { dataTransfer: { files: [pdf('a.pdf')], types: ['Files'] } });
    await act(() => new Promise<void>((r) => setTimeout(r, 30)));

    expect(documents.uploadAttachmentContent).not.toHaveBeenCalled();
    expect(addCalls(client)).toHaveLength(0);
  });
});

describe('FU24-FU26 refusals are told per file, and the other files go on', () => {
  it('a file over 50 MB is refused in the browser before anything is sent', async () => {
    const { user, documents, client } = renderRecord();
    const panel = await openTab(user);
    const big = sized(pdf('big.pdf'), 52_428_801);

    await user.upload(fileInput(panel), [big, pdf('a.pdf')]);

    const alert = await within(panel).findByRole('alert');
    expect(alert).toHaveTextContent('big.pdf');
    expect(alert).toHaveTextContent('The file is larger than 50 MB.');
    await waitFor(() => expect(addCalls(client)).toHaveLength(1));
    expect(documents.uploadAttachmentContent.mock.calls.map(([file]) => file.name)).toEqual(['a.pdf']);
  });

  it('exactly 50 MB is sent', async () => {
    const { user, documents } = renderRecord();
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [sized(pdf('edge.pdf'), 52_428_800)]);

    await waitFor(() => expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1));
  });

  it('the Estonian text of the size refusal comes from the server catalogue (the same code as the route\'s)', async () => {
    const { user } = renderRecord({ locale: 'et', withCatalog: true });
    const panel = await openTab(user, 'Manused');

    await user.upload(fileInput(panel), [sized(pdf('big.pdf'), 52_428_801)]);

    const alert = await within(panel).findByRole('alert');
    expect(alert).toHaveTextContent('big.pdf: Fail on suurem kui 50 MB.');
  });

  it('a type the route refuses is told with the route\'s message; it is not linked; the next file is', async () => {
    const documents = documentsClient(async (file) =>
      file.name === 'fake.pdf'
        ? { ok: false, error: { code: 'attachment.type-not-allowed', field: 'file', message: 'This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV.' } }
        : { ok: true, content: stored(file) },
    );
    const { user, client } = renderRecord({ documents });
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('fake.pdf'), pdf('a.pdf')]);

    const alert = await within(panel).findByRole('alert');
    expect(alert).toHaveTextContent('fake.pdf');
    expect(alert).toHaveTextContent('This type of file cannot be attached.');
    await waitFor(() => expect(addCalls(client)).toHaveLength(1));
    expect(addCalls(client)[0]![1]).toMatchObject({ fileName: 'server-a.pdf' });
  });

  it('the same file twice: the second link is refused attachment.duplicate and told by name', async () => {
    const { user, client } = renderRecord();
    client.execute.mockImplementation(async (name, payload) =>
      name === 'attachment.add' && addCalls(client).length > 1
        ? refused({ code: 'attachment.duplicate', field: 'sha256', message: 'The record already has this file.' })
        : result({ status: 'committed', commandId: String(payload.commandId) }),
    );
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('a.pdf'), pdf('a.pdf')]);

    const alert = await within(panel).findByRole('alert');
    expect(alert).toHaveTextContent('server-a.pdf: The record already has this file.');
  });

  it('in Estonian the duplicate refusal is the catalogue\'s', async () => {
    const { user, client } = renderRecord({ locale: 'et', withCatalog: true });
    client.execute.mockImplementation(async () => refused({ code: 'attachment.duplicate', field: 'sha256', message: 'The record already has this file.' }));
    const panel = await openTab(user, 'Manused');

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    expect(await within(panel).findByRole('alert')).toHaveTextContent('server-a.pdf: Kirjel on see fail juba olemas.');
  });
});

describe('FU27 failures offer "Try again"', () => {
  it('a failed upload is told and uploaded again on "Try again", then linked', async () => {
    let attempts = 0;
    const documents = documentsClient(async (file) => {
      attempts += 1;
      if (attempts === 1) throw new Error('network down');
      return { ok: true, content: stored(file) };
    });
    const { user, client } = renderRecord({ documents });
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    const alert = await within(panel).findByRole('alert');
    expect(alert).toHaveTextContent('Could not upload a.pdf.');
    expect(addCalls(client)).toHaveLength(0);
    await user.click(within(panel).getByRole('button', { name: 'Try again' }));

    await waitFor(() => expect(addCalls(client)).toHaveLength(1));
    expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(2);
  });

  it('a failed attachment.add is retried with the same command id', async () => {
    const { user, client } = renderRecord();
    let failOnce = true;
    client.execute.mockImplementation(async (name, payload) => {
      if (name === 'attachment.add' && failOnce) {
        failOnce = false;
        throw new Error('network down');
      }
      return result({ status: 'committed', commandId: String(payload.commandId) });
    });
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('a.pdf')]);
    await within(panel).findByRole('alert');
    await user.click(within(panel).getByRole('button', { name: 'Try again' }));

    await waitFor(() => expect(addCalls(client)).toHaveLength(2));
    expect(addCalls(client)[1]![1].commandId).toBe(addCalls(client)[0]![1].commandId);
  });

  it('says it in Estonian', async () => {
    const documents = documentsClient(async () => {
      throw new Error('network down');
    });
    const { user } = renderRecord({ documents, locale: 'et' });
    const panel = await openTab(user, 'Manused');

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    expect(await within(panel).findByRole('alert')).toHaveTextContent('Faili a.pdf üleslaadimine ebaõnnestus.');
    expect(within(panel).getByRole('button', { name: 'Proovi uuesti' })).toBeInTheDocument();
  });
});

describe('FU28 remove', () => {
  it('an uploaded file is removed with attachment.remove and the reason; a rendered PDF offers no Remove', async () => {
    const { user, client } = renderRecord();
    const panel = await openTab(user);
    await within(panel).findByRole('table', { name: 'Attachments' });

    expect(within(panel).queryByRole('button', { name: 'Remove SI-1.pdf' })).not.toBeInTheDocument();
    await user.click(within(panel).getByRole('button', { name: 'Remove contract.pdf' }));

    const dialog = await screen.findByRole('dialog', { name: 'Remove attachment' });
    expect(dialog).toHaveTextContent('contract.pdf is removed from this record. The file itself is kept.');
    await user.type(within(dialog).getByRole('textbox', { name: 'Reason' }), 'wrong file');
    await user.click(within(dialog).getByRole('button', { name: 'Remove' }));

    await waitFor(() =>
      expect(client.execute).toHaveBeenCalledWith(
        'attachment.remove',
        { commandId: expect.stringMatching(UUID), record: STREAM, attachmentId: 'att-2', reason: 'wrong file' },
        'co-1',
      ),
    );
    const removeCall = client.execute.mock.calls.find(([name]) => name === 'attachment.remove')!;
    expect(JSON.parse(serializeCommand(attachmentRemove, removeCall[1]))).toEqual({ commandId: removeCall[1].commandId, record: STREAM, attachmentId: 'att-2', reason: 'wrong file' });
    await waitFor(() => expect(within(panel).queryByText('contract.pdf')).not.toBeInTheDocument());
  });

  it('Cancel removes nothing', async () => {
    const { user, client } = renderRecord();
    const panel = await openTab(user);
    await within(panel).findByRole('table', { name: 'Attachments' });

    await user.click(within(panel).getByRole('button', { name: 'Remove contract.pdf' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Remove attachment' })).getByRole('button', { name: 'Cancel' }));

    expect(client.execute).not.toHaveBeenCalled();
    expect(within(panel).getByText('contract.pdf')).toBeInTheDocument();
  });

  it('without attachment.remove permitted there is no Remove', async () => {
    const { user } = renderRecord({ commands: [...recordCommands, attachmentAdd] });
    const panel = await openTab(user);
    await within(panel).findByRole('table', { name: 'Attachments' });

    expect(within(panel).queryByRole('button', { name: /^Remove / })).not.toBeInTheDocument();
  });

  it('labels the remove in Estonian', async () => {
    const { user } = renderRecord({ locale: 'et' });
    const panel = await openTab(user, 'Manused');
    await within(panel).findByRole('table', { name: 'Manused' });

    await user.click(within(panel).getByRole('button', { name: 'Eemalda contract.pdf' }));

    const dialog = await screen.findByRole('dialog', { name: 'Eemalda manus' });
    expect(dialog).toHaveTextContent('contract.pdf eemaldatakse kirjelt. Fail ise säilib.');
    expect(within(dialog).getByRole('textbox', { name: 'Põhjus' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Eemalda' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Loobu' })).toBeInTheDocument();
  });
});

describe('FU29 keyboard', () => {
  it('"Add files" is a focusable button and Enter or Space opens the file chooser', async () => {
    const { user } = renderRecord();
    const panel = await openTab(user);
    const opened: HTMLInputElement[] = [];
    vi.spyOn(HTMLInputElement.prototype, 'click').mockImplementation(function (this: HTMLInputElement) {
      opened.push(this);
    });

    const button = within(panel).getByRole('button', { name: 'Add files' });
    expect(button.tagName).toBe('BUTTON');
    expect(button).not.toHaveAttribute('tabindex', '-1');
    button.focus();
    await user.keyboard('{Enter}');
    await user.keyboard(' ');

    expect(opened).toHaveLength(2);
    expect(opened.every((input) => input.type === 'file' && input.multiple)).toBe(true);
  });

  it('the remove dialog takes the focus and gives it back to its button on Cancel', async () => {
    const { user } = renderRecord();
    const panel = await openTab(user);
    await within(panel).findByRole('table', { name: 'Attachments' });
    const remove = within(panel).getByRole('button', { name: 'Remove contract.pdf' });

    remove.focus();
    await user.keyboard('{Enter}');
    const dialog = await screen.findByRole('dialog', { name: 'Remove attachment' });
    await waitFor(() => expect(dialog).toContainElement(document.activeElement as HTMLElement));

    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(remove).toHaveFocus());
  });

  it('results are announced: a status for an attached file', async () => {
    const { user } = renderRecord();
    const panel = await openTab(user);

    await user.upload(fileInput(panel), [pdf('a.pdf')]);

    const message = await within(panel).findByText('server-a.pdf attached.');
    expect(message.closest('[role="status"], [aria-live="polite"]')).not.toBeNull();
  });
});
