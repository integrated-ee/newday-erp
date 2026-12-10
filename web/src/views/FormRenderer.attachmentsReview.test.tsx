import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { DocumentsClient, UploadedContent, UploadOutcome } from '../api/documents';
import type { CommandMeta, CommandResult, Locale } from '../contracts/types';
import { fakeClient, refused, result, simulated } from '../test/fixtures';
import { renderIn } from '../test/render';
import { FormRenderer } from './FormRenderer';
import type { ViewDefinition } from './viewDefinition';

// Review of #371, spec docs/specs/file-upload.md FU42-FU44: the purchase invoice form links a file chosen twice once,
// holds the posting while a failed or refused file is listed, and offers the posted invoice when linking keeps being
// refused. On the REAL contracts.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const command = (name: string): CommandMeta => catalog.commands.find((c) => c.name === name)!;
const postInvoice = command('purchase.post-invoice');

const view: ViewDefinition = {
  id: 'purchase.invoice',
  version: 1,
  kind: 'form',
  title: { et: 'Uus ostuarve', en: 'New purchase invoice' },
  command: 'purchase.post-invoice',
  preview: 'journal-lines',
  attachments: true,
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'vendorId' }, { field: 'vendorInvoiceNo' }, { field: 'documentDate' }, { field: 'postingDate' }] },
    { id: 'lines', columns: 1, fields: [{ field: 'lines' }] },
  ],
};

const values = {
  vendorId: { id: 'vendor-v', label: 'Kontoritarbed OÜ' },
  vendorInvoiceNo: 'A-1001',
  documentDate: '2026-11-03',
  postingDate: '2026-11-05',
  lines: [{ description: 'Paper', quantity: '2', unitPrice: '150', account: { id: '4000', label: '4000' } }],
};

const posted: CommandResult = result({
  status: 'committed',
  events: [{ type: 'purchase.invoice-posted', stream: 'purchasing.invoice/co-1:PI-1', data: { number: 'PI-1' } }],
  numbers: [{ series: 'PI', number: 'PI-1', preview: false }],
});

type UploadFn = NonNullable<DocumentsClient['uploadAttachmentContent']>;

/** The route's answer: the same bytes always have the same hash, whatever the name. */
const stored = (file: File): UploadedContent => ({ sha256: 'e'.repeat(64), length: file.size, mediaType: 'application/pdf', fileName: file.name, duplicate: false });

function renderForm(upload: UploadFn, link: (payload: Record<string, unknown>) => CommandResult | Promise<CommandResult> = () => result({ status: 'committed' }), locale: Locale = 'en') {
  const client = fakeClient();
  client.simulate.mockResolvedValue(simulated([], [{ series: 'PI', number: 'PI-1', preview: true }]));
  client.execute.mockImplementation(async (name, payload) => (name === 'purchase.post-invoice' ? posted : link(payload)));
  const documents = { getDocumentStatus: vi.fn(async () => null), downloadAttachment: vi.fn(async () => new Blob([])), uploadAttachmentContent: vi.fn<UploadFn>(upload) };
  const onLanding = vi.fn();
  const utils = renderIn(
    <FormRenderer
      companyId="co-1"
      width={1280}
      currency="EUR"
      simulateDelay={0}
      command={postInvoice}
      view={view}
      initialValues={values}
      records={catalog.records ?? []}
      onLanding={onLanding}
      documents={documents}
      client={client}
    />,
    locale,
  );
  return { client, documents, onLanding, ...utils };
}

const pdf = (name: string) => new File([new Uint8Array(64)], name, { type: 'application/pdf' });
const fileInput = (region: HTMLElement) => region.querySelector<HTMLInputElement>('input[type="file"]')!;
const adds = (client: ReturnType<typeof fakeClient>) => client.execute.mock.calls.filter(([name]) => name === 'attachment.add');
const postButton = (name = 'Post purchase invoice') => screen.getByRole('button', { name });

