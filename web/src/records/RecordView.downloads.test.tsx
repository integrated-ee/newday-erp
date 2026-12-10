import { act, screen, waitFor } from '@testing-library/react';
import type { DownloadClient } from '../api/downloads';
import type { Locale, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { commandLabel, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/bank-web.md BW51 (#370): a record type may offer files to download (`meta.downloads`). A payment file
// offers its pain.001: the button GETs the route with the record's id, saves the bytes under the server's file name,
// and is hidden once the file is cancelled (the server answers 409 then).

const paymentFileMeta: RecordMeta = {
  entity: 'payment-file',
  label: { en: 'Payment file', et: 'Maksefail' },
  stream: 'bank.payment-file',
  titleField: 'messageId',
  statusField: 'status',
  history: true,
  fields: [
    { name: 'messageId', type: 'text', required: true, label: { en: 'Message id', et: 'Sõnumi tunnus' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Olek' },
      options: [
        { value: 'created', label: { en: 'Created', et: 'Loodud' } },
        { value: 'sent', label: { en: 'Sent', et: 'Saadetud' } },
        { value: 'cancelled', label: { en: 'Cancelled', et: 'Tühistatud' } },
      ],
    },
    { name: 'controlSum', type: 'money', required: true, label: { en: 'Control sum', et: 'Kontrollsumma' } },
  ],
  downloads: [{ id: 'pain001', route: '/bank/payment-files/{id}', label: { en: 'Download pain.001', et: 'Laadi alla pain.001' }, hideWhen: { field: 'status', equals: 'cancelled' } }],
};

const file = (id: string, status: string): RecordData => ({
  id,
  entity: 'payment-file',
  stream: `bank.payment-file/${id}`,
  version: 1,
  values: { messageId: id.replaceAll('-', ''), status, controlSum: '1000.00', currency: 'EUR' },
});

function downloadClient(fileName: string | null = '6f1e00000000400080000000000000d1.xml') {
  return { download: vi.fn<DownloadClient['download']>(async () => ({ blob: new Blob(['<Document/>'], { type: 'application/xml' }), fileName })) } satisfies DownloadClient;
}

function renderRecord(record: RecordData, downloads: DownloadClient | undefined, locale: Locale = 'en') {
  const client = fakeClient();
  client.getRecord.mockImplementation(async (entity, id) => (entity === record.entity && id === record.id ? record : null));
  return renderIn(
    <RecordView
      meta={paymentFileMeta}
      id={record.id}
      client={client}
      downloads={downloads}
      companyId="co-1"
      records={[paymentFileMeta]}
      queries={recordQueries}
      commands={recordCommands}
      currency="EUR"
      commandLabel={commandLabel}
      onAction={vi.fn()}
      onOpenRecord={vi.fn()}
      today="2026-11-20"
    />,
    locale,
  );
}

let saved: string[];

beforeEach(() => {
  saved = [];
  URL.createObjectURL = vi.fn(() => 'blob:pain-1');
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    saved.push(this.download);
  });
});

afterEach(() => {
  vi.restoreAllMocks();
});

const settle = () => act(() => new Promise<void>((r) => setTimeout(r, 30)));

describe('RecordView: record downloads (BW51)', () => {
  it('Download pain.001 GETs the route with the record id and saves the file under the server\'s name', async () => {
    const downloads = downloadClient();
    const { user } = renderRecord(file('6f1e0000-0000-4000-8000-0000000000d1', 'created'), downloads);

    await user.click(await screen.findByRole('button', { name: 'Download pain.001' }));

    await waitFor(() => expect(downloads.download).toHaveBeenCalledWith('/bank/payment-files/6f1e0000-0000-4000-8000-0000000000d1', 'co-1'));
    await waitFor(() => expect(saved).toEqual(['6f1e00000000400080000000000000d1.xml']));
  });

  it('the record id is URL-encoded in the route', async () => {
    const downloads = downloadClient();
    const { user } = renderRecord(file('a b/c', 'sent'), downloads);

    await user.click(await screen.findByRole('button', { name: 'Download pain.001' }));

    await waitFor(() => expect(downloads.download).toHaveBeenCalledWith('/bank/payment-files/a%20b%2Fc', 'co-1'));
  });

  it('a cancelled file offers no download', async () => {
    const downloads = downloadClient();
    renderRecord(file('f-3', 'cancelled'), downloads);
    await screen.findByRole('tab', { name: 'Details' });
    await settle();

    expect(screen.queryByRole('button', { name: 'Download pain.001' })).not.toBeInTheDocument();
  });

  it('labels the button in Estonian', async () => {
    renderRecord(file('f-1', 'created'), downloadClient(), 'et');

    expect(await screen.findByRole('button', { name: 'Laadi alla pain.001' })).toBeInTheDocument();
  });

  it('without a download client no download is offered and the record still works', async () => {
    renderRecord(file('f-1', 'created'), undefined);
    await screen.findByRole('tab', { name: 'Details' });
    await settle();
    expect(screen.queryByRole('button', { name: 'Download pain.001' })).not.toBeInTheDocument();
  });
});
