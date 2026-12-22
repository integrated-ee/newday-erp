import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { AR40, AR_FILE_NAME, AR_ON, arFile, arGivens, arLatePosting, arNextFiling, arUnmapped, type ArWorld } from '../test/annualReportFixtures';
import { annualReportClient, FILER_SCOPES, NOT_DOWNLOADED, renderAnnualReport, sessionWith, UPLOADED } from '../test/annualReportPages';
import { blobText, captureDownloads, rowOf, rowTexts, userWith } from '../test/vatReturnPages';

// docs/specs/annual-report.md section 7 (#89): what the page does beyond the scenarios' main flow: the files as filed
// (AR71), a command without an answer, and figures that are not numbers.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(world: ArWorld) {
  const client = annualReportClient(world);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client);
  return client;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(new Date('2027-03-15T10:00:00Z'));
});

afterEach(() => vi.useRealTimers());

describe('AR71 the filings', () => {
  it('lists each filing with its date and hash, and saves the file of the filing, not the current one', async () => {
    const world = arGivens();
    const first = arNextFiling(world, AR_ON)!;
    world.filings.push(first);
    arLatePosting(world);
    const client = given(world);
    client.getRecord.mockResolvedValue({
      id: 'T-AR:2026-01-01',
      entity: 'annual-report-year',
      stream: 'annual-report.year/demo:T-AR:2026-01-01',
      version: 1,
      values: { filings: [{ filingNo: '1', on: AR_ON, version: '2020-01-01', file: { fileName: first.fileName, mediaType: first.mediaType, content: first.content, sha256: first.sha256 } }] },
    });
    const downloads = captureDownloads();
    try {
      const { user } = renderAnnualReport();
      const table = await screen.findByRole('table', { name: 'Filings' });
      expect(rowTexts(rowOf(table, '1')).slice(0, 3)).toEqual(['1', '2027-03-15', first.sha256]);

      await user.click(within(table).getByRole('button', { name: 'Download the file of filing 1' }));

      await waitFor(() => expect(downloads.saved).toHaveLength(1));
      expect(client.getRecord.mock.calls).toEqual([['annual-report-year', 'T-AR:2026-01-01', 'demo']]);
      expect(downloads.saved[0]!.name).toBe(AR_FILE_NAME);
      expect(await blobText(downloads.saved[0]!.blob)).toBe(first.content);
      expect(first.content).not.toBe(arFile(world)!.content);
    } finally {
      downloads.restore();
    }
  });
});

describe('no answer', () => {
  it('a filing without an answer keeps the dialog and sends the same command again', async () => {
    const world = arGivens();
    const client = given(world);
    client.execute.mockRejectedValueOnce(new Error('network'));
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('button', { name: 'Record filing' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
    expect(await within(dialog).findByText(NOT_DOWNLOADED)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('checkbox', { name: UPLOADED }));

    await user.click(within(dialog).getByRole('button', { name: 'Record' }));
    expect(await within(dialog).findByText(/Sending again is safe/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));

    expect(await screen.findByText('Filing 1 is recorded.')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(2);
    expect(client.execute.mock.calls[1]).toEqual(client.execute.mock.calls[0]);
  });

  it('a filing that was recorded without an answer is listed when the dialog is closed', async () => {
    const world = arGivens();
    const client = given(world);
    client.execute.mockImplementationOnce(async () => {
      world.filings.push(arNextFiling(world, AR_ON)!);
      throw new Error('network');
    });
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('button', { name: 'Record filing' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record the filing?' });
    expect(await within(dialog).findByText(NOT_DOWNLOADED)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('checkbox', { name: UPLOADED }));
    await user.click(within(dialog).getByRole('button', { name: 'Record' }));
    await within(dialog).findByText(/Sending again is safe/);

    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));

    expect(rowTexts(rowOf(await screen.findByRole('table', { name: 'Filings' }), '1'))[0]).toBe('1');
  });

  it('comparatives without an answer are sent again with the same command id', async () => {
    const client = given(arGivens());
    client.execute.mockRejectedValueOnce(new Error('network'));
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('tab', { name: 'Comparatives' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Cash' }), { target: { value: '900' } });

    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));
    expect(await screen.findByText(/Sending again is safe/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));

    expect(await screen.findByText('The comparatives are saved.')).toBeInTheDocument();
    expect(client.execute.mock.calls.map((c) => c[1])).toEqual([client.execute.mock.calls[0]![1], client.execute.mock.calls[0]![1]]);
  });
});

describe('the comparatives as typed', () => {
  async function openComparatives(world: ArWorld) {
    const client = given(world);
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('tab', { name: 'Comparatives' }));
    return { client, user };
  }

  it('text that is not one number is refused at the field and nothing is sent', async () => {
    const { client, user } = await openComparatives(arGivens());
    const cash = screen.getByRole('textbox', { name: 'Cash' });
    fireEvent.change(cash, { target: { value: '1,500' } });

    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));

    expect(cash).toHaveFocus();
    expect(cash).toHaveAccessibleDescription(/Did you mean 1\.5 or 1500\?/);
    expect(client.simulate).not.toHaveBeenCalled();
  });

  it('clearing every amount removes the entered figures', async () => {
    const world = arGivens();
    world.comparatives = { priorStart: '2025-01-01', amounts: AR40 };
    const { client, user } = await openComparatives(world);
    for (const input of within(screen.getByRole('tabpanel', { name: 'Comparatives' })).getAllByRole('textbox')) fireEvent.change(input, { target: { value: '' } });

    await user.click(screen.getByRole('button', { name: 'Save comparatives' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![1]).toMatchObject({ amounts: [] });
    expect(world.comparatives).toBeNull();
  });
});

describe('the mapping', () => {
  it("an account on its default line has no 'No line' to choose, since only a company's row can be removed", async () => {
    const world = arUnmapped();
    world.mapping = { '2950': 'CAPITAL' };
    given(world);
    const { user } = renderAnnualReport();
    await screen.findByRole('table', { name: 'Balance sheet' });
    await user.click(screen.getByRole('tab', { name: 'Mapping' }));

    const offersNoLine = async (account: string) => within(await screen.findByRole('combobox', { name: `Line of account ${account}` })).queryByRole('option', { name: 'No line' }) !== null;

    expect([await offersNoLine('1000'), await offersNoLine('1700'), await offersNoLine('2950')]).toEqual([false, true, true]);
  });
});