describe('FU42 the same file chosen twice is linked once', () => {
  it('the second is told as already in the list, not listed twice; one attachment.add after the commit', async () => {
    const { user, client, onLanding } = renderForm(async (file) => ({ ok: true, content: stored(file) }));
    const region = await screen.findByRole('region', { name: 'Source documents' });

    await user.upload(fileInput(region), [pdf('invoice.pdf'), pdf('copy.pdf')]);

    expect(await within(region).findByText('invoice.pdf is already in the list.')).toBeInTheDocument();
    expect(within(region).getAllByRole('button', { name: /^Remove / })).toHaveLength(1);
    await waitFor(() => expect(postButton()).toBeEnabled());

    await user.click(postButton());
    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(adds(client)).toHaveLength(1);
  });

  it('in Estonian', async () => {
    const { user } = renderForm(async (file) => ({ ok: true, content: stored(file) }), undefined, 'et');
    const region = await screen.findByRole('region', { name: 'Algdokumendid' });

    await user.upload(fileInput(region), [pdf('invoice.pdf'), pdf('invoice.pdf')]);

    expect(await within(region).findByText('invoice.pdf on juba loendis.')).toBeInTheDocument();
  });

  it('removing the original keeps the copy listed, and posting links the copy once', async () => {
    const { user, client, onLanding } = renderForm(async (file) => ({ ok: true, content: stored(file) }));
    const region = await screen.findByRole('region', { name: 'Source documents' });
    await user.upload(fileInput(region), [pdf('invoice.pdf'), pdf('copy.pdf')]);
    await within(region).findByText('invoice.pdf is already in the list.');

    await user.click(within(region).getByRole('button', { name: 'Remove invoice.pdf' }));

    expect(await within(region).findByRole('button', { name: 'Remove copy.pdf' })).toBeInTheDocument();
    expect(within(region).queryByText('invoice.pdf is already in the list.')).not.toBeInTheDocument();
    await user.click(postButton());
    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(adds(client)).toHaveLength(1);
    expect(adds(client)[0]![1]).toMatchObject({ fileName: 'copy.pdf' });
  });

  it('a link refused attachment.duplicate counts as linked: the form lands, no alert', async () => {
    const { user, onLanding } = renderForm(
      async (file) => ({ ok: true, content: stored(file) }),
      () => refused({ code: 'attachment.duplicate', field: 'sha256', message: 'The record already has this file.' }),
    );
    const region = await screen.findByRole('region', { name: 'Source documents' });
    await user.upload(fileInput(region), [pdf('invoice.pdf')]);
    await within(region).findByRole('button', { name: 'Remove invoice.pdf' });

    await user.click(postButton());

    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('FU43 a failed or refused file holds the posting', () => {
  it.each([
    ['refused by the route', async (): Promise<UploadOutcome> => ({ ok: false, error: { code: 'attachment.type-not-allowed', field: 'file', message: 'This type of file cannot be attached.' } })],
    ['failed on the network', async (): Promise<UploadOutcome> => Promise.reject(new Error('network down'))],
  ])('%s: Post is disabled with the note until the file is removed', async (_case, upload) => {
    const { user, client } = renderForm(upload);
    const region = await screen.findByRole('region', { name: 'Source documents' });

    await user.upload(fileInput(region), [pdf('scan.pdf')]);

    await within(region).findByRole('alert');
    await waitFor(() => expect(postButton()).toBeDisabled());
    expect(screen.getByText('Remove or retry the files that could not be uploaded.')).toBeInTheDocument();

    await user.click(within(region).getByRole('button', { name: 'Remove scan.pdf' }));
    await waitFor(() => expect(postButton()).toBeEnabled());
    expect(screen.queryByText('Remove or retry the files that could not be uploaded.')).not.toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('a successful Try again enables it', async () => {
    let attempts = 0;
    const { user } = renderForm(async (file) => {
      attempts += 1;
      if (attempts === 1) throw new Error('network down');
      return { ok: true, content: stored(file) };
    });
    const region = await screen.findByRole('region', { name: 'Source documents' });
    await user.upload(fileInput(region), [pdf('scan.pdf')]);
    await within(region).findByRole('alert');
    expect(postButton()).toBeDisabled();

    await user.click(within(region).getByRole('button', { name: 'Try again' }));

    await within(region).findByRole('button', { name: 'Remove scan.pdf' });
    await waitFor(() => expect(postButton()).toBeEnabled());
  });

  it('the note in Estonian', async () => {
    const { user } = renderForm(async () => Promise.reject(new Error('network down')), undefined, 'et');
    const region = await screen.findByRole('region', { name: 'Algdokumendid' });
    await user.upload(fileInput(region), [pdf('scan.pdf')]);

    expect(await screen.findByText('Eemalda või laadi uuesti failid, mida ei õnnestunud üles laadida.')).toBeInTheDocument();
  });
});

describe('FU44 a lasting link refusal offers the posted invoice', () => {
  it('"Open PI-1" lands on PI-1 without posting again', async () => {
    const lasting = () => refused({ code: 'attachment.record-invalid', field: 'record', message: 'The record to attach the file to is not valid.' });
    const { user, client, onLanding } = renderForm(async (file) => ({ ok: true, content: stored(file) }), lasting);
    const region = await screen.findByRole('region', { name: 'Source documents' });
    await user.upload(fileInput(region), [pdf('invoice.pdf')]);
    await within(region).findByRole('button', { name: 'Remove invoice.pdf' });

    await user.click(postButton());
    await screen.findByRole('alert');
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(adds(client)).toHaveLength(2));
    expect(onLanding).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Open PI-1' }));

    await waitFor(() => expect(onLanding).toHaveBeenCalledTimes(1));
    expect(onLanding.mock.calls[0]![0]).toMatchObject({ entity: 'purchase-invoice', id: 'PI-1' });
    expect(client.execute.mock.calls.filter(([name]) => name === 'purchase.post-invoice')).toHaveLength(1);
  });

  it('in Estonian: "Ava PI-1"', async () => {
    const { user } = renderForm(async (file) => ({ ok: true, content: stored(file) }), () => refused({ code: 'attachment.record-invalid', field: 'record', message: 'x' }), 'et');
    const region = await screen.findByRole('region', { name: 'Algdokumendid' });
    await user.upload(fileInput(region), [pdf('invoice.pdf')]);
    await within(region).findByRole('button', { name: 'Eemalda invoice.pdf' });

    await user.click(postButton('Kinnita ostuarve'));

    expect(await screen.findByRole('button', { name: 'Ava PI-1' })).toBeInTheDocument();
  });
});
