import { screen, waitFor, within } from '@testing-library/react';
import type { Explanation, ExplainTarget, Locale } from '../contracts/types';
import { formatDateTime } from '../format/date';
import { fakeClient } from '../test/fixtures';
import {
  agentEntry,
  allRecords,
  balanceExplanation,
  balanceTarget,
  commandLabel,
  documentExplanation,
  documentTarget,
  explainName,
  invoiceEntry,
  vatLine,
  vatLineExplanation,
  vatLineTarget,
} from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { ExplainPanel } from './ExplainPanel';
import { PrincipalProvider } from './principals';
import type { ExplainPanelProps } from './types';

// U5 with E1 and E2 (docs/specs/slice-1.md §6): "explain any number". E1: a balance lists its entries,
// each with its command, actor (person or agent), time and source document. E2: the VAT line shows the
// VAT category, the rate from the dated rate table and the base. This is how Villem checks an agent's
// work without reading code, so who did it, when and why must be on screen in plain words.

type Client = ReturnType<typeof fakeClient>;

function sameTarget(a: ExplainTarget, b: ExplainTarget) {
  return JSON.stringify(a) === JSON.stringify(b);
}

/** A client whose explain answers by target. */
function scripted(answers: [ExplainTarget, Explanation | null][]): Client {
  const client = fakeClient();
  client.explain.mockImplementation(async (target) => answers.find(([t]) => sameTarget(t, target))?.[1] ?? null);
  return client;
}

function renderPanel(props: Partial<ExplainPanelProps> & { client: Client }, locale: Locale = 'en') {
  const onOpenRecord = vi.fn();
  const onClose = vi.fn();
  const utils = renderIn(
    <ExplainPanel
      target={balanceTarget}
      title="Balance — Põhja Puit OÜ"
      companyId="co-1"
      records={allRecords}
      commandLabel={commandLabel}
      onOpenRecord={onOpenRecord}
      onClose={onClose}
      {...props}
    />,
    locale,
  );
  return { onOpenRecord, onClose, ...utils };
}

const dialog = () => screen.getByRole('dialog', { name: 'Explain' });
/** A source-document link may be an <a> or a link-styled button; either must carry the number as its name. */
const documentLink = (scope: HTMLElement, name: string) => within(scope).queryByRole('link', { name }) ?? within(scope).getByRole('button', { name });

