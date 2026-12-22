import { DISCARD, draftCatalog, draftInvoiceView, draftListView, POST, SAVE } from '../test/invoiceDraftFixtures';
import { validateView, type ViewIssueCode } from './viewDefinition';

// docs/specs/sales-invoice-drafts.md DR80 (#350): a form view's `draft`, checked with the whole catalog when the session
// loads and again in FormRenderer with only the commands it was given.

const catalog = draftCatalog();
const issues = (view: unknown, commands = catalog.commands) => validateView(view, { ...catalog, commands });
const only = (view: unknown, code: ViewIssueCode, commands = catalog.commands) =>
  expect(issues(view, commands).map((i) => [i.code, i.path])).toEqual([[code, 'draft']]);
const without = (name: string, field: string) => catalog.commands.map((c) => (c.name === name ? { ...c, fields: c.fields.filter((f) => f.name !== field) } : c));

describe('DR80: validateView and draft', () => {
  it('the invoice form passes with the whole catalog and with its two commands', () => {
    expect(issues(draftInvoiceView)).toEqual([]);
    expect(issues(draftInvoiceView, catalog.commands.filter((c) => c.name === POST || c.name === SAVE))).toEqual([]);
  });

  it.each([
    ['an object', { command: SAVE }],
    ['a number', 7],
    ['true', true],
    ['an empty text', ''],
  ])('%s is no command name: invalid-shape', (_what, draft) => only({ ...draftInvoiceView, draft }, 'view.invalid-shape'));

  it('on a grid it is invalid-shape', () => {
    expect(validateView({ ...draftListView, draft: SAVE }, catalog, [draftInvoiceView, draftListView]).map((i) => [i.code, i.path])).toEqual([['view.invalid-shape', 'draft']]);
  });

  it('an unknown command is unknown-command', () => only({ ...draftInvoiceView, draft: 'sales.save-something' }, 'view.unknown-command'));

  it.each(['draftId', 'draftVersion'])('a draft command without %s is unknown-field', (field) => only(draftInvoiceView, 'view.unknown-field', without(SAVE, field)));

  it.each(['draftId', 'draftVersion'])('a form command without %s is unknown-field', (field) => only(draftInvoiceView, 'view.unknown-field', without(POST, field)));

  it('a command that has both members is accepted: the rule is the members, not the name', () => {
    expect(issues({ ...draftInvoiceView, draft: DISCARD })).toEqual([]);
  });
});
