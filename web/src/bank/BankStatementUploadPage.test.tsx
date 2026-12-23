import { screen, waitFor, within } from '@testing-library/react';
import { type BankClient, type StatementUpload, StatementUploadError } from '../api/bank';
import { renderIn } from '../test/render';
import { givenScrolling, givenSizes, stopScrolling } from '../test/scrolling';
import { BankStatementUploadPage } from './BankStatementUploadPage';

// docs/specs/bank-web.md §6 (BW64-BW69, #370): the upload page. Picking a camt.053 file sends it once as a simulation
// (POST /bank/statements?simulate=true) and shows, per statement, what it would import: its period, balances and lines
// with their proposals, or why it would not. Import sends the same file for real; Discard sends nothing. Exact amounts,
// both languages.

const hash = (c: string) => `sha256:${c.repeat(64)}`;

const simulated: StatementUpload = {
  contentHash: hash('a'),
  format: 'camt.053',
  simulated: true,
  statements: [
    {
      statementId: 'LHV-UP-1',
      iban: 'EE367700771000000001',
      bankAccount: 'LHV',
      commandId: null,
      committed: false,
      errors: [],
      contentHash: hash('b'),
      preview: {
        fromDate: '2026-11-05',
        toDate: '2026-11-05',
        currency: 'EUR',
        openingBalance: '100.00',
        closingBalance: '97.50',
        lines: [
          { line: 1, bookingDate: '2026-11-05', amount: '-2.50', bankReference: 'F1', counterpartyName: null, reference: null, remittanceText: 'Teenustasu', duplicateOf: null, proposal: null, proposalPartyName: null },
          {
            line: 2,
            bookingDate: '2026-11-05',
            amount: '434.00',
            bankReference: 'F2',
            counterpartyName: 'Acme OÜ',
            reference: '13',
            remittanceText: null,
            duplicateOf: null,
            proposal: { kind: 'recordReceived', rule: 'reference', party: { kind: 'customer', id: 'c-1' }, paymentNo: null, applications: [{ documentNo: 'SI-1', amount: '434.00' }] },
            proposalPartyName: 'Acme OÜ',
          },
        ],
      },
    },
    {
      statementId: 'UNKNOWN-1',
      iban: 'EE231010220000000001',
      bankAccount: null,
      commandId: null,
      committed: false,
      errors: [{ code: 'bank-account.not-found', message: 'No bank account of the company has the IBAN EE231010220000000001.', field: 'iban', rule: 'bank-account-exists' }],
      contentHash: hash('c'),
      preview: null,
    },
  ],
};

const imported: StatementUpload = {
  ...simulated,
  simulated: false,
  statements: [
    { ...simulated.statements[0]!, commandId: '0193f000-0000-7000-8000-000000000001', committed: true, preview: null },
    { ...simulated.statements[1]!, preview: null },
  ],
};

function bankClient(answers: Array<StatementUpload | Error>) {
  const queue = [...answers];
  const uploadBankStatement = vi.fn<BankClient['uploadBankStatement']>(async () => {
    const next = queue.shift();
    if (!next) throw new Error('unexpected upload');
    if (next instanceof Error) throw next;
    return next;
  });
  return { uploadBankStatement } satisfies BankClient;
}

const statementFile = () => new File(['<Document/>'], 'statement.xml', { type: 'application/xml' });

function render(client: BankClient, locale: 'en' | 'et' = 'en') {
  const onOpenRecord = vi.fn();
  const utils = renderIn(<BankStatementUploadPage client={client} companyId="co-1" onOpenRecord={onOpenRecord} />, locale);
  return { ...utils, onOpenRecord };
}

describe('BankStatementUploadPage: preview (BW64, BW69)', () => {
  it('picking the file sends it once as a simulation and shows each statement, its balances and lines with proposals', async () => {
    // [SCENARIO] BW64
    const client = bankClient([simulated]);
    const { user } = render(client);

    expect(screen.getByRole('heading', { level: 1, name: 'Upload bank statement' })).toBeInTheDocument();
    await user.upload(screen.getByLabelText('Statement file (camt.053)'), statementFile());

    const lhv = await screen.findByRole('region', { name: 'LHV LHV-UP-1' });
    expect(client.uploadBankStatement).toHaveBeenCalledTimes(1);
    const [sentFile, fileName, companyId, options] = client.uploadBankStatement.mock.calls[0]!;
    expect((sentFile as File).name).toBe('statement.xml');
    expect([fileName, companyId, options]).toEqual(['statement.xml', 'co-1', { simulate: true }]);

    // [SCENARIO] BW69: exact amounts as the server sent them.
    expect(within(lhv).getByText(/100\.00/)).toBeInTheDocument();
    expect(within(lhv).getByText(/97\.50/)).toBeInTheDocument();
    const rows = within(within(lhv).getByRole('table')).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    expect(rows[0]).toHaveTextContent('-2.50');
    expect(rows[0]).toHaveTextContent('Teenustasu');
    expect(rows[1]).toHaveTextContent('434.00');
    expect(rows[1]).toHaveTextContent('Acme OÜ');
    expect(rows[1]).toHaveTextContent('SI-1');
  });

  it('a statement that would not import shows why, under its IBAN when it has no bank account', async () => {
    const { user } = render(bankClient([simulated]));

    await user.upload(screen.getByLabelText('Statement file (camt.053)'), statementFile());

    const unknown = await screen.findByRole('region', { name: 'EE231010220000000001 UNKNOWN-1' });
    expect(within(unknown).getByText(/No bank account of the company has the IBAN EE231010220000000001/)).toBeInTheDocument();
    expect(within(unknown).queryByRole('table')).not.toBeInTheDocument();
  });
});

