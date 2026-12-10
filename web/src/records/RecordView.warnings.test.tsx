import { screen, within } from '@testing-library/react';
import type { FieldMeta, MessageCatalog, RecordData, RecordMeta, TypedError } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { CommandInfoContext, type CommandInfo } from '../widgets/commandInfo';
import { RecordView } from './RecordView';

// docs/specs/production-web.md (#517) mechanism 4 and PW114 (PW88): a record member marked [Hidden, Warnings] renders as
// amber notices above the record's details, one per warning, worded by its code from the server texts in the session's
// language, with the suggestion as a button only when the user may run the command (/me/commands, E26), else as text.
// The renderer is command-warnings.md's shared WarningList (class `notice notice-warning`, tag Warning / Hoiatus).
//
// Declared shape (production-web.md errata PW-E7): the record field is `type: 'lines'` with
// `hints: { hidden: true, warnings: true }` and no `fields`; the value is a TypedError array.

const text = (name: string, label = name, extra: Partial<FieldMeta> = {}): FieldMeta => ({ name, type: 'text', required: false, label: { en: label, et: label }, ...extra });
const warningsField = { name: 'warnings', type: 'lines', required: false, label: { en: 'Warnings', et: 'Hoiatused' }, hints: { hidden: true, warnings: true } } as unknown as FieldMeta;

const catalog: MessageCatalog = {
  errors: {
    'reservation.short': {
      message: { en: 'Line {line} is short of {shortage} {item}.', et: 'Real {line} on puudu {shortage} kaupa {item}.' },
      nextStep: { en: 'Reserve the material.', et: 'Broneeri materjal.' },
    },
    'count.approver-is-counter': {
      message: { en: 'The approver also counted this stock.', et: 'Kinnitaja loendas ka ise.' },
    },
    'inventory.unreferenced-balance': {
      message: { en: 'Account {account} has a balance no posting setup explains.', et: 'Kontol {account} on saldo, mida ükski kandeseadistus ei selgita.' },
    },
  },
  facts: {},
  values: {},
  scopes: {},
};

const short = (line: number, shortage: number): TypedError => ({
  code: 'reservation.short',
  message: `Line ${line} is short of ${shortage} COIL-1000.`,
  field: 'components',
  rule: 'reservation-short',
  args: { line: String(line), item: 'COIL-1000', shortage: String(shortage) },
  suggestion: { command: 'production.reserve', reason: 'Reserve the material.' },
});

const order: RecordMeta = {
  entity: 'production-order',
  label: { en: 'Production order', et: 'Tootmistellimus' },
  stream: 'production-order',
  titleField: 'no',
  fields: [text('no', 'No.'), text('itemNo', 'Item'), warningsField],
};

const mo86 = (warnings: TypedError[]): RecordData => ({
  id: 'MO-86',
  entity: 'production-order',
  stream: 'production-order/MO-86',
  version: 3,
  values: { no: 'MO-86', itemNo: 'COIL-PART', warnings },
});

function show(meta: RecordMeta, data: RecordData, locale: 'en' | 'et', mayRun: readonly string[]) {
  const client = fakeClient();
  client.getRecord.mockResolvedValue(data);
  const info: CommandInfo = { label: (c) => (c === 'production.reserve' ? (locale === 'et' ? 'Reserveeri materjal' : 'Reserve material') : c), isAvailable: (c) => mayRun.includes(c) };
  return renderIn(
    <ServerTextContext.Provider value={catalog}>
      <CommandInfoContext.Provider value={info}>
        <RecordView
          meta={meta}
          id={data.id}
          client={client}
          companyId="co-1"
          records={[meta]}
          queries={[]}
          commands={[]}
          commandLabel={(n) => n}
          onAction={vi.fn()}
          onOpenRecord={vi.fn()}
        />
      </CommandInfoContext.Provider>
    </ServerTextContext.Provider>,
    locale,
  );
}

const notices = () => Array.from(document.querySelectorAll('.notice-warning'));

