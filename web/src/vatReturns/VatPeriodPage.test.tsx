import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { EventSummary } from '../contracts/types';
import type { Session } from '../shell/session';
import { refused, result, UUID } from '../test/fixtures';
import {
  KMD_JAN_UNFINISHED_JSON,
  KMD_NOV_ACCEPTED_JSON,
  KMD_NOV_FILED_JSON,
  KMD_NOV_FILED_LATE_JSON,
  KMD_NOV_LATE_NO_CHANGE_JSON,
  KMD_NOV_NO_REGISTRATION_JSON,
  KMD_NOV_OPEN_JSON,
  KMD_NOV_PENDING_JSON,
  KMD_NOV_REJECTED_JSON,
  KMD_NOV_STRAY_JSON,
  KMD_NOVEMBER_FILED_CONTENT,
  KMD_NOVEMBER_PREVIEW_CONTENT,
  KMD_NOVEMBER_PREVIEW_HASH,
  VD_DEC_NOT_REQUIRED_JSON,
  VD_NOV_JSON,
} from '../test/vatReturnFixtures';
import { blobText, captureDownloads, FILER_SCOPES, renderVat, rowOf, rowTexts, sessionWith, userWith, vatClient } from '../test/vatReturnPages';

// docs/specs/vat-returns-web.md VR52-VR62 (#373): one tax period at /vat-returns/{returnCode}/{periodStart}: every box
// as the server computed it, explain down to the documents (no request: the preview carries them), the annexes, the XML
// as previewed and as filed, filing and amending (simulated first, with the preview's hash), the authority's answer, the
// reconciliation with the books. The page computes no amount.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const KMD_NOV = '/vat-returns/KMD/2026-11-01';

function given(detail: string | string[] = KMD_NOV_OPEN_JSON, options: { scopes?: readonly string[]; notPermitted?: readonly string[] } = {}) {
  const scopes = options.scopes ?? FILER_SCOPES;
  const client = vatClient(detail);
  auth.user = userWith(scopes);
  session.value = sessionWith(client, scopes, options.notPermitted ?? []);
  return client;
}

async function boxes(name = 'Boxes') {
  return screen.findByRole('table', { name });
}

const FILED_EVENTS: EventSummary[] = [
  {
    type: 'vat.return-filed',
    data: {
      returnCode: 'KMD',
      periodStart: '2026-11-01',
      filingNo: 1,
      channel: 'manual',
      status: 'filed-by-hand',
      file: { fileName: 'KMD-12345678-2026-11.xml', mediaType: 'application/xml', content: KMD_NOVEMBER_PREVIEW_CONTENT, hash: KMD_NOVEMBER_PREVIEW_HASH },
    },
  },
  {
    type: 'vat.return-settled',
    data: { returnCode: 'KMD', periodStart: '2026-11-01', filingNo: 1, postingDate: '2026-11-30', documentNo: 'KMD-2026-11-1', payable: '287.40', lines: [] },
  },
];

