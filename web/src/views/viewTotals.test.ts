import { contractCatalog } from '../test/fixtures';
import { validateView, type ViewDefinition, type ViewIssue, type ViewIssueCode } from './viewDefinition';

// #120: a form view's preview may list totals read from the simulate result's events (net, VAT,
// total). Views can be drafted by agents, so a malformed totals list must be refused with a stable code
// and path before it reaches the renderer, and every label must exist in both languages.

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const invoiceView: ViewDefinition = {
  id: 'sales.invoice',
  version: 2,
  kind: 'form',
  title: { en: 'New sales invoice', et: 'Uus müügiarve' },
  command: 'sales.post-invoice',
  preview: 'journal-lines',
  totals: [
    { label: { en: 'Net', et: 'Neto' }, event: 'sales.invoice-posted', field: 'net' },
    { label: { en: 'VAT', et: 'KM' }, event: 'sales.invoice-posted', field: 'tax' },
    { label: { en: 'Total', et: 'Kokku' }, event: 'sales.invoice-posted', field: 'total' },
  ],
};

function broken(mutate: (v: Json) => void): unknown {
  const copy = JSON.parse(JSON.stringify(invoiceView)) as Json;
  mutate(copy);
  return copy;
}

const issues = (view: unknown) => validateView(view, contractCatalog);
const hasIssue = (list: ViewIssue[], code: ViewIssueCode, path: string) =>
  expect(list).toContainEqual(expect.objectContaining({ code, path }));

describe('validateView: totals', () => {
  it('a form view with totals is valid', () => {
    expect(issues(invoiceView)).toEqual([]);
  });

  it('an empty totals list is valid', () => {
    expect(issues({ ...invoiceView, totals: [] })).toEqual([]);
  });

  it.each([
    ['totals not a list', (v: Json) => (v.totals = { net: 'net' }), 'totals'],
    ['totals a string', (v: Json) => (v.totals = 'net,vat,total'), 'totals'],
    ['a total that is not an object', (v: Json) => (v.totals[1] = 42), 'totals[1]'],
    ['a total without event', (v: Json) => delete v.totals[0].event, 'totals[0].event'],
    ['a total without field', (v: Json) => delete v.totals[2].field, 'totals[2].field'],
    ['a numeric event', (v: Json) => (v.totals[1].event = 7), 'totals[1].event'],
  ])('%s is invalid-shape at the property', (_name, mutate, path) => {
    hasIssue(issues(broken(mutate)), 'view.invalid-shape', path);
  });

  it.each([
    ['label without et', (v: Json) => delete v.totals[0].label.et, 'totals[0].label.et'],
    ['label en empty', (v: Json) => (v.totals[2].label.en = ''), 'totals[2].label.en'],
    ['label et whitespace', (v: Json) => (v.totals[1].label.et = '  '), 'totals[1].label.et'],
  ])('%s is missing-label', (_name, mutate, path) => {
    // An agent writing only English would leave Estonian users with an unlabelled amount.
    hasIssue(issues(broken(mutate)), 'view.missing-label', path);
  });
});