describe('ExplainPanel: a balance (E1)', () => {
  it('is a dialog named "Explain" with the title under the heading; loads the target for the company', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    renderPanel({ client });
    expect(await screen.findByRole('dialog', { name: 'Explain' })).toBeInTheDocument();
    expect(within(dialog()).getByText('Balance — Põhja Puit OÜ')).toBeInTheDocument();
    await waitFor(() => expect(client.explain).toHaveBeenCalled());
    const [target, companyId] = client.explain.mock.calls[0]!;
    expect(target).toEqual(balanceTarget);
    expect(companyId).toBe('co-1');
  });

  it('shows the amount with its currency and the entry count', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    renderPanel({ client });
    await within(dialog()).findByText('Amount');
    expect(dialog()).toHaveTextContent(/372\.00\s?EUR/);
    expect(within(dialog()).getByText('Entries')).toBeInTheDocument();
  });

  it('each entry: date, document link, command label, person, committed time', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    expect(panel).toHaveTextContent('2026-11-05');
    expect(documentLink(panel, 'SI-1')).toBeInTheDocument();
    expect(panel).toHaveTextContent('admin@dev');
    expect(panel).toHaveTextContent(formatDateTime('2026-11-05T09:00:00Z', 'en'));
    for (const label of ['Document', 'Command', 'By', 'Committed']) expect(within(panel).getAllByText(label).length, label).toBeGreaterThan(0);
  });

  it('a person entry shows no Reason or Evidence when there are none', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    expect(within(panel).queryByText('Reason')).not.toBeInTheDocument();
    expect(within(panel).queryByText('Evidence')).not.toBeInTheDocument();
    expect(within(panel).queryByText(/Agent/)).not.toBeInTheDocument();
  });

  it('an agent entry shows the tag "Agent · intake", "for accountant@dev", its reason and evidence', async () => {
    const client = scripted([[balanceTarget, { ...balanceExplanation, entryCount: 1, entries: [agentEntry] }]]);
    renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(await within(panel).findByText('Agent · intake')).toBeInTheDocument();
    expect(panel).toHaveTextContent('for accountant@dev');
    expect(within(panel).getByText('Reason')).toBeInTheDocument();
    expect(panel).toHaveTextContent('Matched to the signed order.');
    expect(within(panel).getByText('Evidence')).toBeInTheDocument();
    expect(panel).toHaveTextContent('Order from Põhja Puit');
  });

  it('the document number opens the source document\'s record and closes the panel', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    const { user, onOpenRecord, onClose } = renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    await user.click(documentLink(panel, 'SI-1'));
    expect(onOpenRecord).toHaveBeenCalledWith('sales-invoice', 'SI-1');
    expect(onClose).toHaveBeenCalled();
  });

  it('a document whose streams lead to no record type is plain text, not a link', async () => {
    const entry = { ...invoiceEntry, documentNo: 'JV-7', command: { ...invoiceEntry.command, streams: ['ledger/2026'] } };
    const client = scripted([[balanceTarget, { ...balanceExplanation, entries: [entry] }]]);
    renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(await within(panel).findByText('JV-7')).toBeInTheDocument();
    expect(within(panel).queryByRole('link', { name: 'JV-7' })).not.toBeInTheDocument();
    expect(within(panel).queryByRole('button', { name: 'JV-7' })).not.toBeInTheDocument();
  });

  it('the entry\'s lines: Account, Description, Debit, Credit; each amount is a drill-down button', async () => {
    const client = scripted([[documentTarget, documentExplanation]]);
    renderPanel({ client, target: documentTarget, title: 'Total — SI-1' });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    const button = await within(panel).findByRole('button', { name: explainName('account 2410', '72.00') });
    const table = button.closest('table')!;
    const headers = within(table).getAllByRole('columnheader').map((h) => h.textContent?.trim() ?? '');
    expect(headers[0]).toMatch(/^Account/);
    expect(headers[1]).toMatch(/^Description/);
    expect(headers[2]).toMatch(/^Debit/);
    expect(headers[3]).toMatch(/^Credit/);
    expect(within(panel).getByRole('button', { name: explainName('account 1200', '372.00') })).toBeInTheDocument();
    expect(within(panel).getByRole('button', { name: explainName('account 3000', '300.00') })).toBeInTheDocument();
  });

  it('a document target shows no amount (a balanced document sums to zero)', async () => {
    const client = scripted([[documentTarget, documentExplanation]]);
    renderPanel({ client, target: documentTarget, title: 'Total — SI-1' });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByRole('button', { name: explainName('account 2410', '72.00') });
    expect(within(panel).queryByText('Amount')).not.toBeInTheDocument();
  });
});

