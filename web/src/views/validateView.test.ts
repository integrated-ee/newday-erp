import { contractCatalog } from '../test/fixtures';
import { validateView, type ViewDefinition, type ViewIssue, type ViewIssueCode } from './viewDefinition';

// Spec #114: views are data from a fixed widget catalog, and agent-authored views are validated
// before rendering. An agent can write any JSON; validation is the only thing standing between a
// hallucinated widget or field and a broken (or misleading) form. Every issue carries a stable code
// and a path so the agent can fix its definition without a human reading it.

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const validForm: ViewDefinition = {
  id: 'customer.card',
  version: 1,
  kind: 'form',
  title: { en: 'Customer', et: 'Klient' },
  command: 'customer.create',
  sections: [
    {
      id: 'identity',
      title: { en: 'Identity', et: 'Andmed' },
      columns: 2,
      fields: [
        { field: 'name' },
        { field: 'registrationNumber', label: { en: 'Reg. no.', et: 'Reg. kood' } },
        { field: 'postingGroup', widget: 'lookup' },
      ],
    },
    {
      id: 'payment',
      title: { en: 'Payment', et: 'Maksed' },
      columns: 1,
      fields: [{ field: 'paymentTermsDays', widget: 'number' }, { field: 'address', wide: true }],
    },
  ],
};

const validInvoiceForm: ViewDefinition = {
  id: 'sales.invoice',
  version: 3,
  kind: 'form',
  title: { en: 'Sales invoice', et: 'Müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  sections: [
    { id: 'header', columns: 3, fields: [{ field: 'customerId' }, { field: 'postingDate', widget: 'date' }, { field: 'currency' }] },
    { id: 'body', fields: [{ field: 'lines', widget: 'grid' }] },
  ],
};

const validGrid: ViewDefinition = {
  id: 'customer.list',
  version: 1,
  kind: 'grid',
  title: { en: 'Customers', et: 'Kliendid' },
  query: 'customer.list',
  columns: [
    { field: 'name' },
    { field: 'balance', widget: 'money', label: { en: 'Open balance', et: 'Avatud saldo' } },
    { field: 'paymentTermsDays' },
  ],
};

/** A deep copy of `base` changed by `mutate`, typed loosely so tests can break it on purpose. */
function broken(base: ViewDefinition, mutate: (v: Json) => void): unknown {
  const copy = JSON.parse(JSON.stringify(base)) as Json;
  mutate(copy);
  return copy;
}

const issues = (view: unknown) => validateView(view, contractCatalog);
const hasIssue = (list: ViewIssue[], code: ViewIssueCode, path: string) =>
  expect(list).toContainEqual(expect.objectContaining({ code, path }));

describe('validateView: valid definitions', () => {
  it.each([
    ['customer form', validForm],
    ['invoice form with preview and grid widget', validInvoiceForm],
    ['customer grid', validGrid],
  ])('%s has no issues', (_name, view) => {
    expect(issues(view)).toEqual([]);
  });

  it('a form view without sections is valid (the layout algorithm generates the layout)', () => {
    const view: ViewDefinition = {
      id: 'customer.quick',
      version: 1,
      kind: 'form',
      title: { en: 'Customer', et: 'Klient' },
      command: 'customer.create',
    };
    expect(issues(view)).toEqual([]);
  });

  it('every issue has a non-empty message', () => {
    const list = issues(broken(validForm, (v) => (v.sections[0].fields[0].widget = 'html')));
    expect(list.length).toBeGreaterThan(0);
    for (const issue of list) expect(issue.message.trim()).not.toBe('');
  });
});

