import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import type { ReactElement } from 'react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { BankClient, StatementUpload } from '../api/bank';
import type { Principal } from '../api/client';
import type { RecordData, RecordMeta } from '../contracts/types';
import { PrincipalProvider, type PrincipalResolver } from '../records/principals';
import { RecordView } from '../records/RecordView';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from '../views/GridViewRenderer';
import type { ViewDefinition } from '../views/viewDefinition';
import { BankStatementUploadPage } from './BankStatementUploadPage';

// docs/specs/bank-entry-rules.md *Reads and web*, the Labels table, BER70, BER71, BER16's web half and erratum BERE4
// (#549). The server sends `proposedBy` as one of three texts: "Built-in rule", "External: {source}", or the bound
// provider's title (its raw name when uninstalled). The web translates the two fixed texts with the Labels table
// (et: "Sisseehitatud reegel", "Väline: {source}") and shows a provider's title as it is. `proposedByActor` is an actor
// id that the web names through GET /principals/{id}, or shows as the id when the directory has no name for it.
// `proposalExternalRef` is plain text. The screens run on the real generated metadata (contracts/ui-metadata.json).

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function recordMeta(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}`);
  return r;
}

function queryMeta(name: string) {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}

const acmeReconId = '0d000000-0000-4000-8000-0000000000d1';
const acmeRecon: Principal = { id: acmeReconId, kind: 'plugin', name: 'acme-recon', email: null, onBehalfOf: null };

/** An X1 bank entry record with the given proposal markers (BER10 / BER40 / BER71). */
function entry(values: Record<string, unknown>): RecordData {
  return {
    id: 'x1',
    entity: 'bank-entry',
    stream: 'bank.entry/co-1:x1',
    version: 2,
    values: {
      title: 'LHV-2026-11-003 / 1',
      status: 'proposed',
      bookingDate: '2026-11-25',
      amount: '124.00',
      currency: 'EUR',
      bankReference: 'X1',
      proposalKind: 'record-received',
      proposalParty: null,
      proposalPaymentNo: null,
      proposalApplications: [{ documentNo: 'SI-2', amount: '124.00' }],
      proposedBy: null,
      proposalExternalRef: null,
      proposedByActor: null,
      ...values,
    },
  };
}

function withDirectory(ui: ReactElement, ...principals: Principal[]): ReactElement {
  const directory: PrincipalResolver = async (id) => principals.find((p) => p.id === id) ?? null;
  return <PrincipalProvider resolve={directory}>{ui}</PrincipalProvider>;
}

function renderEntry(data: RecordData, locale: 'en' | 'et' = 'en', ...principals: Principal[]) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(data);
  client.getPrincipal.mockImplementation(async (id: string) => principals.find((p) => p.id === id) ?? null);
  const utils = renderIn(
    withDirectory(
      <RecordView
        meta={recordMeta('bank-entry')}
        id={data.id}
        client={client}
        companyId="co-1"
        records={catalog.records ?? []}
        queries={catalog.queries}
        commands={catalog.commands}
        currency="EUR"
        commandLabel={(c) => c}
        onAction={vi.fn()}
        onOpenRecord={vi.fn()}
        today="2026-11-30"
      />,
      ...principals,
    ),
    locale,
  );
  return { ...utils, client };
}

/** The element showing a field's value: the nearest container of its label that also holds the value. */
async function fieldValue(label: string, value: string | RegExp) {
  const labelEl = await screen.findByText(label, { selector: 'dt, th, label, span, div' });
  let container: HTMLElement | null = labelEl.parentElement;
  while (container && !within(container).queryByText(value)) container = container.parentElement;
  expect(container, `the field "${label}" must show ${String(value)}`).not.toBeNull();
  return within(container!).getByText(value);
}

describe('bank-entry record: proposedBy (BER70, BER71)', () => {
  it.each([
    ['en', 'Proposed by', 'Built-in rule'],
    ['et', 'Pakkuja', 'Sisseehitatud reegel'],
  ] as const)('BER71: an unbound import shows the built-in rule, translated (%s)', async (locale, label, text) => {
    // [SCENARIO] BER71: S1 imported unbound; L1's record.
    renderEntry(entry({ proposedBy: 'Built-in rule', proposalRule: 'reference' }), locale);

    await fieldValue(label, text);
    if (locale === 'et') expect(screen.queryByText('Built-in rule')).not.toBeInTheDocument();
  });

  it.each([
    ['en', 'Proposed by'],
    ['et', 'Pakkuja'],
  ] as const)("BER70: a bound provider's title is shown as it is, in every language (%s)", async (locale, label) => {
    // [SCENARIO] BER70: BER10's X1, proposed by toy.hint ("Toy hint").
    renderEntry(entry({ proposedBy: 'Toy hint', proposalRule: 'custom' }), locale);

    await fieldValue(label, 'Toy hint');
  });

  it.each([
    ['en', 'Proposed by', 'External: acme-recon', 'Saved by', 'External reference'],
    ['et', 'Pakkuja', 'Väline: acme-recon', 'Salvestaja', 'Väline viide'],
  ] as const)(
    'BER70: an outside proposal shows its translated source, the saver by name and the external reference as plain text (%s)',
    async (locale, proposedBy, external, savedBy, externalRef) => {
      // [SCENARIO] BER70: BER40's X1, proposed by acme-recon with RUN-77.
      renderEntry(
        entry({ proposedBy: 'External: acme-recon', proposalRule: 'external', proposalExternalRef: 'RUN-77', proposedByActor: acmeReconId }),
        locale,
        acmeRecon,
      );

      await fieldValue(proposedBy, external);
      const ref = await fieldValue(externalRef, 'RUN-77');
      expect(ref.closest('a'), 'the external reference is plain text, never a link').toBeNull();
      await waitFor(async () => {
        await fieldValue(savedBy, /acme-recon/);
      });
      expect(screen.queryByText(acmeReconId), 'the saver is named, not shown as the raw id').not.toBeInTheDocument();
      expect(document.body.innerHTML).not.toContain(acmeReconId);
      if (locale === 'et') expect(screen.queryByText('External: acme-recon')).not.toBeInTheDocument();
    },
  );

  it('the saver is shown by its id when the directory has no name for it', async () => {
    // Reads and web: "or its id when the directory has no name for it".
    renderEntry(entry({ proposedBy: 'External: acme-recon', proposalRule: 'external', proposedByActor: acmeReconId }), 'en');

    await waitFor(async () => {
      await fieldValue('Saved by', new RegExp(acmeReconId));
    });
  });

  it('only the fixed texts are translated: a provider titled like neither is not rewritten in Estonian', async () => {
    // Labels table: the provider's title "as-is"; "External:" is translated only as the prefix of the fixed text.
    renderEntry(entry({ proposedBy: 'Externally reconciled', proposalRule: 'custom' }), 'et');

    await fieldValue('Pakkuja', 'Externally reconciled');
  });
});

// ==== bank-proposal.list (BER70's grid) ====================================================================================

const proposalView: ViewDefinition = {
  id: 'bank-entry.proposals',
  version: 1,
  kind: 'grid',
  title: { en: 'Match proposals', et: 'Sobitamise ettepanekud' },
  query: 'bank-proposal.list',
  columns: [{ field: 'bookingDate' }, { field: 'amount' }, { field: 'rule' }, { field: 'kind' }, { field: 'proposedBy' }],
  filters: [{ field: 'rule' }, { field: 'bookingDate' }],
};

const proposalRows = [
  { id: 'x1', bookingDate: '2026-11-25', bankAccount: 'LHV', amount: '124.00', currency: 'EUR', counterpartyName: null, rule: 'external', kind: 'record-received', partyName: 'Acme OÜ', paymentNo: null, applications: 'SI-2 124.00', proposedBy: 'External: acme-recon' },
  { id: 'l1', bookingDate: '2026-11-10', bankAccount: 'LHV', amount: '434.00', currency: 'EUR', counterpartyName: 'Acme OÜ', rule: 'reference', kind: 'record-received', partyName: 'Acme OÜ', paymentNo: null, applications: 'SI-1 434.00', proposedBy: 'Built-in rule' },
  { id: 'x2', bookingDate: '2026-11-25', bankAccount: 'LHV', amount: '124.00', currency: 'EUR', counterpartyName: null, rule: 'custom', kind: 'record-received', partyName: 'Acme OÜ', paymentNo: null, applications: 'SI-2 124.00', proposedBy: 'Toy hint' },
];

function renderGrid(locale: 'en' | 'et') {
  const client = fakeClient();
  client.queryPage.mockImplementation(async () => ({ rows: proposalRows, nextAfter: null }));
  return renderIn(
    <GridViewRenderer query={queryMeta('bank-proposal.list')} view={proposalView} client={client} companyId="co-1" currency="EUR" onOpen={vi.fn()} />,
    locale,
  );
}

describe('bank-proposal.list: the Proposed by column and the rule filter (BER70)', () => {
  it.each([
    ['en', 'Proposed by', ['External: acme-recon', 'Built-in rule', 'Toy hint'], 'Rule', ['Other rule', 'External matcher']],
    ['et', 'Pakkuja', ['Väline: acme-recon', 'Sisseehitatud reegel', 'Toy hint'], 'Reegel', ['Muu reegel', 'Väline sobitaja']],
  ] as const)('labels the column, translates the fixed texts per row and offers the new rule options (%s)', async (locale, header, cells, ruleFilter, options) => {
    // [SCENARIO] BER70
    renderGrid(locale);

    expect(await screen.findByRole('columnheader', { name: header })).toBeInTheDocument();
    const rows = (await screen.findAllByRole('row')).slice(1);
    expect(rows).toHaveLength(3);
    cells.forEach((text, i) => expect(rows[i]).toHaveTextContent(text));
    const filter = screen.getByRole('combobox', { name: ruleFilter });
    const offered = within(filter).getAllByRole('option').map((o) => o.textContent);
    for (const option of options) expect(offered).toContain(option);
  });
});

// ==== the upload preview (BER16's web half) ==============================================================================

const hash = (c: string) => `sha256:${c.repeat(64)}`;

/** BER16: S3 simulated under toy.hint, and S1's L1 under the built-in rule. `proposedBy` is per line, as on the record. */
const preview = {
  contentHash: hash('a'),
  format: 'camt.053',
  simulated: true,
  statements: [
    {
      statementId: 'LHV-2026-11-003',
      iban: 'EE367700771000000001',
      bankAccount: 'LHV',
      commandId: null,
      committed: false,
      errors: [],
      contentHash: hash('b'),
      preview: {
        fromDate: '2026-11-25',
        toDate: '2026-11-25',
        currency: 'EUR',
        openingBalance: '555.50',
        closingBalance: '679.50',
        lines: [
          {
            line: 1,
            bookingDate: '2026-11-25',
            amount: '124.00',
            bankReference: 'X1',
            counterpartyName: null,
            reference: null,
            remittanceText: null,
            duplicateOf: null,
            proposal: { kind: 'recordReceived', rule: 'custom', party: { kind: 'customer', id: 'c-1' }, paymentNo: null, applications: [{ documentNo: 'SI-2', amount: '124.00' }], provider: 'toy.hint', source: null, externalRef: null },
            proposalPartyName: 'Acme OÜ',
            proposedBy: 'Toy hint',
          },
          {
            line: 2,
            bookingDate: '2026-11-25',
            amount: '434.00',
            bankReference: 'A1',
            counterpartyName: 'Acme OÜ',
            reference: '13',
            remittanceText: null,
            duplicateOf: null,
            proposal: { kind: 'recordReceived', rule: 'reference', party: { kind: 'customer', id: 'c-1' }, paymentNo: null, applications: [{ documentNo: 'SI-1', amount: '434.00' }], provider: null, source: null, externalRef: null },
            proposalPartyName: 'Acme OÜ',
            proposedBy: 'Built-in rule',
          },
          { line: 3, bookingDate: '2026-11-25', amount: '-2.50', bankReference: 'A4', counterpartyName: null, reference: null, remittanceText: 'Teenustasu', duplicateOf: null, proposal: null, proposalPartyName: null, proposedBy: null },
        ],
      },
    },
  ],
} as unknown as StatementUpload;

describe('BankStatementUploadPage: proposedBy per line (BER16)', () => {
  it.each([
    ['en', 'Toy hint', 'Built-in rule'],
    ['et', 'Toy hint', 'Sisseehitatud reegel'],
  ] as const)('each proposed line says who proposed it; a line without a proposal says nothing (%s)', async (locale, hinted, builtIn) => {
    // [SCENARIO] BER16 (web half)
    const uploadBankStatement = vi.fn<BankClient['uploadBankStatement']>(async () => preview);
    const { user } = renderIn(<BankStatementUploadPage client={{ uploadBankStatement }} companyId="co-1" onOpenRecord={vi.fn()} />, locale);

    await user.upload(screen.getByLabelText(locale === 'en' ? 'Statement file (camt.053)' : 'Väljavõtte fail (camt.053)'), new File(['<Document/>'], 'statement.xml', { type: 'application/xml' }));

    const region = await screen.findByRole('region', { name: 'LHV LHV-2026-11-003' });
    const rows = within(within(region).getByRole('table')).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(3);
    expect(rows[0]).toHaveTextContent(hinted);
    expect(rows[0]).toHaveTextContent('Acme OÜ');
    expect(rows[1]).toHaveTextContent(builtIn);
    expect(rows[2]).not.toHaveTextContent(hinted);
    expect(rows[2]).not.toHaveTextContent(builtIn);
    if (locale === 'et') expect(region).not.toHaveTextContent('Built-in rule');
  });
});
