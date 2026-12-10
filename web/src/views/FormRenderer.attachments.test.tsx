import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { DocumentsClient, UploadedContent, UploadOutcome } from '../api/documents';
import { serializeCommand } from '../api/serialize';
import type { CommandMeta, CommandResult, Locale } from '../contracts/types';
import { deferred, fakeClient, refused, result, simulated, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/file-upload.md FU35-FU41 (#371): the purchase invoice form takes the vendor's PDF before posting.
// The file is uploaded as soon as it is chosen; it is linked with attachment.add only after the posting commits, to the
// stream of the posted invoice, so a refused posting leaves no attachment and a failed link never posts twice. On the
// REAL purchase.post-invoice and attachment.add contracts and the REAL record types (purchase-invoice must declare
// attachments, FU15).

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const postInvoice = command('purchase.post-invoice');
const attachmentAdd = command('attachment.add');
const records = catalog.records ?? [];

/** The shipped purchase.invoice view (PurchaseViews.Invoice) with `attachments: true` (FU17). */
const invoiceView: ViewDefinition = {
  id: 'purchase.invoice',
  version: 1,
  kind: 'form',
  title: { et: 'Uus ostuarve', en: 'New purchase invoice' },
  command: 'purchase.post-invoice',
  preview: 'journal-lines',
  attachments: true,
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'vendorId' }, { field: 'vendorInvoiceNo' }, { field: 'documentDate' }, { field: 'postingDate' }] },
    { id: 'lines', title: { et: 'Arve read', en: 'Invoice lines' }, columns: 1, fields: [{ field: 'lines' }] },
  ],
};

const withoutAttachments: ViewDefinition = { ...invoiceView, id: 'purchase.invoice.plain', attachments: false };

const values = {
  vendorId: { id: 'vendor-v', label: 'Kontoritarbed OÜ' },
  vendorInvoiceNo: 'A-1001',
  documentDate: '2026-11-03',
  postingDate: '2026-11-05',
  lines: [{ description: 'Paper', quantity: '2', unitPrice: '150', account: { id: '4000', label: '4000' } }],
};

const PI_STREAM = 'purchasing.invoice/co-1:PI-1';

const posted: CommandResult = result({
  status: 'committed',
  events: [{ type: 'purchase.invoice-posted', stream: PI_STREAM, data: { number: 'PI-1', net: '300.00', tax: '72.00', total: '372.00' } }],
  numbers: [{ series: 'PI', number: 'PI-1', preview: false }],
});

function stored(file: File): UploadedContent {
  return { sha256: 'e'.repeat(64), length: file.size, mediaType: 'application/pdf', fileName: file.name, duplicate: false };
}

type UploadFn = NonNullable<DocumentsClient['uploadAttachmentContent']>;

function documentsClient(upload?: UploadFn) {
  return {
    getDocumentStatus: vi.fn<DocumentsClient['getDocumentStatus']>(async () => null),
    downloadAttachment: vi.fn<DocumentsClient['downloadAttachment']>(async () => new Blob([])),
    uploadAttachmentContent: vi.fn<UploadFn>(upload ?? (async (file) => ({ ok: true, content: stored(file) }))),
  };
}

type Client = ReturnType<typeof fakeClient>;

function postingClient(onPost: () => CommandResult = () => posted): Client {
  const client = fakeClient();
  client.simulate.mockResolvedValue(simulated([], [{ series: 'PI', number: 'PI-1', preview: true }]));
  client.execute.mockImplementation(async (name, payload) =>
    name === 'purchase.post-invoice' ? onPost() : result({ status: 'committed', commandId: String(payload.commandId) }),
  );
  return client;
}

function renderForm(props: Partial<Omit<FormRendererProps, 'client'>> & { client?: Client } = {}, locale: Locale = 'en') {
  const client = props.client ?? postingClient();
  const documents = (props.documents ?? documentsClient()) as ReturnType<typeof documentsClient>;
  const onLanding = vi.fn();
  const onDone = vi.fn();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={postInvoice}
      view={invoiceView}
      initialValues={values}
      records={records}
      onLanding={onLanding}
      onDone={onDone}
      {...props}
      documents={documents}
      client={client}
    />,
    locale,
  );
  return { client, documents, onLanding, onDone, ...utils };
}

type User = ReturnType<typeof renderIn>['user'];

const section = (name = 'Source documents') => screen.findByRole('region', { name });

function fileInput(region: HTMLElement): HTMLInputElement {
  const input = region.querySelector<HTMLInputElement>('input[type="file"]');
  if (!input) throw new Error('the Source documents section has no file input');
  return input;
}

const invoicePdf = () => new File([new Uint8Array(64)], 'invoice.pdf', { type: 'application/pdf' });

const post = (user: User, name = 'Post purchase invoice') => user.click(screen.getByRole('button', { name }));

