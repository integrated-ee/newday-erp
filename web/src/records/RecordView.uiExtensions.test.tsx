import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { Locale, RecordData, RecordMeta } from '../contracts/types';
import { fakeClient } from '../test/fixtures';
import { commandLabel, recordCommands, recordQueries } from '../test/recordFixtures';
import { renderIn } from '../test/render';
import { RecordView } from './RecordView';

// docs/specs/ui-extensions.md UIX8 (#553): generated RecordView renders partner and company
// UI extensions — ordered & collapsible sections, fieldOrder, hiddenFields (never hiding header fields)
// and extended actions — purely from metadata.

const extendedMeta: RecordMeta = {
  entity: 'widget',
  label: { en: 'Widget', et: 'Vidin' },
  stream: 'ui-test.widget',
  titleField: 'name',
  numberField: 'code',
  statusField: 'status',
  history: false,
  fields: [
    { name: 'code', type: 'text', required: true, label: { en: 'Code', et: 'Kood' } },
    { name: 'name', type: 'text', required: true, label: { en: 'Name', et: 'Nimi' } },
    {
      name: 'status',
      type: 'enum',
      required: true,
      label: { en: 'Status', et: 'Staatus' },
      options: [{ value: 'active', label: { en: 'Active', et: 'Aktiivne' } }],
    },
    { name: 'category', type: 'text', required: false, label: { en: 'Category', et: 'Kategooria' } },
    { name: 'owner', type: 'text', required: false, label: { en: 'Owner', et: 'Omanik' } },
    { name: 'internalCode', type: 'text', required: false, label: { en: 'Internal code', et: 'Sisekood' } },
    { name: 'notes', type: 'text', required: false, label: { en: 'Notes', et: 'Märkused' } },
  ],
  sections: [
    { id: 'audit-notes', label: { en: 'Audit notes', et: 'Auditi märkused' }, fields: ['notes'], order: 50, collapsed: true },
    { id: 'classification', label: { en: 'Classification', et: 'Klassifikatsioon' }, fields: ['category'], order: 10 },
  ],
  fieldOrder: ['owner', 'category', 'notes'],
  hiddenFields: ['internalCode', 'name'], // 'name' is titleField and must stay visible
  actions: [
    {
      command: 'customer.update',
      label: { en: 'Partner action', et: 'Partneri tegevus' },
      prefill: { customerId: '$self' },
      when: { field: 'status', equals: 'active' },
    },
  ],
};

const sampleRecord: RecordData = {
  id: 'W-1',
  entity: 'widget',
  stream: 'ui-test.widget/W-1',
  version: 1,
  values: {
    code: 'W-1',
    name: 'Precision Valve',
    status: 'active',
    category: 'Hydraulics',
    owner: 'Mati',
    internalCode: 'SECRET-99',
    notes: 'Checked at factory',
  },
};

function renderExtended(locale: Locale = 'en', onAction = vi.fn()) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(sampleRecord);
  return {
    onAction,
    ...renderIn(
      <RecordView
        meta={extendedMeta}
        id="W-1"
        client={client}
        companyId="co-1"
        records={[extendedMeta]}
        queries={recordQueries}
        commands={recordCommands}
        currency="EUR"
        commandLabel={commandLabel}
        onAction={onAction}
        onOpenRecord={vi.fn()}
      />,
      locale,
    ),
  };
}

describe('RecordView UI extensions (#553, UIX8)', () => {
  it('renders sections in order, supports collapsed sections, keeps unsectioned details, and hides hiddenFields except header fields', async () => {
    renderExtended('en');
    await waitFor(() => expect(screen.getByRole('heading', { name: /Precision Valve/ })).toBeInTheDocument());

    // Header fields stay visible even if listed in hiddenFields
    expect(screen.getByText('W-1')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();

    // Hidden detail field is omitted
    expect(screen.queryByText('SECRET-99')).not.toBeInTheDocument();
    expect(screen.queryByText('Internal code')).not.toBeInTheDocument();

    // Unsectioned detail field ('owner') stays rendered
    expect(screen.getByText('Owner')).toBeInTheDocument();
    expect(screen.getByText('Mati')).toBeInTheDocument();

    // Sections render in ascending order: Classification (10) before Audit notes (50)
    const sections = screen.getAllByRole('region');
    expect(sections.map((s) => s.getAttribute('aria-label'))).toEqual(['Classification', 'Audit notes']);

    // Classification section shows its field
    expect(within(sections[0]!).getByText('Hydraulics')).toBeInTheDocument();

    // Audit notes section is rendered as a collapsible <details> element
    const detailsEl = sections[1]!.querySelector('details');
    expect(detailsEl).not.toBeNull();
    expect(detailsEl?.open).toBe(false);
    expect(within(sections[1]!).getByText('Audit notes')).toBeInTheDocument();
  });

  it('localizes section headings in Estonian and fires extended record action with prefill', async () => {
    const user = userEvent.setup();
    const { onAction } = renderExtended('et');
    await waitFor(() => expect(screen.getByRole('heading', { name: /Precision Valve/ })).toBeInTheDocument());

    expect(screen.getByRole('region', { name: 'Klassifikatsioon' })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Auditi märkused' })).toBeInTheDocument();

    const btn = screen.getByRole('button', { name: 'Partneri tegevus' });
    await user.click(btn);
    expect(onAction).toHaveBeenCalledWith(
      expect.objectContaining({ command: 'customer.update' }),
      expect.objectContaining({ customerId: expect.objectContaining({ id: 'W-1' }) }),
    );
  });
});
