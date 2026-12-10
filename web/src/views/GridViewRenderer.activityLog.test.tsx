import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { screen, waitFor, within } from '@testing-library/react';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Locale, QueryMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { GridViewRenderer } from './GridViewRenderer';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// Spec docs/specs/provenance-and-activity-log.md PV79 (#368): the activity log is the shared grid over the REAL
// generated activity.list query. In Estonian the headers are Aeg, Tegija, Kelle nimel, Käsk, Kirje, Dokument, Põhjus,
// Allikad; an agent's row stands out (the tag AI-agent, not colour alone, and data-actor-kind="agent"); the record cell
// links to the record; the document opens explain; the reason shows. Fails until the query is generated and the grid
// knows how to mark agent rows and link records.

type Client = ReturnType<typeof fakeClient>;

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const catalog = adaptCatalog(parseJsonExact(uiMetadataText));
function activityQuery(): QueryMeta {
  const q = catalog.queries.find((x) => x.name === 'activity.list');
  if (!q) throw new Error('the real metadata has no query activity.list (regenerate contracts/ with #368)');
  return q;
}

/** The shipped view (ProvenanceContractTests.PV79 pins the same columns and filters on the server). */
const activityView: ViewDefinition = {
  id: 'activity.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Activity log', et: 'Tegevuslogi' },
  query: 'activity.list',
  columns: ['committedAt', 'actorId', 'onBehalfOfId', 'command', 'record', 'documentNo', 'reason', 'sources'].map((field) => ({ field })),
  filters: [{ field: 'actorKind' }, { field: 'command' }, { field: 'hasReason' }, { field: 'committedOn' }],
};

const agentRow = {
  id: '00000000-0000-4000-8000-0000000000c2',
  committedAt: '2026-11-05T10:00:00+00:00',
  committedOn: '2026-11-05',
  actorKind: 'agent',
  actorId: 'agent-7',
  onBehalfOfId: 'person-3',
  command: 'sales.post-credit-memo',
  record: 'sales-invoice/SI-1',
  documentNo: 'SC-1',
  reason: 'Customer complaint 7',
  hasReason: true,
  // Since agent-redaction decision 6 the sources are objects; the label is null for a redacted reader.
  sources: [{ kind: 'inbound-e-invoice', id: 'e-1', label: null }],
};

const personRow = {
  id: '00000000-0000-4000-8000-0000000000c1',
  committedAt: '2026-11-05T09:00:00+00:00',
  committedOn: '2026-11-05',
  actorKind: 'person',
  actorId: 'person-3',
  onBehalfOfId: null,
  command: 'sales.post-invoice',
  record: 'sales-invoice/SI-1',
  documentNo: 'SI-1',
  reason: null,
  hasReason: false,
  sources: [],
};

function renderLog(client: Client, locale: Locale = 'et', rows: Record<string, unknown>[] = [agentRow, personRow]) {
  client.queryPage.mockResolvedValue({ rows, nextAfter: null });
  const onOpen = vi.fn();
  const utils = renderIn(
    <GridViewRenderer
      query={activityQuery()}
      view={activityView}
      client={client}
      companyId="co-1"
      currency="EUR"
      records={catalog.records ?? []}
      commandLabel={(name) => catalog.commands.find((c) => c.name === name)?.label[locale] ?? name}
      onOpen={onOpen}
      onOpenRecord={vi.fn()}
    />,
    locale,
  );
  return { onOpen, ...utils };
}

/** The data rows (not the header), in order. */
const dataRows = async () => {
  await screen.findByText('Customer complaint 7');
  return screen.getAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0);
};

const rowOf = async (text: string) => {
  const row = (await dataRows()).find((r) => r.textContent?.includes(text));
  if (!row) throw new Error(`no row holds ${text}`);
  return row;
};

describe('the activity log view (PV79)', () => {
  it('is a valid view of the real activity.list query', () => {
    expect(validateView(activityView, catalog)).toEqual([]);
  });

  it('shows the Estonian headers of the generated query', async () => {
    renderLog(fakeClient());

    for (const header of ['Aeg', 'Tegija', 'Kelle nimel', 'Käsk', 'Kirje', 'Dokument', 'Põhjus', 'Allikad']) {
      expect(await screen.findByRole('columnheader', { name: header }), header).toBeInTheDocument();
    }
  });

  it("marks the agent's row with the tag AI-agent and data-actor-kind, and not the person's row", async () => {
    renderLog(fakeClient());

    const agent = await rowOf('Customer complaint 7');
    expect(agent).toHaveAttribute('data-actor-kind', 'agent');
    expect(within(agent).getByText('AI-agent')).toBeInTheDocument();

    const rows = await dataRows();
    expect(rows).toHaveLength(2);
    const person = rows[1]!;
    expect(person).not.toHaveAttribute('data-actor-kind', 'agent');
    expect(within(person).queryByText('AI-agent')).toBeNull();
  });

  it('the record cell links to the record, named by the record type and id', async () => {
    renderLog(fakeClient());

    const agent = await rowOf('Customer complaint 7');
    const link = within(agent).getByRole('link', { name: 'Müügiarve SI-1' });
    expect(link).toHaveAttribute('href', '/records/sales-invoice/SI-1');
  });

  it('the document opens explain for that document, not the row', async () => {
    const client = fakeClient();
    const { user, onOpen } = renderLog(client);

    const agent = await rowOf('Customer complaint 7');
    await user.click(within(agent).getByRole('button', { name: /SC-1/ }));

    await waitFor(() => expect(client.explain).toHaveBeenCalled());
    expect(client.explain.mock.calls[0]![0]).toEqual({ kind: 'document', documentNo: 'SC-1' });
    expect(onOpen).not.toHaveBeenCalled();
  });

  it('shows the reason and the command label', async () => {
    renderLog(fakeClient(), 'en');

    const agent = await rowOf('Customer complaint 7');
    expect(within(agent).getByText('Post credit memo')).toBeInTheDocument();
    expect(within(agent).getByText('AI agent')).toBeInTheDocument();
  });

  it('renders each source object as {kind}:{id} ({label}), as the composed text read before (agent-redaction decision 6)', async () => {
    renderLog(fakeClient(), 'et', [
      { ...agentRow, sources: [{ kind: 'file', id: 'blob-7f3a', label: 'invoice.pdf' }, { kind: 'inbound-e-invoice', id: 'e-1', label: null }] },
      personRow,
    ]);

    const agent = await rowOf('Customer complaint 7');
    expect(agent.textContent).toContain('file:blob-7f3a (invoice.pdf), inbound-e-invoice:e-1');
    expect(agent.textContent).not.toContain('[object Object]');
    expect(agent.textContent).not.toContain('(null)');
  });

  it('shows a source without its label for a row read without labels', async () => {
    renderLog(fakeClient());

    const agent = await rowOf('Customer complaint 7');
    expect(agent.textContent).toContain('inbound-e-invoice:e-1');
    expect(agent.textContent).not.toContain('[object Object]');
  });
});
