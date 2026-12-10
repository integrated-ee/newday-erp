import { screen, waitFor, within } from '@testing-library/react';
import type { AuthUser } from '../auth/auth';
import type { EventSummary } from '../contracts/types';
import type { Session } from '../shell/session';
import { refused, result } from '../test/fixtures';
import {
  F_CONFIRM_KEY,
  F_REGISTRATION_CONFIRM_KEY,
  KMD_NOV_FILED_LATE_IDENTIFIER_MISSING_JSON,
  KMD_NOV_IDENTIFIER_MISSING_JSON,
  KMD_NOV_IDENTIFIER_MISSING_OTHER_KEY_JSON,
  KMD_NOV_OPEN_JSON,
  KMD_NOV_STRAY_JSON,
  KMD_NOVEMBER_PREVIEW_CONTENT,
  KMD_NOVEMBER_PREVIEW_HASH,
} from '../test/vatReturnFixtures';
import { FILER_SCOPES, renderVat, sessionWith, userWith, vatClient } from '../test/vatReturnPages';

// docs/specs/issued-numbers-and-annex-warnings.md IN52-IN55 (#410, decision 12): the VAT period page shows each
// vat.annex-identifier-missing warning's localized text; when a warning has a confirmKey, a checkbox "File without these
// parties in the annex" must be ticked before File return / File amended return, which then simulate and execute with
// confirmedWarnings = every warning's confirmKey. Without such warnings the payload has no confirmedWarnings.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const KMD_NOV = '/vat-returns/KMD/2026-11-01';

const CHECKBOX_EN = 'File without these parties in the annex';
const CHECKBOX_ET = 'Esita ilma nende osapoolteta lisas';

function given(detail: string | string[]) {
  const client = vatClient(detail);
  auth.user = userWith(FILER_SCOPES);
  session.value = sessionWith(client, FILER_SCOPES, []);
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
      confirmedWarnings: [F_CONFIRM_KEY],
    },
  },
];

describe('IN52 the warning and the confirmation', () => {
  it('shows the localized warning, an unticked checkbox and a disabled File return', async () => {
    const client = given(KMD_NOV_IDENTIFIER_MISSING_JSON);
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    // Amended by command-warnings.md CW58 (#324): the text names the party by number; the page shows the name from
    // preview.warningParties in bold before it.
    const text = screen.getByText('A party (C-0006) reaches the INF-A threshold with 7,378.00, but has no registration number the annex can list, so its documents SI-7, SI-8 are left out.', { exact: false });
    expect(text).toBeInTheDocument();
    const name = screen.getByText('Foxtrot Net OÜ');
    expect(name.closest('strong, b'), 'the name is bold (strong)').not.toBeNull();
    expect(name.compareDocumentPosition(text) & Node.DOCUMENT_POSITION_FOLLOWING, 'the name comes before the text').toBeTruthy();
    const checkbox = screen.getByRole('checkbox', { name: CHECKBOX_EN });
    expect(checkbox).not.toBeChecked();
    const file = screen.getByRole('button', { name: 'File return' });
    expect(file).toBeDisabled();

    await user.click(file);
    expect(client.simulate).not.toHaveBeenCalled();
  });

  it('the amount is formatted (7,378.00), never the raw server number', async () => {
    given(KMD_NOV_IDENTIFIER_MISSING_JSON);
    renderVat([KMD_NOV]);
    await boxes();

    expect(screen.queryByText(/7378\.00/)).not.toBeInTheDocument();
  });
});