describe('validateView: shape', () => {
  it.each([null, undefined, 42, 'customer.card', true])('a non-object root (%s) is invalid-shape at ""', (value) => {
    hasIssue(issues(value), 'view.invalid-shape', '');
  });

  it.each([
    ['missing id', (v: Json) => delete v.id, 'id'],
    ['empty id', (v: Json) => (v.id = ''), 'id'],
    ['numeric id', (v: Json) => (v.id = 7), 'id'],
    ['version 0', (v: Json) => (v.version = 0), 'version'],
    ['negative version', (v: Json) => (v.version = -1), 'version'],
    ['fractional version', (v: Json) => (v.version = 1.5), 'version'],
    ['string version', (v: Json) => (v.version = '1'), 'version'],
    ['missing version', (v: Json) => delete v.version, 'version'],
    ['unknown kind', (v: Json) => (v.kind = 'chart'), 'kind'],
    ['missing kind', (v: Json) => delete v.kind, 'kind'],
    ['missing title', (v: Json) => delete v.title, 'title'],
    ['missing command on a form', (v: Json) => delete v.command, 'command'],
    ['preview other than journal-lines', (v: Json) => (v.preview = 'chart'), 'preview'],
    ['section columns 4', (v: Json) => (v.sections[0].columns = 4), 'sections[0].columns'],
    ['section columns 0', (v: Json) => (v.sections[1].columns = 0), 'sections[1].columns'],
    ['duplicate section id', (v: Json) => (v.sections[1].id = 'identity'), 'sections[1].id'],
  ])('%s is invalid-shape at the property', (_name, mutate, path) => {
    hasIssue(issues(broken(validForm, mutate)), 'view.invalid-shape', path);
  });

  it('a grid view without a query is invalid-shape at "query"', () => {
    hasIssue(issues(broken(validGrid, (v) => delete v.query)), 'view.invalid-shape', 'query');
  });
});

describe('validateView: labels in both languages', () => {
  // Every label exists in et and en (Slice 1): an agent writing only English would leave
  // Estonian users with blank headings.
  it.each([
    ['title.et empty', (v: Json) => (v.title.et = ''), 'title.et'],
    ['title.en missing', (v: Json) => delete v.title.en, 'title.en'],
    ['title.en whitespace', (v: Json) => (v.title.en = '   '), 'title.en'],
    ['section title en empty', (v: Json) => (v.sections[0].title.en = ''), 'sections[0].title.en'],
    ['label override et empty', (v: Json) => (v.sections[0].fields[1].label.et = ''), 'sections[0].fields[1].label.et'],
  ])('%s is missing-label', (_name, mutate, path) => {
    hasIssue(issues(broken(validForm, mutate)), 'view.missing-label', path);
  });

  it('a grid column label override needs both languages', () => {
    hasIssue(issues(broken(validGrid, (v) => (v.columns[1].label.et = ''))), 'view.missing-label', 'columns[1].label.et');
  });
});

describe('validateView: references to the contract', () => {
  it('unknown command', () => {
    hasIssue(issues(broken(validForm, (v) => (v.command = 'customer.destroy'))), 'view.unknown-command', 'command');
  });

  it('unknown query', () => {
    hasIssue(issues(broken(validGrid, (v) => (v.query = 'customer.everything'))), 'view.unknown-query', 'query');
  });

  it.each([
    ['a field the command does not have', 'foo'],
    ['the id field commandId', 'commandId'],
    ['a line field, which is not top-level', 'quantity'],
  ])('%s is unknown-field', (_name, field) => {
    const view = broken(validInvoiceForm, (v) => v.sections[0].fields.push({ field }));
    hasIssue(issues(view), 'view.unknown-field', 'sections[0].fields[3].field');
  });

  it('a hidden field is unknown-field', () => {
    // Hidden fields are filled by the client or server; a view must not expose them.
    const catalog = {
      ...contractCatalog,
      commands: contractCatalog.commands.map((c) =>
        c.name === 'customer.create'
          ? { ...c, fields: [...c.fields, { name: 'source', type: 'text' as const, required: false, label: { en: 'Source', et: 'Allikas' }, hints: { hidden: true } }] }
          : c,
      ),
    };
    const view = broken(validForm, (v) => v.sections[1].fields.push({ field: 'source' }));
    expect(validateView(view, catalog)).toContainEqual(
      expect.objectContaining({ code: 'view.unknown-field', path: 'sections[1].fields[2].field' }),
    );
  });

  it('an unknown grid column is unknown-field', () => {
    hasIssue(issues(broken(validGrid, (v) => (v.columns[1].field = 'ghost'))), 'view.unknown-field', 'columns[1].field');
  });
});