describe('ExplainPanel: drilling into the VAT line (E2)', () => {
  const client = () =>
    scripted([
      [documentTarget, documentExplanation],
      [vatLineTarget, vatLineExplanation],
    ]);

  async function drill(locale: Locale = 'en') {
    const c = client();
    const utils = renderPanel({ client: c, target: documentTarget, title: 'Total — SI-1' }, locale);
    const panel = await screen.findByRole('dialog', { name: locale === 'en' ? 'Explain' : 'Selgitus' });
    const name = locale === 'en' ? explainName('account 2410', '72.00') : /^Selgita – konto 2410: 72,00( EUR)?$/;
    await utils.user.click(await within(panel).findByRole('button', { name }));
    return { client: c, panel, ...utils };
  }

  it('asks for the line by sequence and index', async () => {
    const { client: c } = await drill();
    await waitFor(() => expect(c.explain.mock.calls.some(([t]) => sameTarget(t, vatLineTarget))).toBe(true));
  });

  it('shows the facts table "How this line was made" with Fact and Value', async () => {
    const { panel } = await drill();
    const facts = await within(panel).findByRole('table', { name: 'How this line was made' });
    expect(within(facts).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Fact', 'Value']);
    const rows = within(facts)
      .getAllByRole('row')
      .slice(1)
      .map((r) => within(r).getAllByRole('cell').map((c) => c.textContent?.trim()));
    // The facts as the server's TaxLineExplainer states them, in its order.
    expect(rows).toEqual([
      ['Tax category', 'STANDARD'],
      ['Tax treatment', 'normal'],
      ['Tax rate (%)', '24'],
      ['Rate valid from', '2025-07-01'],
      ['Tax date', '2026-11-05'],
      ['Tax base', '300.00'],
    ]);
  });

  it('a line target shows its amount as debit or credit with currency, not signed (explain-palette-et E15)', async () => {
    const { panel } = await drill();
    await within(panel).findByRole('table', { name: 'How this line was made' });
    expect(panel).toHaveTextContent(/Credit\s*72\.00\s?EUR/);
    expect(panel).not.toHaveTextContent(/-72\.00\s?EUR/);
  });

  it('Estonian: decimals with a comma and dates as dd.mm.yyyy; Fact/Value headers', async () => {
    const { panel } = await drill('et');
    const facts = await within(panel).findByRole('table', { name: 'Kuidas see rida tekkis' });
    expect(within(facts).getAllByRole('columnheader').map((h) => h.textContent?.trim())).toEqual(['Näitaja', 'Väärtus']);
    const values = within(facts)
      .getAllByRole('row')
      .slice(1)
      .map((r) => within(r).getAllByRole('cell')[1]!.textContent?.trim());
    expect(values).toEqual(['STANDARD', 'normal', '24', '01.07.2025', '05.11.2026', '300,00']);
  });

  it('"Back" returns to the document; it is not offered before drilling', async () => {
    const c = client();
    const { user } = renderPanel({ client: c, target: documentTarget, title: 'Total — SI-1' });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByRole('button', { name: explainName('account 2410', '72.00') });
    expect(within(panel).queryByRole('button', { name: 'Back' })).not.toBeInTheDocument();

    await user.click(within(panel).getByRole('button', { name: explainName('account 2410', '72.00') }));
    await within(panel).findByRole('table', { name: 'How this line was made' });
    await user.click(within(panel).getByRole('button', { name: 'Back' }));

    expect(await within(panel).findByRole('button', { name: explainName('account 1200', '372.00') })).toBeInTheDocument();
    expect(within(panel).queryByRole('table', { name: 'How this line was made' })).not.toBeInTheDocument();
  });

  it('a line without facts says so', async () => {
    const plain = { ...vatLineExplanation, entries: [{ ...vatLineExplanation.entries[0]!, lines: [{ ...vatLine, facts: [] }] }] };
    const c = scripted([[vatLineTarget, plain]]);
    renderPanel({ client: c, target: vatLineTarget, title: 'SI-1, account 2410' });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(await within(panel).findByText('No further details for this line.')).toBeInTheDocument(); // explain-palette-et E15
  });
});

describe('ExplainPanel: paging, missing targets, failures, closing', () => {
  it('"Show more entries" asks for the page after the last sequence and appends it', async () => {
    const firstPage: Explanation = { ...balanceExplanation, entryCount: 2, truncated: true, entries: [balanceExplanation.entries[0]!] };
    const secondPage: Explanation = { ...balanceExplanation, entryCount: 2, truncated: false, entries: [agentEntry] };
    const client = fakeClient();
    client.explain.mockResolvedValueOnce(firstPage).mockResolvedValueOnce(secondPage);
    const { user } = renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await user.click(await within(panel).findByRole('button', { name: 'Show more entries' }));

    await waitFor(() => expect(client.explain).toHaveBeenCalledTimes(2));
    const [target, companyId, page] = client.explain.mock.calls[1]!;
    expect(target).toEqual(balanceTarget);
    expect(companyId).toBe('co-1');
    expect(page).toMatchObject({ after: '17' });

    expect(await within(panel).findByText('Agent · intake')).toBeInTheDocument();
    expect(documentLink(panel, 'SI-1')).toBeInTheDocument();
    expect(documentLink(panel, 'SI-2')).toBeInTheDocument();
    await waitFor(() => expect(within(panel).queryByRole('button', { name: 'Show more entries' })).not.toBeInTheDocument());
  });

  it('no "Show more entries" when the explanation is complete', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    expect(within(panel).queryByRole('button', { name: 'Show more entries' })).not.toBeInTheDocument();
  });

  it('a target that does not exist: "Nothing to explain: the target does not exist."', async () => {
    const client = fakeClient();
    client.explain.mockResolvedValue(null);
    renderPanel({ client });
    expect(await screen.findByText('Nothing to explain: the target does not exist.')).toBeInTheDocument();
  });

  it('a failure: "Could not load the explanation."', async () => {
    const client = fakeClient();
    client.explain.mockRejectedValue(new Error('network down'));
    renderPanel({ client });
    expect(await screen.findByText('Could not load the explanation.')).toBeInTheDocument();
  });

  it('Escape closes', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    const { user, onClose } = renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await within(panel).findByText('Post sales invoice');
    await user.keyboard('{Escape}');
    expect(onClose).toHaveBeenCalled();
  });

  it('"Close" closes', async () => {
    const client = scripted([[balanceTarget, balanceExplanation]]);
    const { user, onClose } = renderPanel({ client });
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    await user.click(within(panel).getByRole('button', { name: 'Close' }));
    expect(onClose).toHaveBeenCalled();
  });

  it('target null: closed, nothing loaded', () => {
    const client = fakeClient();
    renderPanel({ client, target: null });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(client.explain).not.toHaveBeenCalled();
  });
});