describe('IN53 tick, simulate and execute with the confirm keys and the preview hash', () => {
  it('sends confirmedWarnings with every key in both simulate and execute', async () => {
    const client = given([KMD_NOV_IDENTIFIER_MISSING_JSON, KMD_NOV_OPEN_JSON]);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    client.execute.mockResolvedValue(result({ status: 'committed', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('checkbox', { name: CHECKBOX_EN }));
    const file = screen.getByRole('button', { name: 'File return' });
    expect(file).toBeEnabled();
    await user.click(file);

    expect(client.simulate).toHaveBeenCalledTimes(1);
    expect(client.simulate.mock.calls[0]![0]).toBe('vat.file-return');
    expect(client.simulate.mock.calls[0]![1]).toEqual(
      expect.objectContaining({ returnCode: 'KMD', periodStart: '2026-11-01', expectedHash: KMD_NOVEMBER_PREVIEW_HASH, confirmedWarnings: [F_CONFIRM_KEY] }),
    );
    const dialog = await screen.findByRole('dialog', { name: 'File the VAT return?' });
    await user.click(within(dialog).getByRole('button', { name: 'File' }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    expect(client.execute.mock.calls[0]![0]).toBe('vat.file-return');
    expect(client.execute.mock.calls[0]![1]).toEqual(expect.objectContaining({ expectedHash: KMD_NOVEMBER_PREVIEW_HASH, confirmedWarnings: [F_CONFIRM_KEY] }));
  });

  it('unticking disables File return again', async () => {
    given(KMD_NOV_IDENTIFIER_MISSING_JSON);
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    const checkbox = screen.getByRole('checkbox', { name: CHECKBOX_EN });
    await user.click(checkbox);
    await user.click(checkbox);

    expect(screen.getByRole('button', { name: 'File return' })).toBeDisabled();
  });

  it('the amendment needs the same confirmation and sends the keys with vat.amend-return', async () => {
    const client = given(KMD_NOV_FILED_LATE_IDENTIFIER_MISSING_JSON);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: [] }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    const amend = screen.getByRole('button', { name: 'File amended return' });
    expect(amend).toBeDisabled();
    await user.click(screen.getByRole('checkbox', { name: CHECKBOX_EN }));
    expect(amend).toBeEnabled();
    await user.click(amend);

    expect(client.simulate.mock.calls[0]![0]).toBe('vat.amend-return');
    expect(client.simulate.mock.calls[0]![1]).toEqual(expect.objectContaining({ confirmedWarnings: [F_CONFIRM_KEY] }));
  });
});

describe('IN54 in Estonian', () => {
  it('shows the Estonian text with the amount formatted for Estonian and the Estonian checkbox', async () => {
    given(KMD_NOV_IDENTIFIER_MISSING_JSON);
    renderVat([KMD_NOV], 'et');
    await boxes('Lahtrid');

    expect(
      screen.getByText(
        /Osapool \(C-0006\) ületab lisa INF-A piirmäära \(7\s378,00\), kuid tal pole registrikoodi, mida lisas näidata, seega jäävad tema dokumendid SI-7, SI-8 lisast välja\./,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Foxtrot Net OÜ').closest('strong, b'), 'CW58: the name in bold before the text').not.toBeNull();
    expect(screen.getByRole('checkbox', { name: CHECKBOX_ET })).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Esita deklaratsioon' })).toBeDisabled();
  });
});

describe('IN55 without such a warning', () => {
  it("VR10's detail: no checkbox, and the payload has no confirmedWarnings", async () => {
    const client = given(KMD_NOV_OPEN_JSON);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    expect(screen.queryByRole('checkbox', { name: CHECKBOX_EN })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'File return' }));

    expect(client.simulate).toHaveBeenCalledTimes(1);
    expect(client.simulate.mock.calls[0]![1]).not.toHaveProperty('confirmedWarnings');
  });

  it('a reconciliation warning (no confirmKey) never asks for the confirmation', async () => {
    given(KMD_NOV_STRAY_JSON);
    renderVat([KMD_NOV]);
    await boxes();

    expect(screen.queryByRole('checkbox', { name: CHECKBOX_EN })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'File return' })).toBeEnabled();
  });
});

describe('IN56 a reread with other confirm keys asks again (#409 review m1)', () => {
  it('after a refused filing the period is read again with a different key: the checkbox is unticked and File return disabled', async () => {
    const client = given([KMD_NOV_IDENTIFIER_MISSING_JSON, KMD_NOV_IDENTIFIER_MISSING_OTHER_KEY_JSON]);
    client.simulate.mockResolvedValue(result({ status: 'simulated', events: FILED_EVENTS }));
    client.execute.mockResolvedValue(refused({ code: 'vat.return-changed', message: 'The return differs from the one previewed.', field: 'expectedHash', rule: 'filed-as-previewed' }));
    const { user } = renderVat([KMD_NOV]);
    await boxes();

    await user.click(screen.getByRole('checkbox', { name: CHECKBOX_EN }));
    await user.click(screen.getByRole('button', { name: 'File return' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'File the VAT return?' })).getByRole('button', { name: 'File' }));
    await waitFor(() => expect(client.getTaxPeriod).toHaveBeenCalledTimes(2));

    await waitFor(() => expect(screen.getByRole('checkbox', { name: CHECKBOX_EN })).not.toBeChecked());
    expect(screen.getByRole('button', { name: 'File return' })).toBeDisabled();

    // Ticked again, it confirms the new key only.
    await user.click(screen.getByRole('checkbox', { name: CHECKBOX_EN }));
    await user.click(screen.getByRole('button', { name: 'File return' }));
    expect(client.simulate.mock.calls.at(-1)![1]).toEqual(expect.objectContaining({ confirmedWarnings: [F_REGISTRATION_CONFIRM_KEY] }));
  });
});