describe('BankStatementUploadPage: import and discard (BW65-BW67)', () => {
  it('Import sends the same file for real and links each imported statement to its record', async () => {
    // [SCENARIO] BW65
    const client = bankClient([simulated, imported]);
    const { user, onOpenRecord } = render(client);
    await user.upload(screen.getByLabelText('Statement file (camt.053)'), statementFile());
    await screen.findByRole('region', { name: 'LHV LHV-UP-1' });

    await user.click(screen.getByRole('button', { name: 'Import' }));

    await waitFor(() => expect(client.uploadBankStatement).toHaveBeenCalledTimes(2));
    const [first] = client.uploadBankStatement.mock.calls[0]!;
    const [again, , , options] = client.uploadBankStatement.mock.calls[1]!;
    expect(again).toBe(first);
    expect(options).toEqual({ simulate: false });
    const lhv = await screen.findByRole('region', { name: 'LHV LHV-UP-1' });
    expect(within(lhv).getByText('Imported')).toBeInTheDocument();
    const link = within(lhv).getByRole('link', { name: /LHV-UP-1/ });
    expect(link).toHaveAttribute('href', '/records/bank-statement/LHV%3ALHV-UP-1');
    await user.click(link);
    expect(onOpenRecord).toHaveBeenCalledWith('bank-statement', 'LHV:LHV-UP-1');
    expect(within(screen.getByRole('region', { name: 'EE231010220000000001 UNKNOWN-1' })).getByText(/No bank account/)).toBeInTheDocument();
  });

  it('Discard sends nothing and empties the page', async () => {
    // [SCENARIO] BW66
    const client = bankClient([simulated]);
    const { user } = render(client);
    await user.upload(screen.getByLabelText('Statement file (camt.053)'), statementFile());
    await screen.findByRole('region', { name: 'LHV LHV-UP-1' });

    await user.click(screen.getByRole('button', { name: 'Discard' }));

    expect(client.uploadBankStatement).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('region', { name: 'LHV LHV-UP-1' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Import' })).not.toBeInTheDocument();
  });

  it('Import is disabled when no statement of the file would import', async () => {
    // [SCENARIO] BW67
    const nothing: StatementUpload = { ...simulated, statements: [simulated.statements[1]!] };
    const { user } = render(bankClient([nothing]));

    await user.upload(screen.getByLabelText('Statement file (camt.053)'), statementFile());

    await screen.findByRole('region', { name: 'EE231010220000000001 UNKNOWN-1' });
    expect(screen.getByRole('button', { name: 'Import' })).toBeDisabled();
  });
});

describe('BankStatementUploadPage: an unreadable file (BW68)', () => {
  it('shows the server\'s reason and offers no import', async () => {
    // [SCENARIO] BW68
    const refusal = new StatementUploadError('Upload refused.', 400, [{ code: 'bank-file.unreadable', message: 'camt.053: the file is not XML.', field: 'file', rule: 'bank-file-readable' }]);
    const { user } = render(bankClient([refusal]));

    await user.upload(screen.getByLabelText('Statement file (camt.053)'), new File(['%PDF'], 'invoice.pdf', { type: 'application/pdf' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('camt.053: the file is not XML.');
    expect(screen.queryByRole('button', { name: 'Import' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });
});

describe('BankStatementUploadPage in Estonian', () => {
  it('labels the page, the file, the buttons and the result in Estonian and writes amounts with a decimal comma', async () => {
    const client = bankClient([simulated, imported]);
    const { user } = render(client, 'et');

    expect(screen.getByRole('heading', { level: 1, name: 'Laadi üles pangaväljavõte' })).toBeInTheDocument();
    await user.upload(screen.getByLabelText('Väljavõtte fail (camt.053)'), statementFile());
    const lhv = await screen.findByRole('region', { name: 'LHV LHV-UP-1' });
    expect(within(lhv).getByText(/97,50/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Loobu' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Impordi' }));

    expect(await within(await screen.findByRole('region', { name: 'LHV LHV-UP-1' })).findByText('Imporditud')).toBeInTheDocument();
  });
});

it.each([
  ['en', 'Statement file (camt.053)', 'Statement lines'],
  ['et', 'Väljavõtte fail (camt.053)', 'Väljavõtte read'],
] as const)('#955 the lines of a statement, wider than a phone, are a Tab stop with a name (%s)', async (locale, file, name) => {
  givenScrolling();
  givenSizes({ content: 900, box: 300 });
  try {
    const { user } = render(bankClient([simulated]), locale);
    await user.upload(screen.getByLabelText(file), statementFile());

    const lines = await screen.findByRole('region', { name });

    expect(lines).toHaveAttribute('tabindex', '0');
    expect(within(lines).getByText('Teenustasu')).toBeInTheDocument();
  } finally {
    stopScrolling();
    vi.restoreAllMocks();
  }
});