describe('ExplainPanel: Estonian', () => {
  it('dialog "Selgitus", amount "372,00 EUR", the agent "{name} nimel"', async () => {
    const client = scripted([[balanceTarget, { ...balanceExplanation, entries: [agentEntry] }]]);
    renderPanel({ client }, 'et');
    const panel = await screen.findByRole('dialog', { name: 'Selgitus' });
    expect(await within(panel).findByText('Agent · intake')).toBeInTheDocument();
    expect(panel).toHaveTextContent(/372,00\s?EUR/);
    expect(panel).toHaveTextContent('accountant@dev nimel');
    expect(within(panel).getByText('Summa')).toBeInTheDocument();
    expect(panel).toHaveTextContent(formatDateTime('2026-11-06T10:15:00Z', 'et'));
    expect(panel).toHaveTextContent('06.11.2026');
  });

  it('Estonian failure text', async () => {
    const client = fakeClient();
    client.explain.mockRejectedValue(new Error('network down'));
    renderPanel({ client }, 'et');
    expect(await screen.findByText('Selgitust ei õnnestunud laadida.')).toBeInTheDocument();
  });
});

describe('ExplainPanel with a PrincipalProvider', () => {
  it('"By" shows the person\'s name, not the id', async () => {
    // [SCENARIO] Explain is how Villem checks who posted a number; "admin@dev" is an id, "Admin (dev)" a name.
    const client = scripted([[balanceTarget, balanceExplanation]]);
    const resolve = async (id: string) =>
      id === 'admin@dev' ? { id, kind: 'person' as const, name: 'Admin (dev)', email: 'admin@dev', onBehalfOf: null } : null;
    renderIn(
      <PrincipalProvider resolve={resolve}>
        <ExplainPanel
          target={balanceTarget}
          title="Balance — Põhja Puit OÜ"
          companyId="co-1"
          client={client}
          records={allRecords}
          commandLabel={commandLabel}
          onOpenRecord={vi.fn()}
          onClose={vi.fn()}
        />
      </PrincipalProvider>,
      'en',
    );
    const panel = await screen.findByRole('dialog', { name: 'Explain' });
    expect(await within(panel).findByText('Admin (dev)'), 'the entry must name the person who posted it').toBeInTheDocument();
  });
});