const calls = (client: Client, name: string) => client.execute.mock.calls.filter(([n]) => n === name);

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

async function chooseInvoice(user: User) {
  const region = await section();
  await user.upload(fileInput(region), [invoicePdf()]);
  await within(region).findByRole('button', { name: 'Remove invoice.pdf' });
  return region;
}

describe('FU35 the purchase invoice form has a Source documents section', () => {
  it('with "Add files" and the drop zone when the view takes attachments and the client can upload', async () => {
    renderForm();

    const region = await section();
    expect(within(region).getByRole('button', { name: 'Add files' })).toBeInTheDocument();
    expect(within(region).getByText('Drop files here to attach them')).toBeInTheDocument();
  });

  it('in Estonian: "Algdokumendid"', async () => {
    renderForm({}, 'et');

    const region = await section('Algdokumendid');
    expect(within(region).getByRole('button', { name: 'Lisa failid' })).toBeInTheDocument();
  });

  it('not on a view without attachments, nor without a client that can upload', async () => {
    const first = renderForm({ view: withoutAttachments });
    await screen.findByRole('button', { name: 'Post purchase invoice' });
    expect(screen.queryByRole('region', { name: 'Source documents' })).not.toBeInTheDocument();
    first.unmount();

    const listOnly: DocumentsClient = { getDocumentStatus: vi.fn(async () => null), downloadAttachment: vi.fn(async () => new Blob([])) };
    renderForm({ documents: listOnly });
    await screen.findByRole('button', { name: 'Post purchase invoice' });
    expect(screen.queryByRole('region', { name: 'Source documents' })).not.toBeInTheDocument();
  });
});

describe('FU36 a chosen file is uploaded at once', () => {
  it('shows its progress, and the post button waits until the upload is done', async () => {
    const done = deferred<UploadOutcome>();
    const documents = documentsClient(async (file, _company, onProgress) => {
      onProgress?.(32, 64);
      await done.promise;
      return { ok: true, content: stored(file) };
    });
    const { user, client } = renderForm({ documents });
    const region = await section();

    await user.upload(fileInput(region), [invoicePdf()]);

    expect(await within(region).findByRole('progressbar', { name: 'Uploading invoice.pdf' })).toBeInTheDocument();
    expect(documents.uploadAttachmentContent).toHaveBeenCalledWith(expect.any(File), 'co-1', expect.any(Function));
    expect(screen.getByRole('button', { name: 'Post purchase invoice' })).toBeDisabled();
    expect(calls(client, 'attachment.add')).toHaveLength(0);

    done.resolve({ ok: true, content: stored(invoicePdf()) });
    await within(region).findByRole('button', { name: 'Remove invoice.pdf' });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Post purchase invoice' })).toBeEnabled());
    expect(calls(client, 'attachment.add')).toHaveLength(0);
  });

  it('a file dropped on the section is uploaded the same way', async () => {
    const { documents } = renderForm();
    const region = await section();
    const files = [invoicePdf()];

    fireEvent.dragEnter(within(region).getByText('Drop files here to attach them'), { dataTransfer: { files, types: ['Files'] } });
    fireEvent.drop(within(region).getByText('Drop files here to attach them'), { dataTransfer: { files, types: ['Files'] } });

    await waitFor(() => expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1));
  });
});

describe('FU37 after the posting commits, the file is linked to the posted invoice', () => {
  it('posts first, then attachment.add to purchasing.invoice/co-1:PI-1 with the server\'s content values, then lands on PI-1', async () => {
    const { user, client, onLanding } = renderForm();
    await chooseInvoice(user);

    await post(user);

    await waitFor(() => expect(calls(client, 'attachment.add')).toHaveLength(1));
    const names = client.execute.mock.calls.map(([name]) => name);
    expect(names).toEqual(['purchase.post-invoice', 'attachment.add']);

    const [, payload, company] = calls(client, 'attachment.add')[0]!;
    expect(company).toBe('co-1');
    expect(payload).toEqual({
      commandId: expect.stringMatching(UUID),
      record: PI_STREAM,
      sha256: 'e'.repeat(64),
      length: 64,
      fileName: 'invoice.pdf',
      mediaType: 'application/pdf',
      source: 'upload',
    });
    expect(JSON.parse(serializeCommand(attachmentAdd, payload))).toMatchObject({ record: PI_STREAM, source: 'upload' });

    // The posting's own payload carries nothing about the file: it is the unchanged contract.
    const postBody = JSON.parse(serializeCommand(postInvoice, calls(client, 'purchase.post-invoice')[0]![1])) as Record<string, unknown>;
    expect(Object.keys(postBody).some((k) => /attach|file|sha/i.test(k))).toBe(false);

    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(onLanding.mock.calls[0]![0]).toMatchObject({ entity: 'purchase-invoice', id: 'PI-1' });
  });

  it('lands only after the file is linked', async () => {
    const link = deferred<CommandResult>();
    const client = postingClient();
    client.execute.mockImplementation(async (name) => (name === 'purchase.post-invoice' ? posted : link.promise));
    const { user, onLanding } = renderForm({ client });
    await chooseInvoice(user);

    await post(user);
    await waitFor(() => expect(calls(client, 'attachment.add')).toHaveLength(1));
    await settle();
    expect(onLanding).not.toHaveBeenCalled();

    link.resolve(result({ status: 'committed' }));
    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
  });
});