describe('PW114 record warnings', () => {
  it('PW88: MO-86 shows one amber notice in English with the Reserve button for the admin', async () => {
    show(order, mo86([short(1, 28)]), 'en', ['production.reserve']);
    await screen.findByText('COIL-PART');
    expect(notices()).toHaveLength(1);
    const notice = notices()[0] as HTMLElement;
    expect(notice).toHaveTextContent('Line 1 is short of 28 COIL-1000.');
    expect(notice).toHaveTextContent('Warning');
    expect(within(notice).getByRole('button', { name: 'Reserve material' })).toBeInTheDocument();
    expect(notice.closest('[role="status"]')).not.toBeNull();
  });

  it('PW88 in Estonian: the Estonian text and tag, no English', async () => {
    show(order, mo86([short(1, 28)]), 'et', ['production.reserve']);
    await screen.findByText('COIL-PART');
    const notice = notices()[0] as HTMLElement;
    expect(notice).toHaveTextContent('Real 1 on puudu 28 kaupa COIL-1000.');
    expect(notice).toHaveTextContent('Hoiatus');
    expect(notice).not.toHaveTextContent('is short of');
  });

  it('the accountant (no production.reserve) gets the next step as text, not a button', async () => {
    show(order, mo86([short(1, 28)]), 'en', []);
    await screen.findByText('COIL-PART');
    const notice = notices()[0] as HTMLElement;
    expect(notice).toHaveTextContent('Reserve the material.');
    expect(within(notice).queryByRole('button')).not.toBeInTheDocument();
  });

  it('one notice per warning, in order, above the details; the hidden member is not shown as a table', async () => {
    show(order, mo86([short(1, 8), short(2, 30)]), 'en', ['production.reserve']);
    const item = await screen.findByText('COIL-PART');
    const shown = notices();
    expect(shown.map((n) => n.textContent ?? '')).toEqual([expect.stringContaining('Line 1 is short of 8 COIL-1000.'), expect.stringContaining('Line 2 is short of 30 COIL-1000.')]);
    // Above the details: the notice precedes the first detail value in document order.
    expect(shown[0]!.compareDocumentPosition(item) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.queryByRole('columnheader', { name: /code|rule/i })).not.toBeInTheDocument();
    expect(document.body).not.toHaveTextContent('reservation-short');
  });

  it('no warnings, no notice', async () => {
    show(order, mo86([]), 'en', ['production.reserve']);
    await screen.findByText('COIL-PART');
    expect(notices()).toHaveLength(0);
  });

  it.each([
    ['inventory-posting-setup', 'GOODS', 'inventory.unreferenced-balance', 'Kontol 1500 on saldo, mida ükski kandeseadistus ei selgita.'],
    ['order-posting-setup', 'SALES', 'inventory.unreferenced-balance', 'Kontol 1500 on saldo, mida ükski kandeseadistus ei selgita.'],
    ['stock-document', 'CNT-1', 'count.approver-is-counter', 'Kinnitaja loendas ka ise.'],
  ])('%s shows its warning from the same renderer, in Estonian, without a button when there is no suggestion', async (entity, id, code, et) => {
    const meta: RecordMeta = { entity, label: { en: entity, et: entity }, stream: entity, titleField: 'no', fields: [text('no'), text('account'), warningsField] };
    const data: RecordData = {
      id,
      entity,
      stream: `${entity}/${id}`,
      version: 1,
      values: { no: id, account: '1500', warnings: [{ code, message: 'server English', field: null, rule: 'rule', args: { account: '1500' } } as unknown as TypedError] },
    };
    show(meta, data, 'et', ['inventory.set-posting-setup', 'stock.approve-count']);
    await screen.findByText('1500');
    expect(notices()).toHaveLength(1);
    expect(notices()[0]).toHaveTextContent(et);
    expect(notices()[0]).not.toHaveTextContent('server English');
    expect(notices()[0]!.querySelector('button')).toBeNull();
  });
});