describe('VR52 the period and its boxes', () => {
  it('asks once and shows the return, the period, the due date, the status and every box in form order', async () => {
    const client = given();
    renderVat([KMD_NOV]);

    const table = await boxes();

    expect(client.getTaxPeriod).toHaveBeenCalledTimes(1);
    expect(client.getTaxPeriod.mock.calls[0]!.slice(0, 3)).toEqual(['KMD', '2026-11-01', 'demo']);
    expect(screen.getByRole('heading', { level: 1, name: 'VAT return (KMD) with annex INF' })).toBeInTheDocument();
    expect(screen.getByText('2026-11-01 – 2026-11-30')).toBeInTheDocument();
    expect(screen.getByText('2026-12-20')).toBeInTheDocument();
    expect(screen.getByText('Open')).toBeInTheDocument();
    expect(screen.getByText('Overdue')).toBeInTheDocument();
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Box', 'Description', 'Amount']);
    expect(within(table).getAllByRole('row')).toHaveLength(29);
    expect(rowTexts(rowOf(table, '1'))).toEqual(['1', 'Supplies and transactions taxable at 24%', '3,700.00']);
    expect(rowTexts(rowOf(table, '1¹'))).toEqual(['1¹', 'Supplies and transactions taxable at 20%', '0.00']);
    expect(rowTexts(rowOf(table, '5'))[2]).toBe('609.60');
    expect(rowTexts(rowOf(table, '12'))[2]).toBe('287.40');
    expect(rowTexts(rowOf(table, '13'))[2]).toBe('0.00');
  });

  it('is Estonian in Estonian, amounts with a decimal comma', async () => {
    given();
    renderVat([KMD_NOV], 'et');

    const table = await boxes('Lahtrid');

    expect(screen.getByRole('heading', { level: 1, name: 'Käibedeklaratsioon (KMD) koos lisaga INF' })).toBeInTheDocument();
    expect(screen.getByText('01.11.2026 – 30.11.2026')).toBeInTheDocument();
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Lahter', 'Nimetus', 'Summa']);
    expect(rowTexts(rowOf(table, '1'))).toEqual(['1', '24% määraga maksustatavad toimingud ja tehingud', '3 700,00']);
    expect(screen.getByText('Esitamata')).toBeInTheDocument();
    expect(screen.getByText('Tähtaeg möödas')).toBeInTheDocument();
  });
});

