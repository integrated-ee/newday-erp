import { screen, within } from '@testing-library/react';
import type { QueryMeta } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { flat, realCatalog, realMessages, vatDuplicate, vatDuplicateText } from '../test/warningFixtures';
import { GridViewRenderer } from './GridViewRenderer';
import { validateView } from './validateView';
import type { ViewDefinition } from './viewDefinition';

// docs/specs/command-warnings.md CW95 (#324), on the REAL generated activity.list metadata (CW35): in Estonian a column
// Hoiatused whose cell is the warning's catalogue text, and the filter Hoiatustega with Jah / Ei. Rows that open render
// gridcell, not cell.

function activityQuery(): QueryMeta {
  const q = realCatalog.queries.find((x) => x.name === 'activity.list');
  if (!q) throw new Error('the real metadata has no query activity.list');
  return q;
}

/** The shipped view at version 2 (CommandWarningsContractTests pins the same columns and filters on the server). */
const activityView: ViewDefinition = {
  id: 'activity.list',
  version: 2,
  kind: 'grid',
  title: { en: 'Activity log', et: 'Tegevuslogi' },
  query: 'activity.list',
  columns: ['committedAt', 'actorId', 'onBehalfOfId', 'command', 'record', 'documentNo', 'reason', 'sources', 'warnings'].map((field) => ({ field })),
  filters: [{ field: 'actorKind' }, { field: 'command' }, { field: 'hasReason' }, { field: 'hasWarnings' }, { field: 'committedOn' }],
};

const warnedRow = {
  id: '00000000-0000-4000-8000-0000000000d1',
  committedAt: '2026-11-05T10:00:00+00:00',
  committedOn: '2026-11-05',
  actorKind: 'person',
  actorId: 'person-3',
  onBehalfOfId: null,
  command: 'customer.create',
  record: 'customer/00000000-0000-4000-8000-00000000c0d1',
  documentNo: null,
  reason: 'New customer from the contract',
  hasReason: true,
  sources: [],
  warnings: [vatDuplicate('C-0001')],
  hasWarnings: true,
};

const quietRow = { ...warnedRow, id: '00000000-0000-4000-8000-0000000000c1', reason: 'Quiet one', warnings: [], hasWarnings: false };

function renderLog() {
  const client = fakeClient();
  client.queryPage.mockResolvedValue({ rows: [warnedRow, quietRow], nextAfter: null });
  const utils = renderIn(
    <ServerTextContext.Provider value={realMessages}>
      <GridViewRenderer
        query={activityQuery()}
        view={activityView}
        client={client}
        companyId="co-1"
        currency="EUR"
        records={realCatalog.records ?? []}
        commandLabel={(name) => realCatalog.commands.find((c) => c.name === name)?.label.et ?? name}
        onOpen={vi.fn()}
        onOpenRecord={vi.fn()}
      />
    </ServerTextContext.Provider>,
    'et',
  );
  return { client, ...utils };
}

describe('CW95 the activity log shows warnings', () => {
  it('the version 2 view is valid against the real metadata', () => {
    expect(validateView(activityView, realCatalog)).toEqual([]);
  });

  it('a column Hoiatused whose cell is the Estonian text; the quiet row’s cell is empty', async () => {
    // [SCENARIO] CW95
    renderLog();

    const header = await screen.findByRole('columnheader', { name: 'Hoiatused' });
    const headers = screen.getAllByRole('columnheader');
    const column = headers.indexOf(header);
    await screen.findByText('Quiet one');
    const rows = screen.getAllByRole('row').filter((r) => within(r).queryAllByRole('columnheader').length === 0);
    const warned = rows.find((r) => flat(r).includes('New customer from the contract'))!;
    const quiet = rows.find((r) => flat(r).includes('Quiet one'))!;
    expect(flat(within(warned).getAllByRole('gridcell')[column])).toBe(vatDuplicateText.et('C-0001'));
    expect(flat(within(quiet).getAllByRole('gridcell')[column])).toBe('');
  });

  it('the filter Hoiatustega offers Jah and Ei', async () => {
    renderLog();

    const filter = await screen.findByRole('combobox', { name: /Hoiatustega/ });
    const options = within(filter).getAllByRole('option').map((o) => o.textContent?.trim());
    expect(options).toEqual(expect.arrayContaining(['Jah', 'Ei']));
  });
});
