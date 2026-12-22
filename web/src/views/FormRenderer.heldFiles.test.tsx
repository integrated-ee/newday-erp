import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { act, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { DocumentsClient, UploadedContent } from '../api/documents';
import type { CommandMeta, CommandResult, Locale } from '../contracts/types';
import { fakeClient, result, simulated } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { FormRendererProps } from './rendererTypes';
import type { ViewDefinition } from './viewDefinition';

// #812, review of #871 (major 6, minor 3): source documents on a held posting. The files are linked only to a committed
// posting (spec file-upload FU37), so while the posting waits for approval the notice names the files not attached yet
// and they count as unsaved; posting the same form again after the approval sends the same command id, is answered as
// committed and links them. A committed posting whose attachment.add is held says where that waits. On the REAL
// purchase.post-invoice and attachment.add contracts, from the reviewer's probe (Probe.files.test.tsx) with its
// assertions turned to the wanted behaviour.
const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}

const postInvoice = command('purchase.post-invoice');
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
    <MemoryRouter><FormRenderer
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
    /></MemoryRouter>,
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

/** The server's answer to a posting held for approval: the proposal, nothing committed. */
const heldAnswer = { ...result({ status: 'pending-approval', approvalId: 'approval-1' }), events: posted.events, numbers: [] } as CommandResult;

const WAITING = /Waiting for approval/;

describe('#812 a held purchase invoice with a source document', () => {
  it('names the file not attached yet, and the form stays unsaved while it is not', async () => {
    const client = postingClient(() => heldAnswer);
    const onDirtyChange = vi.fn();
    const { user } = renderForm({ client, onDirtyChange });
    await chooseInvoice(user);
    await post(user);
    const notice = (await screen.findByText(WAITING)).closest('[role="status"]') as HTMLElement;
    await settle();

    expect(notice).toHaveTextContent('Not attached yet: invoice.pdf. They are attached when you send this form again after the approval.');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');
    expect(calls(client, 'attachment.add')).toHaveLength(0);
    expect(onDirtyChange, 'the file is attached only by posting again: leaving asks first').toHaveBeenLastCalledWith(true);
  });

  it('in Estonian', async () => {
    const client = postingClient(() => heldAnswer);
    const { user } = renderForm({ client }, 'et');
    const region = await section('Algdokumendid');
    await user.upload(fileInput(region), [invoicePdf()]);
    await within(region).findByRole('button', { name: /invoice\.pdf/ });
    await user.click(screen.getByRole('button', { name: postInvoice.label.et }));
    expect(await screen.findByText(/Veel lisamata: invoice\.pdf\./)).toBeInTheDocument();
  });

  it('posted again after the approval: the same command id, answered committed, then the file is linked and the form lands', async () => {
    let approved = false;
    const client = postingClient(() => (approved ? posted : heldAnswer));
    const { user, onLanding } = renderForm({ client });
    await chooseInvoice(user);
    await post(user);
    await screen.findByText(WAITING);
    await settle();
    approved = true;

    await post(user);
    await waitFor(() => expect(onLanding).toHaveBeenCalled());

    const ids = calls(client, 'purchase.post-invoice').map(([, payload]) => payload.commandId);
    expect(ids).toHaveLength(2);
    expect(ids[1], 'the same payload is the same command: the approved one').toBe(ids[0]);
    expect(client.execute.mock.calls.map(([n]) => n)).toEqual(['purchase.post-invoice', 'purchase.post-invoice', 'attachment.add']);
  });

  it('a committed posting whose attachment.add is held: the notice names the file and links to the queue; nothing is posted again', async () => {
    const client = fakeClient();
    client.simulate.mockResolvedValue(simulated([], [{ series: 'PI', number: 'PI-1', preview: true }]));
    client.execute.mockImplementation(async (name, payload) =>
      name === 'purchase.post-invoice' ? posted : ({ ...result({ status: 'pending-approval', approvalId: 'approval-9' }), commandId: String(payload.commandId) } as CommandResult),
    );
    const { user, onLanding } = renderForm({ client });
    await chooseInvoice(user);
    await post(user);

    const notice = (await screen.findByText('PI-1 was posted; attaching invoice.pdf waits for approval.')).closest('[role="status"]') as HTMLElement;
    expect(notice).toHaveAttribute('data-approval-id', 'approval-9');
    expect(within(notice).getByRole('link', { name: 'Open the queue' })).toHaveAttribute('href', '/#queue');
    expect(screen.queryByRole('alert'), 'a held link is not a failure').not.toBeInTheDocument();
    expect(onLanding).not.toHaveBeenCalled();
    expect(calls(client, 'purchase.post-invoice')).toHaveLength(1);

    await user.click(screen.getByRole('button', { name: 'Open PI-1' }));
    await waitFor(() => expect(onLanding).toHaveBeenCalled());
    expect(calls(client, 'purchase.post-invoice')).toHaveLength(1);
  });
});