describe('FU38 a refused posting links nothing', () => {
  it('no attachment.add; the file stays chosen; the corrected posting links it once', async () => {
    let refuse = true;
    const client = postingClient(() =>
      refuse
        ? refused({ code: 'purchase-invoice.duplicate-vendor-invoice', field: 'vendorInvoiceNo', message: 'Vendor V already has invoice A-1001 (PI-1).' })
        : posted,
    );
    const { user, documents } = renderForm({ client });
    const region = await chooseInvoice(user);

    await post(user);
    await waitFor(() => expect(calls(client, 'purchase.post-invoice')).toHaveLength(1));
    await settle();

    expect(calls(client, 'attachment.add')).toHaveLength(0);
    expect(within(region).getByRole('button', { name: 'Remove invoice.pdf' })).toBeInTheDocument();

    refuse = false;
    await post(user);
    await waitFor(() => expect(calls(client, 'attachment.add')).toHaveLength(1));
    expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1);
  });
});

describe('FU39 a committed posting whose file could not be linked', () => {
  it('stays on the form, says so, and "Try again" links with the same command id without posting again', async () => {
    let failLink = true;
    const client = postingClient();
    client.execute.mockImplementation(async (name, payload) => {
      if (name === 'purchase.post-invoice') return posted;
      if (failLink) {
        failLink = false;
        return refused({ code: 'attachment.record-invalid', field: 'record', message: 'The record to attach the file to is not valid or belongs to another company.' });
      }
      return result({ status: 'committed', commandId: String(payload.commandId) });
    });
    const { user, onLanding } = renderForm({ client });
    await chooseInvoice(user);

    await post(user);

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('PI-1 was posted, but invoice.pdf could not be attached:');
    expect(alert).toHaveTextContent('The record to attach the file to is not valid');
    expect(onLanding).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Try again' }));

    await waitFor(() => expect(calls(client, 'attachment.add')).toHaveLength(2));
    expect(calls(client, 'attachment.add')[1]![1].commandId).toBe(calls(client, 'attachment.add')[0]![1].commandId);
    expect(calls(client, 'purchase.post-invoice')).toHaveLength(1);
    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
  });

  it('a link that fails on the network is told the same way, in Estonian', async () => {
    const client = postingClient();
    client.execute.mockImplementation(async (name) => {
      if (name === 'purchase.post-invoice') return posted;
      throw new Error('network down');
    });
    const { user } = renderForm({ client }, 'et');
    const region = await section('Algdokumendid');
    await user.upload(fileInput(region), [invoicePdf()]);
    await within(region).findByRole('button', { name: 'Eemalda invoice.pdf' });

    await post(user, 'Kinnita ostuarve');

    expect(await screen.findByRole('alert')).toHaveTextContent('PI-1 on kinnitatud, kuid faili invoice.pdf ei õnnestunud lisada:');
    expect(screen.getByRole('button', { name: 'Proovi uuesti' })).toBeInTheDocument();
  });
});

describe('FU40 a file removed before posting is not linked', () => {
  it('"Remove invoice.pdf" unchooses it without a call; the posting links nothing', async () => {
    const { user, client, documents, onLanding } = renderForm();
    const region = await chooseInvoice(user);

    await user.click(within(region).getByRole('button', { name: 'Remove invoice.pdf' }));
    expect(within(region).queryByText('invoice.pdf')).not.toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();

    await post(user);
    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(calls(client, 'attachment.add')).toHaveLength(0);
    expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1);
  });
});

describe('FU41 the live preview never uploads or links', () => {
  it('only purchase.post-invoice is simulated, with or without a chosen file', async () => {
    const { user, client, documents } = renderForm({ simulateOnOpen: true });
    await chooseInvoice(user);
    await user.click(screen.getByRole('textbox', { name: /^Vendor invoice no\./ }));
    await user.type(screen.getByRole('textbox', { name: /^Vendor invoice no\./ }), '2');
    await user.tab();

    await waitFor(() => expect(client.simulate).toHaveBeenCalled());
    expect(client.simulate.mock.calls.every(([name]) => name === 'purchase.post-invoice')).toBe(true);
    expect(client.execute).not.toHaveBeenCalled();
    expect(documents.uploadAttachmentContent).toHaveBeenCalledTimes(1);
  });
});