describe('VR53 explain a box down to its documents', () => {
  it('a lines box lists its documents as links to their records with their amounts and the total, without asking the server', async () => {
    const client = given();
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    const amount = screen.getByRole('button', { name: 'Explain Box 1: 3,700.00' });
    await user.click(amount);

    const dialog = await screen.findByRole('dialog', { name: /Box 1/ });
    expect(within(dialog).getAllByRole('link').map((a) => [a.textContent?.trim(), a.getAttribute('href')])).toEqual([
      ['PI-3', '/records/purchase-invoice/PI-3'],
      ['PI-4', '/records/purchase-invoice/PI-4'],
      ['PI-5', '/records/purchase-invoice/PI-5'],
      ['SC-1', '/records/sales-credit-memo/SC-1'],
      ['SI-1', '/records/sales-invoice/SI-1'],
      ['SI-2', '/records/sales-invoice/SI-2'],
      ['SI-3', '/records/sales-invoice/SI-3'],
    ]);
    expect(rowTexts(rowOf(dialog, 'Purchase invoice'))).toEqual(['Purchase invoice', 'PI-3', '200.00']);
    expect(rowTexts(rowOf(dialog, 'Credit memo'))).toEqual(['Credit memo', 'SC-1', '-350.00']);
    expect(rowTexts(rowOf(dialog, 'Total'))).toContain('3,700.00');
    expect(client.explain).not.toHaveBeenCalled();
    expect(client.getTaxPeriod).toHaveBeenCalledTimes(1);

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(amount).toHaveFocus();
  });

  it('a formula box explains by its terms; a lines box without documents is not a button', async () => {
    given();
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('button', { name: 'Explain Box 4: 897.00' }));

    const dialog = await screen.findByRole('dialog', { name: /Box 4/ });
    expect(within(dialog).getByText('Computed from')).toBeInTheDocument();
    expect(rowTexts(rowOf(dialog, 'Box 1 × 0.24'))).toEqual(['Box 1 × 0.24', '3,700.00']);
    expect(rowTexts(rowOf(dialog, 'Box 2 × 0.09'))).toEqual(['Box 2 × 0.09', '100.00']);
    expect(screen.queryByRole('button', { name: /Explain Box 3\.2\.1:/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Explain Box 13: 0.00' })).toBeInTheDocument();
  });

  it('explains in Estonian', async () => {
    given();
    const { user } = renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    await user.click(screen.getByRole('button', { name: 'Selgita – Lahter 1: 3 700,00' }));

    const dialog = await screen.findByRole('dialog', { name: /Lahter 1/ });
    expect(rowTexts(rowOf(dialog, 'Ostuarve'))).toEqual(['Ostuarve', 'PI-3', '200,00']);
    expect(rowTexts(rowOf(dialog, 'Müügiarve'))).toEqual(['Müügiarve', 'SI-1', '350,00']);
    expect(rowTexts(rowOf(dialog, 'Kokku'))).toContain('3 700,00');
  });
});

describe('VR54 the annexes', () => {
  it('INF A lists the rows with document links', async () => {
    given();
    renderVat([KMD_NOV]);

    const table = await screen.findByRole('table', { name: 'KMD INF part A: sales invoices' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Registry code', 'Name', 'Document', 'Date', 'Net', 'Rate', 'Base', 'Tax', 'Codes']);
    const rows = within(table).getAllByRole('row').slice(1).map((r) => rowTexts(r as HTMLTableRowElement));
    expect(rows).toEqual([
      ['10000001', 'Acme OÜ', 'SI-1', '2026-11-05', '350.00', '24', '350.00', '84.00', ''],
      ['10000001', 'Acme OÜ', 'SI-2', '2026-11-12', '1,600.00', '24', '1,500.00', '360.00', '03'],
      ['10000001', 'Acme OÜ', 'SI-2', '2026-11-12', '1,600.00', '9', '100.00', '9.00', '03'],
      ['10000001', 'Acme OÜ', 'SC-1', '2026-11-26', '-350.00', '24', '-350.00', '-84.00', ''],
    ]);
    expect(within(table).getAllByRole('link', { name: 'SC-1' })[0]).toHaveAttribute('href', '/records/sales-credit-memo/SC-1');
    expect(await screen.findByRole('table', { name: 'KMD INF part B: purchase invoices' })).toBeInTheDocument();
  });

  it('VD lists one row per buyer VAT number with the annex columns, each amount explainable', async () => {
    given(VD_NOV_JSON);
    const { user } = renderVat(['/vat-returns/VD/2026-11-01']);

    const table = await screen.findByRole('table', { name: 'Buyers' });

    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual([
      'VAT number',
      'Name',
      'Intra-Community supply of goods',
      'Triangular transactions',
      'Services supplied to taxable persons of other member states',
    ]);
    const row = rowOf(table, 'SE556677889901');
    expect(rowTexts(row)).toEqual(['SE556677889901', 'Nordic Design AB', '1,000.00', '0.00', '300.00']);
    const buttons = within(row).getAllByRole('button');
    expect(buttons.map((b) => b.textContent?.trim())).toEqual(['1,000.00', '300.00']);

    await user.click(buttons[1]!);

    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('link', { name: 'SI-4' })).toHaveAttribute('href', '/records/sales-invoice/SI-4');
    expect(rowTexts(rowOf(dialog, 'Sales invoice'))).toEqual(['Sales invoice', 'SI-4', '300.00']);
  });
});

describe('VR55 download the XML as previewed', () => {
  it('saves the preview file exactly, with its name and media type', async () => {
    given();
    const downloads = captureDownloads();
    try {
      const { user } = renderVat([KMD_NOV]);
      await boxes();

      await user.click(screen.getByRole('button', { name: 'Download XML (preview)' }));

      expect(downloads.saved.map((d) => d.name)).toEqual(['KMD-12345678-2026-11.xml']);
      expect(downloads.saved[0]!.blob.type).toMatch(/^application\/xml/);
      expect(await blobText(downloads.saved[0]!.blob)).toBe(KMD_NOVEMBER_PREVIEW_CONTENT);
    } finally {
      downloads.restore();
    }
  });

  it('is Estonian in Estonian', async () => {
    given();
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    expect(screen.getByRole('button', { name: 'Laadi alla XML (eelvaade)' })).toBeInTheDocument();
  });
});

describe('VR56 file the return: simulate with the preview hash, confirm, execute, read again', () => {
  it('simulates, shows the file and the payable, executes the same payload and shows the filed period', async () => {
    const client = given([KMD_NOV_OPEN_JSON, KMD_NOV_FILED_JSON]);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    client.execute.mockResolvedValue(result({ status: 'committed', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    expect(screen.getByRole('combobox', { name: 'Channel' })).toHaveDisplayValue('By hand');
    await user.click(screen.getByRole('button', { name: 'File return' }));

    expect(client.simulate).toHaveBeenCalledTimes(1);
    expect(client.simulate.mock.calls[0]![0]).toBe('vat.file-return');
    expect(client.simulate.mock.calls[0]![1]).toEqual(expect.objectContaining({ returnCode: 'KMD', periodStart: '2026-11-01', channel: 'manual', expectedHash: KMD_NOVEMBER_PREVIEW_HASH }));
    expect(client.simulate.mock.calls[0]![2]).toBe('demo');
    const dialog = await screen.findByRole('dialog', { name: 'File the VAT return?' });
    expect(within(dialog).getByText('KMD-12345678-2026-11.xml')).toBeInTheDocument();
    expect(within(dialog).getByText('VAT payable')).toBeInTheDocument();
    expect(within(dialog).getByText('287.40', { exact: false })).toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole('button', { name: 'File' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![0]).toBe('vat.file-return');
    expect(client.execute.mock.calls[0]![1]).toEqual(expect.objectContaining({ returnCode: 'KMD', periodStart: '2026-11-01', channel: 'manual', expectedHash: KMD_NOVEMBER_PREVIEW_HASH }));
    await waitFor(() => expect(client.getTaxPeriod).toHaveBeenCalledTimes(2));
    expect(await screen.findByText('Filed')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'File return' })).not.toBeInTheDocument();
  });

  it('files through the electronic channel the person picks', async () => {
    const client = given();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.selectOptions(screen.getByRole('combobox', { name: 'Channel' }), 'emta');
    await user.click(screen.getByRole('button', { name: 'File return' }));

    expect(client.simulate.mock.calls[0]![1]).toEqual(expect.objectContaining({ channel: 'emta', expectedHash: KMD_NOVEMBER_PREVIEW_HASH }));
  });

  it('Cancel executes nothing', async () => {
    const client = given();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('button', { name: 'File return' }));
    const dialog = await screen.findByRole('dialog', { name: 'File the VAT return?' });
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('the dialog is Estonian in Estonian', async () => {
    const client = given();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    expect(screen.getByRole('combobox', { name: 'Esitamise viis' })).toHaveDisplayValue('Käsitsi');
    await user.click(screen.getByRole('button', { name: 'Esita deklaratsioon' }));

    const dialog = await screen.findByRole('dialog', { name: 'Kas esitada deklaratsioon?' });
    expect(within(dialog).getByText('Tasumisele kuuluv käibemaks')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Esita' })).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Loobu' })).toBeInTheDocument();
  });
});

describe('VR57 a refused filing and an unfinished period', () => {
  it('shows the localized refusal and reads the period again', async () => {
    const client = given();
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    client.execute.mockResolvedValue(refused({ code: 'vat.return-changed', message: 'The return differs from the one previewed.', field: 'expectedHash', rule: 'filed-as-previewed' }));
    const { user } = renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    await user.click(screen.getByRole('button', { name: 'Esita deklaratsioon' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Kas esitada deklaratsioon?' })).getByRole('button', { name: 'Esita' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Deklaratsioon erineb eelvaates nähtust.');
    await waitFor(() => expect(client.getTaxPeriod).toHaveBeenCalledTimes(2));
  });

  it('a refused simulation opens no dialog and says why', async () => {
    const client = given();
    client.simulate.mockResolvedValue(refused({ code: 'vat.person-required', message: 'Only a signed-in person can file or amend a tax return.', rule: 'file-by-person' }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('button', { name: 'File return' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Only a signed-in person can file or amend a tax return.');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(client.execute).not.toHaveBeenCalled();
  });

  it('an unfinished period says the return may still change', async () => {
    given(KMD_JAN_UNFINISHED_JSON);
    renderVat(['/vat-returns/KMD/2027-01-01']);
    await boxes();

    expect(screen.getByText('The period has not ended yet; the return may still change.')).toBeInTheDocument();
    expect(screen.queryByText('Overdue')).not.toBeInTheDocument();
  });

  it('a finished period does not', async () => {
    given();
    renderVat([KMD_NOV]);
    await boxes();

    expect(screen.queryByText('The period has not ended yet; the return may still change.')).not.toBeInTheDocument();
  });
});

describe('VR58 what keeps a return from being filed', () => {
  it('shows the format error, disables filing and offers no preview download', async () => {
    given(KMD_NOV_NO_REGISTRATION_JSON);
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    expect(screen.getByRole('alert')).toHaveTextContent('Käibedeklaratsiooni jaoks peab ettevõttel olema registrikood.');
    expect(screen.getByRole('button', { name: 'Esita deklaratsioon' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Laadi alla XML (eelvaade)' })).not.toBeInTheDocument();
    expect(rowTexts(rowOf(screen.getByRole('table', { name: 'Lahtrid' }), '1'))[2]).toBe('3 700,00');
  });

  it('a person who may not file sees no File return', async () => {
    given(KMD_NOV_OPEN_JSON, { notPermitted: ['vat.file-return', 'vat.amend-return'] });
    renderVat([KMD_NOV]);
    await boxes();

    expect(screen.queryByRole('button', { name: 'File return' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Download XML (preview)' })).toBeInTheDocument();
  });
});

describe('VR59 a filed period with a late document', () => {
  it('lists the filing with its file as filed, the late document and the changes, and offers the amendment', async () => {
    const client = given(KMD_NOV_FILED_LATE_JSON);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [] }));
    const downloads = captureDownloads();
    try {
      const { user } = renderVat([KMD_NOV]);
      await boxes();

      const filings = screen.getByRole('table', { name: 'Filings' });
      expect(within(filings).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['No.', 'Kind', 'Channel', 'Status', "Authority's answer", 'File']);
      expect(rowTexts(rowOf(filings, '1')).slice(0, 4)).toEqual(['1', 'Original', 'By hand', 'Filed by hand']);
      await user.click(within(filings).getByRole('button', { name: 'Download KMD-12345678-2026-11.xml' }));
      expect(await blobText(downloads.saved[0]!.blob)).toBe(KMD_NOVEMBER_FILED_CONTENT);

      const late = screen.getByRole('region', { name: 'Documents posted after filing' });
      expect(within(late).getByRole('link', { name: 'SI-7' })).toHaveAttribute('href', '/records/sales-invoice/SI-7');

      const changes = screen.getByRole('table', { name: 'Changes since the last filing' });
      expect(within(changes).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Box', 'Filed', 'Now', 'Change']);
      expect(rowTexts(rowOf(changes, '1'))).toEqual(['1', '3,700.00', '4,200.00', '+500.00']);
      expect(rowTexts(rowOf(changes, '4'))).toEqual(['4', '897.00', '1,017.00', '+120.00']);
      expect(rowTexts(rowOf(changes, '12'))).toEqual(['12', '287.40', '407.40', '+120.00']);
      expect(screen.getByRole('region', { name: 'Changes since the last filing' })).toHaveTextContent('SI-7');

      expect(screen.queryByRole('button', { name: 'File return' })).not.toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: 'File amended return' }));
      expect(client.simulate.mock.calls[0]![0]).toBe('vat.amend-return');
      expect(client.simulate.mock.calls[0]![1]).toEqual(expect.objectContaining({ returnCode: 'KMD', periodStart: '2026-11-01', channel: 'manual', expectedHash: KMD_NOVEMBER_PREVIEW_HASH }));
    } finally {
      downloads.restore();
    }
  });

  it('is Estonian in Estonian', async () => {
    given(KMD_NOV_FILED_LATE_JSON);
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    const filings = screen.getByRole('table', { name: 'Esitamised' });
    expect(rowTexts(rowOf(filings, '1')).slice(0, 4)).toEqual(['1', 'Esialgne', 'Käsitsi', 'Esitatud käsitsi']);
    expect(screen.getByRole('region', { name: 'Pärast esitamist kirjendatud dokumendid' })).toBeInTheDocument();
    expect(screen.getByRole('table', { name: 'Muudatused võrreldes viimase esitamisega' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Esita parandusdeklaratsioon' })).toBeInTheDocument();
  });
});

describe("VR60 the tax authority's answer", () => {
  it('pending: waiting, nothing to file or amend', async () => {
    given(KMD_NOV_PENDING_JSON);
    renderVat([KMD_NOV]);
    await boxes();

    expect(screen.getAllByText("Waiting for the tax authority's answer").length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'File return' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'File amended return' })).not.toBeInTheDocument();
  });

  it('accepted: the status and the reference', async () => {
    given(KMD_NOV_ACCEPTED_JSON);
    renderVat([KMD_NOV]);
    await boxes();

    const row = rowTexts(rowOf(screen.getByRole('table', { name: 'Filings' }), '1'));
    expect(row[3]).toBe('Accepted');
    expect(row[4]).toContain('LOCAL-0123456789ab');
  });

  it('rejected: the status and the problems; the period is open and can be filed again', async () => {
    given(KMD_NOV_REJECTED_JSON);
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    const row = rowTexts(rowOf(screen.getByRole('table', { name: 'Esitamised' }), '1'));
    expect(row[3]).toBe('Tagasi lükatud');
    expect(row[4]).toContain('period-closed');
    expect(screen.getByText('Esitamata')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Esita deklaratsioon' })).toBeEnabled();
  });
});

describe('VR61 reconciliation with the books', () => {
  it('shows each check and the warning of the one that does not reconcile', async () => {
    given(KMD_NOV_STRAY_JSON);
    renderVat([KMD_NOV]);
    await boxes();

    const table = screen.getByRole('table', { name: 'Reconciliation with the books' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Check', 'Declared', 'Booked', 'Ledger']);
    expect(rowTexts(rowOf(table, 'Output VAT (box 4)'))).toEqual(['Output VAT (box 4)', '897.00', '897.00', '947.00']);
    expect(rowTexts(rowOf(table, 'Input VAT (box 5)'))).toEqual(['Input VAT (box 5)', '609.60', '609.60', '609.60']);
    expect(screen.getByText(/The ledger has 947\.00 on the output-vat accounts for this period, but the documents booked 897\.00 \(difference 50\.00\)\./)).toBeInTheDocument();
  });

  it('the warning amounts are formatted for Estonian (decimal comma)', async () => {
    // Review m10: the amounts of a warning are formatted like every other amount.
    given(KMD_NOV_STRAY_JSON);
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    expect(screen.getByText(/Pearaamatus on perioodi kontodel \(output-vat\) 947,00, kuid dokumendid kirjendasid 897,00 \(vahe 50,00\)\./)).toBeInTheDocument();
    expect(screen.queryByText(/947\.00/)).not.toBeInTheDocument();
  });

  it('a reconciled return shows no warning (Estonian captions)', async () => {
    given();
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    const table = screen.getByRole('table', { name: 'Võrdlus raamatupidamisega' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Kontroll', 'Deklareeritud', 'Kirjendatud dokumentidega', 'Pearaamat']);
    expect(rowTexts(rowOf(table, 'Käibemaks (lahter 4)'))).toEqual(['Käibemaks (lahter 4)', '897,00', '897,00', '897,00']);
    expect(screen.queryByText(/Pearaamatus on/)).not.toBeInTheDocument();
  });
});

describe('VR62 a period that needs no return', () => {
  it('says no return is due and offers no filing', async () => {
    given(VD_DEC_NOT_REQUIRED_JSON);
    renderVat(['/vat-returns/VD/2026-12-01']);

    expect(await screen.findByText('Nothing to declare: no return is due for this period.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'File return' })).not.toBeInTheDocument();
  });

  it('in Estonian', async () => {
    given(VD_DEC_NOT_REQUIRED_JSON);
    renderVat(['/vat-returns/VD/2026-12-01'], 'et');

    expect(await screen.findByText('Deklareerida pole midagi: selle perioodi kohta deklaratsiooni esitama ei pea.')).toBeInTheDocument();
  });
});

describe('VR63 an amendment that changes nothing', () => {
  it('the dialog says nothing will be filed and shows no file and no payable', async () => {
    // Review m5 (VR14): the late documents net to nothing; amending only clears them.
    const client = given(KMD_NOV_LATE_NO_CHANGE_JSON);
    client.simulate.mockResolvedValue(
      result({
        status: 'simulated',
        events: [
          {
            type: 'vat.amendment-not-needed',
            data: { returnCode: 'KMD', periodStart: '2026-11-01', documents: [{ kind: 'sales-invoice', no: 'SI-8' }, { kind: 'sales-credit-memo', no: 'SC-2' }] },
          },
        ],
      }),
    );
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('button', { name: 'File amended return' }));

    expect(client.simulate.mock.calls[0]![0]).toBe('vat.amend-return');
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Nothing will be filed: the late documents change no box and no annex row. Confirming clears them from the list.');
    expect(within(dialog).queryByText('KMD-12345678-2026-11.xml')).not.toBeInTheDocument();
    expect(within(dialog).queryByText('VAT payable')).not.toBeInTheDocument();
  });

  it('in Estonian', async () => {
    const client = given(KMD_NOV_LATE_NO_CHANGE_JSON);
    client.simulate.mockResolvedValue(
      result({ status: 'simulated', events: [{ type: 'vat.amendment-not-needed', data: { returnCode: 'KMD', periodStart: '2026-11-01', documents: [] } }] }),
    );
    const { user } = renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    await user.click(screen.getByRole('button', { name: 'Esita parandusdeklaratsioon' }));

    expect(await screen.findByRole('dialog')).toHaveTextContent(
      'Midagi ei esitata: hilinenud dokumendid ei muuda ühtegi lahtrit ega lisa rida. Kinnitamine eemaldab need loetelust.',
    );
  });
});

describe('VR64 a retry after a lost answer', () => {
  it('sends the same command id again, so the server answers the first filing instead of filing twice', async () => {
    // Review m6: the execute's answer never arrived (a network error); the person presses File again.
    const client = given([KMD_NOV_OPEN_JSON, KMD_NOV_FILED_JSON]);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    client.execute.mockRejectedValueOnce(new TypeError('Failed to fetch')).mockResolvedValueOnce(result({ status: 'committed', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('button', { name: 'File return' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'File the VAT return?' })).getByRole('button', { name: 'File' }));
    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(await screen.findByRole('alert')).toBeInTheDocument();

    const open = screen.queryByRole('dialog', { name: 'File the VAT return?' });
    if (open) {
      await user.click(within(open).getByRole('button', { name: 'File' }));
    } else {
      await user.click(await screen.findByRole('button', { name: 'File return' }));
      await user.click(within(await screen.findByRole('dialog', { name: 'File the VAT return?' })).getByRole('button', { name: 'File' }));
    }

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(2));
    const first = client.execute.mock.calls[0]![1].commandId;
    expect(first).toMatch(UUID);
    expect(client.execute.mock.calls[1]![1].commandId).toBe(first);
    expect(client.execute.mock.calls[1]![1]).toEqual(expect.objectContaining({ expectedHash: KMD_NOVEMBER_PREVIEW_HASH }));
  });
});