describe('validateView: widgets from the fixed catalog only', () => {
  it.each(['html', 'iframe', 'chart', 'script', 'Text'])('widget "%s" is unknown-widget', (widget) => {
    hasIssue(
      issues(broken(validForm, (v) => (v.sections[0].fields[0].widget = widget))),
      'view.unknown-widget',
      'sections[0].fields[0].widget',
    );
  });

  it.each([
    ['date on a text field', 'name', 0, 'date'],
    ['grid on a text field', 'name', 0, 'grid'],
    ['journal-lines on any field', 'name', 0, 'journal-lines'],
    ['tag on any field', 'registrationNumber', 1, 'tag'],
    ['form-section on any field', 'postingGroup', 2, 'form-section'],
    ['number on an enum field', 'postingGroup', 2, 'number'],
  ])('%s is incompatible-widget', (_name, _field, index, widget) => {
    hasIssue(
      issues(broken(validForm, (v) => (v.sections[0].fields[index].widget = widget))),
      'view.incompatible-widget',
      `sections[0].fields[${index}].widget`,
    );
  });

  it('a lines field only takes the grid widget', () => {
    hasIssue(
      issues(broken(validInvoiceForm, (v) => (v.sections[1].fields[0].widget = 'text'))),
      'view.incompatible-widget',
      'sections[1].fields[0].widget',
    );
  });

  it('grid column widgets are checked the same way', () => {
    const unknown = issues(broken(validGrid, (v) => (v.columns[0].widget = 'iframe')));
    hasIssue(unknown, 'view.unknown-widget', 'columns[0].widget');
    const incompatible = issues(broken(validGrid, (v) => (v.columns[0].widget = 'date')));
    hasIssue(incompatible, 'view.incompatible-widget', 'columns[0].widget');
  });
});

describe('validateView: duplicates and required fields', () => {
  it('the same field twice is duplicate-field on the second occurrence', () => {
    const list = issues(broken(validForm, (v) => v.sections[1].fields.unshift({ field: 'name' })));
    const dup = list.filter((i) => i.code === 'view.duplicate-field');
    expect(dup).toHaveLength(1);
    expect(dup[0]!.path.startsWith('sections[1].fields[0]')).toBe(true);
  });

  it('a duplicate grid column is duplicate-field on the second occurrence', () => {
    const list = issues(broken(validGrid, (v) => v.columns.push({ field: 'name' })));
    const dup = list.filter((i) => i.code === 'view.duplicate-field');
    expect(dup).toHaveLength(1);
    expect(dup[0]!.path.startsWith('columns[3]')).toBe(true);
  });

  it('sections that omit a required visible field are missing-required-field naming it', () => {
    // A view without postingGroup could never be submitted successfully.
    const list = issues(broken(validForm, (v) => v.sections[0].fields.splice(2, 1)));
    const missing = list.filter((i) => i.code === 'view.missing-required-field');
    expect(missing).toHaveLength(1);
    expect(missing[0]!.path).toBe('sections');
    expect(missing[0]!.message).toMatch(/postingGroup|Posting group/);
  });

  it('omitting optional fields or the hidden commandId is fine', () => {
    const view = broken(validForm, (v) => {
      v.sections = [{ id: 'only', fields: [{ field: 'name' }, { field: 'postingGroup' }] }];
    });
    expect(issues(view)).toEqual([]);
  });
});

describe('validateView: reports everything, never throws', () => {
  it('reports all issues, not just the first', () => {
    // An agent fixing its view one round-trip per problem would be slow and costly.
    const view = broken(validForm, (v) => {
      v.title.en = '';
      v.sections[0].fields[0].widget = 'html';
      v.sections[1].fields.push({ field: 'foo' });
    });
    const list = issues(view);
    expect(list).toHaveLength(3);
    expect(list.map((i) => i.code).sort()).toEqual(['view.missing-label', 'view.unknown-field', 'view.unknown-widget']);
  });

  it.each<[string, unknown]>([
    ['null', null],
    ['an array', []],
    ['a number', 3],
    ['a string', '{"id":"x"}'],
    ['an empty object', {}],
    ['sections not an array', { ...validForm, sections: 'identity' }],
    ['sections with null and number entries', { ...validForm, sections: [null, 5] }],
    ['section fields not an array', { ...validForm, sections: [{ id: 's', fields: { field: 'name' } }] }],
    ['field entries that are not objects', { ...validForm, sections: [{ id: 's', fields: [null, 'name', 3] }] }],
    ['title not an object', { ...validForm, title: 'Customer' }],
    ['columns not an array', { ...validGrid, columns: 5 }],
    ['label override a string', { ...validGrid, columns: [{ field: 'name', label: 'Name' }] }],
  ])('hostile input (%s) returns issues instead of throwing', (_name, value) => {
    let list: ViewIssue[] = [];
    expect(() => {
      list = issues(value);
    }).not.toThrow();
    expect(list.length).toBeGreaterThan(0);
  });

  it('an array root is invalid-shape', () => {
    expect(issues([]).some((i) => i.code === 'view.invalid-shape')).toBe(true);
  });
});
